using Kar.Bookmarks;
using Kar.HistoryPage;
using Microsoft.Data.Sqlite;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;

namespace Kar.Settings;

public interface IBrowserDataImportService
{
    IReadOnlyList<string> GetInstalledBrowsers();
    bool IsBrowserRunning(string browserName);
    Task<string> ImportDataAsync(string browserName, string optionsJson);
}

public sealed class BrowserImportOptions
{
    public bool History { get; set; }
    public bool Bookmarks { get; set; }
    public bool Cookies { get; set; }
    public bool Passwords { get; set; }
}

public enum BrowserDataFormat
{
    Chromium,
    Firefox
}

public sealed record BrowserImportSource(
    string Name,
    string ProcessName,
    string ProfileRoot,
    BrowserDataFormat Format,
    string? ProfilesIniPath = null);

public sealed class BrowserDataImportService : IBrowserDataImportService
{
    private const int MaxHistoryEntries = 20_000;
    private const int MaxBookmarks = 10_000;
    private const int MaxUrlLength = 8_192;
    private const int MaxTitleLength = 2_048;
    private const long MaxDatabaseBytes = 256 * 1024 * 1024;
    private const long MaxBookmarksFileBytes = 32 * 1024 * 1024;
    private readonly ISearchHistoryRepository _historyRepository;
    private readonly IBookmarkRepository _bookmarkRepository;
    private readonly IReadOnlyDictionary<string, BrowserImportSource> _sources;

    public BrowserDataImportService(
        ISearchHistoryRepository historyRepository,
        IBookmarkRepository bookmarkRepository,
        IEnumerable<BrowserImportSource>? sources = null)
    {
        _historyRepository = historyRepository ?? throw new ArgumentNullException(nameof(historyRepository));
        _bookmarkRepository = bookmarkRepository ?? throw new ArgumentNullException(nameof(bookmarkRepository));
        _sources = (sources ?? CreateDefaultSources())
            .ToDictionary(source => source.Name, StringComparer.Ordinal);
    }

    public IReadOnlyList<string> GetInstalledBrowsers()
    {
        return _sources.Values
            .Where(source => TryGetProfileDirectory(source, out _))
            .Select(source => source.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
    }

    public bool IsBrowserRunning(string browserName)
    {
        if (string.IsNullOrWhiteSpace(browserName) ||
            !_sources.TryGetValue(browserName, out BrowserImportSource? source))
        {
            return false;
        }

        Process[] processes = Process.GetProcessesByName(source.ProcessName);
        try
        {
            return processes.Length > 0;
        }
        finally
        {
            foreach (Process process in processes)
            {
                process.Dispose();
            }
        }
    }

    public async Task<string> ImportDataAsync(string browserName, string optionsJson)
    {
        if (string.IsNullOrWhiteSpace(browserName) ||
            !_sources.TryGetValue(browserName, out BrowserImportSource? source))
        {
            return "Ошибка: браузер не найден.";
        }

        BrowserImportOptions? options;
        try
        {
            options = JsonSerializer.Deserialize<BrowserImportOptions>(
                optionsJson,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        }
        catch (JsonException)
        {
            return "Ошибка: параметры импорта имеют неверный формат.";
        }

        if (options is null)
        {
            return "Ошибка: параметры импорта отсутствуют.";
        }
        if (options.Passwords || options.Cookies)
        {
            return "Ошибка: перенос паролей и cookie отключён. Это защищённые данные, которые требуют отдельного безопасного хранилища.";
        }
        if (!options.History && !options.Bookmarks)
        {
            return "Ошибка: выберите историю или закладки.";
        }
        if (IsBrowserRunning(browserName))
        {
            return $"Ошибка: сначала закройте {browserName}.";
        }
        if (!TryGetProfileDirectory(source, out string? profileDirectory) || profileDirectory is null)
        {
            return "Ошибка: профиль браузера или данные для импорта не найдены.";
        }

        try
        {
            int historyCount = 0;
            int bookmarkCount = 0;
            var unavailable = new List<string>();

            if (options.History)
            {
                string historyPath = Path.Combine(profileDirectory, "History");
                if (source.Format == BrowserDataFormat.Firefox)
                {
                    historyPath = Path.Combine(profileDirectory, "places.sqlite");
                }

                if (File.Exists(historyPath))
                {
                    IReadOnlyCollection<HistoryItemDto> entries = source.Format == BrowserDataFormat.Firefox
                        ? await ReadFirefoxHistoryAsync(historyPath)
                        : await ReadChromiumHistoryAsync(historyPath);
                    historyCount = await _historyRepository.ImportEntriesAsync(entries);
                }
                else
                {
                    unavailable.Add("история не найдена");
                }
            }

            if (options.Bookmarks)
            {
                IReadOnlyCollection<BookmarkDto> bookmarks = source.Format == BrowserDataFormat.Firefox
                    ? await ReadFirefoxBookmarksAsync(Path.Combine(profileDirectory, "places.sqlite"))
                    : await ReadChromiumBookmarksAsync(Path.Combine(profileDirectory, "Bookmarks"));

                if (bookmarks.Count == 0)
                {
                    unavailable.Add("закладки не найдены");
                }
                else
                {
                    bookmarkCount = await _bookmarkRepository.ImportAsync(bookmarks);
                }
            }

            if (unavailable.Count == (options.History ? 1 : 0) + (options.Bookmarks ? 1 : 0))
            {
                return $"Ошибка: в профиле {browserName} {string.Join(" и ", unavailable)}.";
            }

            string result = $"Импорт завершён: история — {historyCount}, закладки — {bookmarkCount}.";
            return unavailable.Count == 0
                ? result
                : $"{result} Предупреждение: {string.Join("; ", unavailable)}.";
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or SqliteException or JsonException)
        {
            return "Ошибка: не удалось безопасно прочитать данные профиля. Убедитесь, что браузер закрыт и его профиль доступен.";
        }
    }

    private static IEnumerable<BrowserImportSource> CreateDefaultSources()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string roamingAppData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string firefoxRoot = Path.Combine(roamingAppData, "Mozilla", "Firefox");

        return new[]
        {
            new BrowserImportSource(
                "Google Chrome",
                "chrome",
                Path.Combine(localAppData, "Google", "Chrome", "User Data"),
                BrowserDataFormat.Chromium),
            new BrowserImportSource(
                "Microsoft Edge",
                "msedge",
                Path.Combine(localAppData, "Microsoft", "Edge", "User Data"),
                BrowserDataFormat.Chromium),
            new BrowserImportSource(
                "Mozilla Firefox",
                "firefox",
                Path.Combine(firefoxRoot, "Profiles"),
                BrowserDataFormat.Firefox,
                Path.Combine(firefoxRoot, "profiles.ini"))
        };
    }

    private static bool TryGetProfileDirectory(BrowserImportSource source, out string? profileDirectory)
    {
        profileDirectory = null;
        if (!Directory.Exists(source.ProfileRoot))
        {
            return false;
        }

        if (source.Format == BrowserDataFormat.Chromium)
        {
            string defaultProfile = Path.Combine(source.ProfileRoot, "Default");
            if (HasImportableData(defaultProfile, source.Format))
            {
                profileDirectory = defaultProfile;
                return true;
            }

            string[] profiles = Directory.EnumerateDirectories(source.ProfileRoot)
                .Where(path =>
                {
                    string name = Path.GetFileName(path);
                    return name.StartsWith("Profile ", StringComparison.OrdinalIgnoreCase) &&
                        HasImportableData(path, source.Format);
                })
                .Take(2)
                .ToArray();

            if (profiles.Length == 1)
            {
                profileDirectory = profiles[0];
                return true;
            }

            return false;
        }

        string? configuredFirefoxProfile = GetConfiguredFirefoxProfile(source);
        if (configuredFirefoxProfile is not null && HasImportableData(configuredFirefoxProfile, source.Format))
        {
            profileDirectory = configuredFirefoxProfile;
            return true;
        }

        string[] firefoxProfiles = Directory.EnumerateDirectories(source.ProfileRoot)
            .Where(path => HasImportableData(path, source.Format))
            .OrderBy(path => Path.GetFileName(path).Contains(".default-release", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .Take(2)
            .ToArray();
        if (firefoxProfiles.Length == 1 ||
            (firefoxProfiles.Length > 1 &&
             Path.GetFileName(firefoxProfiles[0]).Contains(".default-release", StringComparison.OrdinalIgnoreCase)))
        {
            profileDirectory = firefoxProfiles[0];
            return true;
        }

        return false;
    }

    private static string? GetConfiguredFirefoxProfile(BrowserImportSource source)
    {
        if (string.IsNullOrWhiteSpace(source.ProfilesIniPath) || !File.Exists(source.ProfilesIniPath))
        {
            return null;
        }

        string? profilePath = null;
        bool isDefault = false;
        bool isRelative = true;
        foreach (string line in File.ReadLines(source.ProfilesIniPath))
        {
            string trimmed = line.Trim();
            if (trimmed.StartsWith("[", StringComparison.Ordinal))
            {
                if (isDefault && profilePath is not null)
                {
                    break;
                }

                isDefault = false;
                profilePath = null;
                isRelative = true;
                continue;
            }

            int separator = trimmed.IndexOf('=');
            if (separator <= 0)
            {
                continue;
            }

            string key = trimmed[..separator].Trim();
            string value = trimmed[(separator + 1)..].Trim();
            if (key.Equals("Default", StringComparison.OrdinalIgnoreCase))
            {
                isDefault = value == "1";
            }
            else if (key.Equals("Path", StringComparison.OrdinalIgnoreCase))
            {
                profilePath = value;
            }
            else if (key.Equals("IsRelative", StringComparison.OrdinalIgnoreCase))
            {
                isRelative = value != "0";
            }
        }

        if (!isDefault || string.IsNullOrWhiteSpace(profilePath))
        {
            return null;
        }

        string candidate = isRelative
            ? Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source.ProfilesIniPath!)!, profilePath))
            : Path.GetFullPath(profilePath);
        return IsWithinDirectory(candidate, source.ProfileRoot) ? candidate : null;
    }

    private static bool HasImportableData(string profileDirectory, BrowserDataFormat format)
    {
        if (!Directory.Exists(profileDirectory))
        {
            return false;
        }
        try
        {
            if ((File.GetAttributes(profileDirectory) & FileAttributes.ReparsePoint) != 0)
            {
                return false;
            }
        }
        catch (IOException)
        {
            return false;
        }

        return format == BrowserDataFormat.Firefox
            ? IsSafeFile(Path.Combine(profileDirectory, "places.sqlite"))
            : IsSafeFile(Path.Combine(profileDirectory, "History")) ||
                IsSafeFile(Path.Combine(profileDirectory, "Bookmarks"));
    }

    private static bool IsWithinDirectory(string candidate, string parent)
    {
        string fullParent = Path.GetFullPath(parent)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) +
            Path.DirectorySeparatorChar;
        string fullCandidate = Path.GetFullPath(candidate);
        return fullCandidate.StartsWith(fullParent, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<IReadOnlyCollection<HistoryItemDto>> ReadChromiumHistoryAsync(string databasePath)
    {
        string snapshot = CreateDatabaseSnapshot(databasePath);
        try
        {
            using var connection = OpenReadOnlyDatabase(snapshot);
            await connection.OpenAsync();
            using var command = connection.CreateCommand();
            command.CommandText = @"
                SELECT url, title, last_visit_time, visit_count
                FROM urls
                WHERE (url LIKE 'http://%' OR url LIKE 'https://%')
                    AND length(url) <= @maxUrlLength
                    AND length(COALESCE(title, '')) <= @maxTitleLength
                ORDER BY last_visit_time DESC
                LIMIT @limit";
            command.Parameters.AddWithValue("@limit", MaxHistoryEntries);
            command.Parameters.AddWithValue("@maxUrlLength", MaxUrlLength);
            command.Parameters.AddWithValue("@maxTitleLength", MaxTitleLength);

            var entries = new List<HistoryItemDto>();
            using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                string url = reader.IsDBNull(0) ? string.Empty : reader.GetString(0);
                string title = reader.IsDBNull(1) ? string.Empty : reader.GetString(1);
                long chromiumTime = reader.IsDBNull(2) ? 0 : reader.GetInt64(2);
                int visitCount = reader.IsDBNull(3) ? 1 : reader.GetInt32(3);
                if (chromiumTime <= 0)
                {
                    continue;
                }

                try
                {
                    DateTime visitTime = DateTime.FromFileTimeUtc(checked(chromiumTime * 10));
                    entries.Add(new HistoryItemDto
                    {
                        url = url,
                        title = title,
                        VisitTime = visitTime.ToString("O", CultureInfo.InvariantCulture),
                        VisitCount = Math.Max(1, visitCount)
                    });
                }
                catch (ArgumentOutOfRangeException)
                {
                    continue;
                }
                catch (OverflowException)
                {
                    continue;
                }
            }

            return entries;
        }
        finally
        {
            DeleteDatabaseSnapshot(snapshot);
        }
    }

    private static async Task<IReadOnlyCollection<HistoryItemDto>> ReadFirefoxHistoryAsync(string databasePath)
    {
        string snapshot = CreateDatabaseSnapshot(databasePath);
        try
        {
            using var connection = OpenReadOnlyDatabase(snapshot);
            await connection.OpenAsync();
            using var command = connection.CreateCommand();
            command.CommandText = @"
                SELECT p.url, COALESCE(p.title, ''), MAX(v.visit_date), COUNT(v.id)
                FROM moz_historyvisits v
                INNER JOIN moz_places p ON p.id = v.place_id
                WHERE (p.url LIKE 'http://%' OR p.url LIKE 'https://%')
                    AND length(p.url) <= @maxUrlLength
                    AND length(COALESCE(p.title, '')) <= @maxTitleLength
                GROUP BY p.id
                ORDER BY MAX(v.visit_date) DESC
                LIMIT @limit";
            command.Parameters.AddWithValue("@limit", MaxHistoryEntries);
            command.Parameters.AddWithValue("@maxUrlLength", MaxUrlLength);
            command.Parameters.AddWithValue("@maxTitleLength", MaxTitleLength);

            var entries = new List<HistoryItemDto>();
            using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                long visitTimeMicroseconds = reader.IsDBNull(2) ? 0 : reader.GetInt64(2);
                if (visitTimeMicroseconds <= 0)
                {
                    continue;
                }

                DateTime visitTime;
                try
                {
                    visitTime = DateTimeOffset.FromUnixTimeMilliseconds(visitTimeMicroseconds / 1000).UtcDateTime;
                }
                catch (ArgumentOutOfRangeException)
                {
                    continue;
                }

                entries.Add(new HistoryItemDto
                {
                    url = reader.GetString(0),
                    title = reader.GetString(1),
                    VisitTime = visitTime.ToString("O", CultureInfo.InvariantCulture),
                    VisitCount = checked((int)Math.Min(int.MaxValue, reader.GetInt64(3)))
                });
            }

            return entries;
        }
        finally
        {
            DeleteDatabaseSnapshot(snapshot);
        }
    }

    private static async Task<IReadOnlyCollection<BookmarkDto>> ReadChromiumBookmarksAsync(string bookmarksPath)
    {
        if (!IsSafeFile(bookmarksPath))
        {
            return Array.Empty<BookmarkDto>();
        }
        if (new FileInfo(bookmarksPath).Length > MaxBookmarksFileBytes)
        {
            throw new InvalidDataException();
        }

        await using var stream = new FileStream(
            bookmarksPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 16 * 1024,
            useAsync: true);
        using JsonDocument document = await JsonDocument.ParseAsync(
            stream,
            new JsonDocumentOptions { MaxDepth = 32 });

        var bookmarks = new List<BookmarkDto>();
        if (document.RootElement.TryGetProperty("roots", out JsonElement roots))
        {
            CollectChromiumBookmarks(roots, bookmarks, 0);
        }

        return bookmarks;
    }

    private static void CollectChromiumBookmarks(JsonElement node, List<BookmarkDto> bookmarks, int depth)
    {
        if (depth > 32 || bookmarks.Count >= MaxBookmarks || node.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        string type = node.TryGetProperty("type", out JsonElement typeNode) &&
            typeNode.ValueKind == JsonValueKind.String ? typeNode.GetString() ?? string.Empty : string.Empty;
        if (type == "url" &&
            node.TryGetProperty("url", out JsonElement urlNode) &&
            urlNode.ValueKind == JsonValueKind.String &&
            node.TryGetProperty("name", out JsonElement nameNode))
        {
            bookmarks.Add(new BookmarkDto
            {
                Url = urlNode.GetString() ?? string.Empty,
                Title = nameNode.ValueKind == JsonValueKind.String ? nameNode.GetString() ?? string.Empty : string.Empty
            });
            return;
        }

        if (node.TryGetProperty("children", out JsonElement children) &&
            children.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement child in children.EnumerateArray())
            {
                CollectChromiumBookmarks(child, bookmarks, depth + 1);
                if (bookmarks.Count >= MaxBookmarks)
                {
                    return;
                }
            }
        }

        foreach (JsonProperty property in node.EnumerateObject())
        {
            if (property.Name == "children" || property.Value.ValueKind != JsonValueKind.Object)
            {
                continue;
            }
            CollectChromiumBookmarks(property.Value, bookmarks, depth + 1);
        }
    }

    private static async Task<IReadOnlyCollection<BookmarkDto>> ReadFirefoxBookmarksAsync(string databasePath)
    {
        if (!IsSafeFile(databasePath))
        {
            return Array.Empty<BookmarkDto>();
        }

        string snapshot = CreateDatabaseSnapshot(databasePath);
        try
        {
            using var connection = OpenReadOnlyDatabase(snapshot);
            await connection.OpenAsync();
            using var command = connection.CreateCommand();
            command.CommandText = @"
                SELECT p.url, COALESCE(b.title, p.title, '')
                FROM moz_bookmarks b
                INNER JOIN moz_places p ON p.id = b.fk
                WHERE b.type = 1 AND (p.url LIKE 'http://%' OR p.url LIKE 'https://%')
                    AND length(p.url) <= @maxUrlLength
                    AND length(COALESCE(b.title, p.title, '')) <= @maxTitleLength
                ORDER BY b.position
                LIMIT @limit";
            command.Parameters.AddWithValue("@limit", MaxBookmarks);
            command.Parameters.AddWithValue("@maxUrlLength", MaxUrlLength);
            command.Parameters.AddWithValue("@maxTitleLength", MaxTitleLength);

            var bookmarks = new List<BookmarkDto>();
            using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                bookmarks.Add(new BookmarkDto
                {
                    Url = reader.GetString(0),
                    Title = reader.GetString(1)
                });
            }

            return bookmarks;
        }
        finally
        {
            DeleteDatabaseSnapshot(snapshot);
        }
    }

    private static SqliteConnection OpenReadOnlyDatabase(string databasePath)
    {
        return new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString());
    }

    private static string CreateDatabaseSnapshot(string sourcePath)
    {
        var sourceInfo = new FileInfo(sourcePath);
        if (!sourceInfo.Exists ||
            sourceInfo.Length > MaxDatabaseBytes ||
            (File.GetAttributes(sourcePath) & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException();
        }

        string snapshotPath = Path.Combine(Path.GetTempPath(), $"kar-import-{Guid.NewGuid():N}.sqlite");
        try
        {
            File.Copy(sourcePath, snapshotPath);
            foreach (string suffix in new[] { "-wal", "-shm" })
            {
                string sidecar = sourcePath + suffix;
                if (File.Exists(sidecar))
                {
                    if (new FileInfo(sidecar).Length > MaxDatabaseBytes ||
                        (File.GetAttributes(sidecar) & FileAttributes.ReparsePoint) != 0)
                    {
                        throw new InvalidDataException();
                    }
                    File.Copy(sidecar, snapshotPath + suffix);
                }
            }

            return snapshotPath;
        }
        catch
        {
            DeleteDatabaseSnapshot(snapshotPath);
            throw;
        }
    }

    private static void DeleteDatabaseSnapshot(string snapshotPath)
    {
        foreach (string path in new[] { snapshotPath, snapshotPath + "-wal", snapshotPath + "-shm" })
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    private static bool IsSafeFile(string path)
    {
        if (!File.Exists(path))
        {
            return false;
        }

        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0;
        }
        catch (IOException)
        {
            return false;
        }
    }
}
