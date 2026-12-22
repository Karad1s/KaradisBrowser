using Kar.Bookmarks;
using Kar.HistoryPage;
using Kar.Settings;
using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using Xunit;

namespace Kar.Tests;

public class BrowserDataImportServiceTests
{
    [Fact]
    public async Task ImportData_ImportsWebHistoryAndBookmarks_AndRejectsUnsafeUrls()
    {
        SQLitePCL.Batteries.Init();
        string root = Path.Combine(Path.GetTempPath(), $"kar-import-test-{Guid.NewGuid():N}");
        string profile = Path.Combine(root, "Default");
        Directory.CreateDirectory(profile);

        try
        {
            string sourceHistoryPath = Path.Combine(profile, "History");
            await CreateChromiumHistoryAsync(sourceHistoryPath);
            SqliteConnection.ClearAllPools();
            byte[] sourceHistoryHash = SHA256.HashData(await File.ReadAllBytesAsync(sourceHistoryPath));
            await File.WriteAllTextAsync(
                Path.Combine(profile, "Bookmarks"),
                """
                {
                  "roots": {
                    "bookmark_bar": {
                      "type": "folder",
                      "children": [
                        { "type": "url", "name": "Example", "url": "https://example.com/" },
                        { "type": "url", "name": "Unsafe", "url": "javascript:alert(1)" },
                        { "type": "url", "name": "Credentials", "url": "https://user:secret@example.com/" }
                      ]
                    }
                  }
                }
                """);

            var historyRepository = new SqliteSearchHistoryRepository(Path.Combine(root, "kar-history.db"));
            await historyRepository.InitializeAsync();
            var bookmarkRepository = new SqliteBookmarkRepository(Path.Combine(root, "kar-bookmarks.db"));
            await bookmarkRepository.InitializeAsync();

            var importer = CreateImporter(profile, historyRepository, bookmarkRepository);
            const string optionsJson = """{"history":true,"bookmarks":true}""";

            string result = await importer.ImportDataAsync("Test Browser", optionsJson);
            List<HistoryItemDto> history = await historyRepository.GetHistoryAsync();
            List<BookmarkDto> bookmarks = await bookmarkRepository.GetPageAsync(0, 10);

            Assert.StartsWith("Импорт завершён: история — 1, закладки — 1.", result);
            Assert.Single(history);
            Assert.Equal(7, history[0].VisitCount);
            Assert.Single(bookmarks);
            Assert.Equal("https://example.com/", bookmarks[0].Url);
            Assert.Equal(sourceHistoryHash, SHA256.HashData(await File.ReadAllBytesAsync(sourceHistoryPath)));

            await importer.ImportDataAsync("Test Browser", optionsJson);
            history = await historyRepository.GetHistoryAsync();
            Assert.Equal(7, history[0].VisitCount);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ImportData_UsesConfiguredFirefoxProfile()
    {
        SQLitePCL.Batteries.Init();
        string root = Path.Combine(Path.GetTempPath(), $"kar-firefox-import-test-{Guid.NewGuid():N}");
        string profile = Path.Combine(root, "Profiles", "user.default-release");
        Directory.CreateDirectory(profile);

        try
        {
            string profileDatabase = Path.Combine(profile, "places.sqlite");
            await CreateFirefoxPlacesAsync(profileDatabase);
            string profilesIni = Path.Combine(root, "profiles.ini");
            await File.WriteAllTextAsync(profilesIni, """
                [Profile0]
                Name=default-release
                IsRelative=1
                Path=Profiles/user.default-release
                Default=1
                """);

            var historyRepository = new SqliteSearchHistoryRepository(Path.Combine(root, "kar-history.db"));
            await historyRepository.InitializeAsync();
            var bookmarkRepository = new SqliteBookmarkRepository(Path.Combine(root, "kar-bookmarks.db"));
            await bookmarkRepository.InitializeAsync();
            var importer = new BrowserDataImportService(
                historyRepository,
                bookmarkRepository,
                new[]
                {
                    new BrowserImportSource(
                        "Test Firefox",
                        "kar-test-process-does-not-exist",
                        Path.Combine(root, "Profiles"),
                        BrowserDataFormat.Firefox,
                        profilesIni)
                });

            string result = await importer.ImportDataAsync(
                "Test Firefox",
                """{"history":true,"bookmarks":true}""");

            Assert.StartsWith("Импорт завершён: история — 1, закладки — 1.", result);
            Assert.Single(await historyRepository.GetHistoryAsync());
            Assert.Equal("https://firefox.example/", Assert.Single(await bookmarkRepository.GetPageAsync(0, 10)).Url);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void GetInstalledBrowsers_DoesNotFollowFirefoxProfilePathOutsideProfileRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), $"kar-firefox-path-test-{Guid.NewGuid():N}");
        string profileRoot = Path.Combine(root, "Profiles");
        Directory.CreateDirectory(profileRoot);
        string profilesIni = Path.Combine(root, "profiles.ini");
        File.WriteAllText(profilesIni, """
            [Profile0]
            IsRelative=1
            Path=../../outside-profile
            Default=1
            """);

        try
        {
            var importer = new BrowserDataImportService(
                new SqliteSearchHistoryRepository(Path.Combine(root, "history.db")),
                new SqliteBookmarkRepository(Path.Combine(root, "bookmarks.db")),
                new[]
                {
                    new BrowserImportSource(
                        "Test Firefox",
                        "kar-test-process-does-not-exist",
                        profileRoot,
                        BrowserDataFormat.Firefox,
                        profilesIni)
                });

            Assert.Empty(importer.GetInstalledBrowsers());
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("""{"passwords":true}""")]
    [InlineData("""{"cookies":true}""")]
    public async Task ImportData_RefusesToMovePasswordsOrCookies(string optionsJson)
    {
        string root = Path.Combine(Path.GetTempPath(), $"kar-import-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(root, "Default"));
        try
        {
            var historyRepository = new SqliteSearchHistoryRepository(Path.Combine(root, "history.db"));
            await historyRepository.InitializeAsync();
            var bookmarkRepository = new SqliteBookmarkRepository(Path.Combine(root, "bookmarks.db"));
            await bookmarkRepository.InitializeAsync();
            var importer = CreateImporter(root, historyRepository, bookmarkRepository);

            string result = await importer.ImportDataAsync("Test Browser", optionsJson);

            Assert.StartsWith("Ошибка: перенос паролей и cookie отключён.", result);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(root, recursive: true);
        }
    }

    private static BrowserDataImportService CreateImporter(
        string profileRoot,
        ISearchHistoryRepository historyRepository,
        IBookmarkRepository bookmarkRepository)
    {
        return new BrowserDataImportService(
            historyRepository,
            bookmarkRepository,
            new[]
            {
                new BrowserImportSource(
                    "Test Browser",
                    "kar-test-process-does-not-exist",
                    Directory.GetParent(profileRoot)!.FullName,
                    BrowserDataFormat.Chromium)
            });
    }

    private static async Task CreateChromiumHistoryAsync(string databasePath)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = databasePath
        }.ToString());
        await connection.OpenAsync();
        using var command = connection.CreateCommand();
        command.CommandText = @"
            CREATE TABLE urls (
                url TEXT NOT NULL,
                title TEXT,
                last_visit_time INTEGER NOT NULL,
                visit_count INTEGER NOT NULL
            );
            INSERT INTO urls (url, title, last_visit_time, visit_count)
            VALUES
                ('https://example.com/', 'Example', @visitTime, 7),
                ('javascript:alert(1)', 'Unsafe', @visitTime, 2),
                ('https://user:secret@example.com/', 'Credentials', @visitTime, 4)";
        command.Parameters.AddWithValue(
            "@visitTime",
            DateTime.UtcNow.AddDays(-1).ToFileTimeUtc() / 10);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task CreateFirefoxPlacesAsync(string databasePath)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = databasePath
        }.ToString());
        await connection.OpenAsync();
        using var command = connection.CreateCommand();
        command.CommandText = @"
            CREATE TABLE moz_places (id INTEGER PRIMARY KEY, url TEXT, title TEXT);
            CREATE TABLE moz_historyvisits (id INTEGER PRIMARY KEY, place_id INTEGER, visit_date INTEGER);
            CREATE TABLE moz_bookmarks (id INTEGER PRIMARY KEY, type INTEGER, fk INTEGER, title TEXT, position INTEGER);
            INSERT INTO moz_places (id, url, title) VALUES (1, 'https://firefox.example/', 'Firefox');
            INSERT INTO moz_historyvisits (id, place_id, visit_date) VALUES (1, 1, @visitTime);
            INSERT INTO moz_bookmarks (id, type, fk, title, position) VALUES (1, 1, 1, 'Firefox bookmark', 0)";
        command.Parameters.AddWithValue(
            "@visitTime",
            DateTimeOffset.UtcNow.AddDays(-1).ToUnixTimeMilliseconds() * 1000);
        await command.ExecuteNonQueryAsync();
    }
}
