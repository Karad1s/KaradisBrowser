using Kar;
using Kar.HistoryPage;
using Kar.Settings;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Kar.Tests;

public sealed class BrowserUserDataMigrationTests
{
    [Fact]
    public void MissingSettingsFileLoadsEmbeddedDefaults()
    {
        string root = Path.Combine(Path.GetTempPath(), $"kar-default-settings-{Guid.NewGuid():N}");
        string settingsPath = Path.Combine(root, "Settings.json");

        try
        {
            var service = new FileSettingsService(settingsPath);

            Assert.Equal(FileSettingsService.DefaultSettingsJson, service.LoadSettings());
            Assert.False(File.Exists(settingsPath));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task MigratesLegacySettingsSessionAndHistoryToUserDataDirectory()
    {
        SQLitePCL.Batteries.Init();
        string root = Path.Combine(Path.GetTempPath(), $"kar-user-data-migration-{Guid.NewGuid():N}");
        string legacyDirectory = Path.Combine(root, "legacy");
        string settingsDirectory = Path.Combine(legacyDirectory, "Settings");
        string userDataDirectory = Path.Combine(root, "user-data");
        Directory.CreateDirectory(settingsDirectory);

        try
        {
            string legacySettings = Path.Combine(settingsDirectory, "settings.json");
            string legacySession = Path.Combine(settingsDirectory, "session.yaml");
            string legacyHistory = Path.Combine(legacyDirectory, "history.db");
            await File.WriteAllTextAsync(legacySettings, "{\"theme\":\"personal\"}");
            await File.WriteAllTextAsync(legacySession, "- url: https://example.test");

            var legacyRepository = new SqliteSearchHistoryRepository(legacyHistory);
            await legacyRepository.InitializeAsync();
            await legacyRepository.SaveQueryAsync("https://example.test", "Legacy visit");
            SqliteConnection.ClearAllPools();

            IReadOnlyList<string> warnings = await BrowserUserDataMigration.MigrateAsync(
                legacyDirectory,
                legacyDirectory,
                userDataDirectory,
                FileSettingsService.DefaultSettingsJson);

            Assert.Empty(warnings);
            Assert.Equal(
                "{\"theme\":\"personal\"}",
                await File.ReadAllTextAsync(Path.Combine(userDataDirectory, "Settings", "Settings.json")));
            Assert.Equal(
                "- url: https://example.test",
                await File.ReadAllTextAsync(Path.Combine(userDataDirectory, "Settings", "session.yaml")));
            Assert.False(File.Exists(legacySettings));
            Assert.False(File.Exists(legacySession));
            Assert.False(File.Exists(legacyHistory));

            var migratedRepository = new SqliteSearchHistoryRepository(
                Path.Combine(userDataDirectory, "history.db"));
            List<HistoryItemDto> history = await migratedRepository.GetHistoryAsync();
            Assert.Single(history);
            Assert.Equal("https://example.test", history[0].url);
            Assert.Equal("Legacy visit", history[0].title);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task PreservesLegacyFileWhenUserDataFileAlreadyExists()
    {
        string root = Path.Combine(Path.GetTempPath(), $"kar-user-data-conflict-{Guid.NewGuid():N}");
        string legacyDirectory = Path.Combine(root, "legacy");
        string legacySettingsDirectory = Path.Combine(legacyDirectory, "Settings");
        string userSettingsDirectory = Path.Combine(root, "user-data", "Settings");
        Directory.CreateDirectory(legacySettingsDirectory);
        Directory.CreateDirectory(userSettingsDirectory);

        try
        {
            string legacySettings = Path.Combine(legacySettingsDirectory, "settings.json");
            string userSettings = Path.Combine(userSettingsDirectory, "Settings.json");
            await File.WriteAllTextAsync(legacySettings, "{\"theme\":\"legacy\"}");
            await File.WriteAllTextAsync(userSettings, "{\"theme\":\"current\"}");

            IReadOnlyList<string> warnings = await BrowserUserDataMigration.MigrateAsync(
                legacyDirectory,
                legacyDirectory,
                Path.GetDirectoryName(userSettingsDirectory)!,
                FileSettingsService.DefaultSettingsJson);

            Assert.Equal("{\"theme\":\"current\"}", await File.ReadAllTextAsync(userSettings));
            Assert.Equal("{\"theme\":\"legacy\"}", await File.ReadAllTextAsync(legacySettings));
            Assert.Contains("Settings.json", warnings);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(root, recursive: true);
        }
    }
}
