using Kar.HistoryPage;
using Microsoft.Data.Sqlite;
using System.Diagnostics;
using System.IO;

namespace Kar.Settings;

public static class BrowserUserDataMigration
{
    public static async Task<IReadOnlyList<string>> MigrateAsync(
        string legacyAppDirectory,
        string legacyWorkingDirectory,
        string userDataDirectory,
        string defaultSettingsJson)
    {
        Directory.CreateDirectory(userDataDirectory);
        string userSettingsDirectory = Path.Combine(userDataDirectory, "Settings");
        Directory.CreateDirectory(userSettingsDirectory);
        var filesNotRemoved = new List<string>();

        await MigrateLegacySettingsAsync(
            Path.Combine(legacyAppDirectory, BrowserConfig.SettingsDirName, BrowserConfig.SettingsFileName),
            Path.Combine(userSettingsDirectory, BrowserConfig.SettingsFileName),
            defaultSettingsJson,
            filesNotRemoved).ConfigureAwait(false);

        MigrateLegacyFile(
            Path.Combine(legacyAppDirectory, BrowserConfig.SettingsDirName, BrowserConfig.SessionFileName),
            Path.Combine(userSettingsDirectory, BrowserConfig.SessionFileName),
            filesNotRemoved);

        string historyPath = Path.Combine(userDataDirectory, "history.db");
        var historyRepository = new SqliteSearchHistoryRepository(historyPath);
        string[] legacyHistoryPaths =
        [
            Path.Combine(legacyWorkingDirectory, "history.db"),
            Path.Combine(legacyAppDirectory, "history.db")
        ];

        if (File.Exists(historyPath))
        {
            await historyRepository.InitializeAsync().ConfigureAwait(false);
        }

        foreach (string legacyPath in legacyHistoryPaths
                     .Select(Path.GetFullPath)
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!File.Exists(legacyPath) || PathsEqual(legacyPath, historyPath))
            {
                continue;
            }

            (bool hasHistoryTable, bool hasVisitCount) = await GetLegacyHistorySchemaAsync(legacyPath)
                .ConfigureAwait(false);
            if (!hasHistoryTable)
            {
                filesNotRemoved.Add(Path.GetFileName(legacyPath));
                continue;
            }

            if (!File.Exists(historyPath))
            {
                await BackupDatabaseAsync(legacyPath, historyPath).ConfigureAwait(false);
                await historyRepository.InitializeAsync().ConfigureAwait(false);
            }
            else
            {
                await MergeHistoryDatabaseAsync(legacyPath, historyPath, hasVisitCount).ConfigureAwait(false);
            }

            TryRemoveLegacyFile(legacyPath, filesNotRemoved);
            TryRemoveLegacyFile(legacyPath + "-wal", filesNotRemoved);
            TryRemoveLegacyFile(legacyPath + "-shm", filesNotRemoved);
            TryRemoveLegacyFile(legacyPath + "-journal", filesNotRemoved);
        }

        if (!File.Exists(historyPath))
        {
            await historyRepository.InitializeAsync().ConfigureAwait(false);
        }

        return filesNotRemoved;
    }

    private static async Task MigrateLegacySettingsAsync(
        string sourcePath,
        string destinationPath,
        string defaultSettingsJson,
        ICollection<string> filesNotRemoved)
    {
        if (!File.Exists(sourcePath))
        {
            return;
        }

        string legacySettings = await File.ReadAllTextAsync(sourcePath).ConfigureAwait(false);
        if (string.Equals(legacySettings, defaultSettingsJson, StringComparison.Ordinal))
        {
            return;
        }

        MigrateLegacyFile(sourcePath, destinationPath, filesNotRemoved);
    }

    private static void MigrateLegacyFile(
        string sourcePath,
        string destinationPath,
        ICollection<string> filesNotRemoved)
    {
        if (!File.Exists(sourcePath) || PathsEqual(sourcePath, destinationPath))
        {
            return;
        }

        string? destinationDirectory = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrEmpty(destinationDirectory))
        {
            Directory.CreateDirectory(destinationDirectory);
        }

        if (!File.Exists(destinationPath))
        {
            string temporaryPath = destinationPath + $".{Guid.NewGuid():N}.migration";
            try
            {
                File.Copy(sourcePath, temporaryPath);
                File.Move(temporaryPath, destinationPath);
            }
            finally
            {
                if (File.Exists(temporaryPath))
                {
                    File.Delete(temporaryPath);
                }
            }
        }
        else
        {
            filesNotRemoved.Add(Path.GetFileName(sourcePath));
            return;
        }

        TryRemoveLegacyFile(sourcePath, filesNotRemoved);
    }

    private static async Task<(bool HasHistoryTable, bool HasVisitCount)> GetLegacyHistorySchemaAsync(
        string databasePath)
    {
        if (!HasSqliteHeader(databasePath))
        {
            return (false, false);
        }

        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString();
        using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync().ConfigureAwait(false);
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA table_info(SearchHistory)";
        using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);

        bool hasUrl = false;
        bool hasTitle = false;
        bool hasVisitTime = false;
        bool hasVisitCount = false;
        while (await reader.ReadAsync().ConfigureAwait(false))
        {
            string columnName = reader.GetString(1);
            if (string.Equals(columnName, "Url", StringComparison.OrdinalIgnoreCase))
            {
                hasUrl = true;
            }
            else if (string.Equals(columnName, "Title", StringComparison.OrdinalIgnoreCase))
            {
                hasTitle = true;
            }
            else if (string.Equals(columnName, "VisitTimeUtc", StringComparison.OrdinalIgnoreCase))
            {
                hasVisitTime = true;
            }
            else if (string.Equals(columnName, "VisitCount", StringComparison.OrdinalIgnoreCase))
            {
                hasVisitCount = true;
            }
        }

        return (hasUrl && hasTitle && hasVisitTime, hasVisitCount);
    }

    private static async Task BackupDatabaseAsync(string sourcePath, string destinationPath)
    {
        string temporaryPath = destinationPath + $".{Guid.NewGuid():N}.migration";
        try
        {
            var sourceConnectionString = new SqliteConnectionStringBuilder
            {
                DataSource = sourcePath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false
            }.ToString();
            using (var source = new SqliteConnection(sourceConnectionString))
            using (var destination = CreateConnection(temporaryPath))
            {
                await source.OpenAsync().ConfigureAwait(false);
                await destination.OpenAsync().ConfigureAwait(false);
                source.BackupDatabase(destination);
            }

            File.Move(temporaryPath, destinationPath);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    private static async Task MergeHistoryDatabaseAsync(
        string sourcePath,
        string destinationPath,
        bool sourceHasVisitCount)
    {
        using var connection = CreateConnection(destinationPath);
        await connection.OpenAsync().ConfigureAwait(false);
        using (var attachCommand = connection.CreateCommand())
        {
            attachCommand.CommandText = "ATTACH DATABASE @sourcePath AS legacy";
            attachCommand.Parameters.AddWithValue("@sourcePath", sourcePath);
            await attachCommand.ExecuteNonQueryAsync().ConfigureAwait(false);
        }

        try
        {
            using var transaction = await connection.BeginTransactionAsync().ConfigureAwait(false);
            using var mergeCommand = connection.CreateCommand();
            mergeCommand.Transaction = (SqliteTransaction)transaction;
            string visitCount = sourceHasVisitCount ? "COALESCE(VisitCount, 1)" : "1";
            mergeCommand.CommandText = $@"
                INSERT INTO main.SearchHistory (Url, Title, VisitTimeUtc, VisitCount)
                SELECT Url, COALESCE(Title, ''), VisitTimeUtc, {visitCount}
                FROM legacy.SearchHistory
                WHERE Url IS NOT NULL AND VisitTimeUtc IS NOT NULL
                ON CONFLICT(Url) DO UPDATE SET
                    Title = CASE
                        WHEN excluded.VisitTimeUtc > SearchHistory.VisitTimeUtc THEN excluded.Title
                        ELSE SearchHistory.Title
                    END,
                    VisitTimeUtc = MAX(SearchHistory.VisitTimeUtc, excluded.VisitTimeUtc),
                    VisitCount = MAX(SearchHistory.VisitCount, excluded.VisitCount)";
            await mergeCommand.ExecuteNonQueryAsync().ConfigureAwait(false);
            await transaction.CommitAsync().ConfigureAwait(false);
        }
        finally
        {
            using var detachCommand = connection.CreateCommand();
            detachCommand.CommandText = "DETACH DATABASE legacy";
            await detachCommand.ExecuteNonQueryAsync().ConfigureAwait(false);
        }
    }

    private static bool HasSqliteHeader(string path)
    {
        byte[] expected = System.Text.Encoding.ASCII.GetBytes("SQLite format 3\0");
        Span<byte> actual = stackalloc byte[16];
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return stream.Read(actual) == actual.Length && actual.SequenceEqual(expected);
    }

    private static bool PathsEqual(string left, string right) =>
        string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), StringComparison.OrdinalIgnoreCase);

    private static SqliteConnection CreateConnection(string path) =>
        new(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString());

    private static void TryRemoveLegacyFile(string path, ICollection<string> filesNotRemoved)
    {
        if (!File.Exists(path))
        {
            return;
        }

        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            filesNotRemoved.Add(Path.GetFileName(path));
        }
        catch (UnauthorizedAccessException)
        {
            filesNotRemoved.Add(Path.GetFileName(path));
        }

        if (filesNotRemoved.Contains(Path.GetFileName(path)))
        {
            Debug.WriteLine($"[UserDataMigration] Legacy file could not be removed: {Path.GetFileName(path)}");
        }
    }
}
