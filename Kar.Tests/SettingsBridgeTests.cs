using Kar.Settings;
using Xunit;

namespace Kar.Tests;

public class SettingsBridgeTests
{
    [Fact]
    public async Task ImportData_DelegatesToImporter()
    {
        var importer = new TestBrowserDataImporter();
        var bridge = new SettingsBridge(new TestSettingsService(), importer);

        string result = await bridge.ImportData("Test Browser", """{"history":true}""");

        Assert.Equal("import complete", result);
        Assert.Equal("Test Browser", importer.LastBrowserName);
        Assert.Equal("""{"history":true}""", importer.LastOptionsJson);
    }

    [Fact]
    public void GetInstalledBrowsers_ReturnsImporterListAsJson()
    {
        var bridge = new SettingsBridge(
            new TestSettingsService(),
            new TestBrowserDataImporter());

        Assert.Equal("""["Test Browser"]""", bridge.GetInstalledBrowsers());
    }

    private sealed class TestSettingsService : ISettingsService
    {
        public string LoadSettings() => "{}";

        public void SaveSettings(string settings)
        {
        }
    }

    private sealed class TestBrowserDataImporter : IBrowserDataImportService
    {
        public string? LastBrowserName { get; private set; }
        public string? LastOptionsJson { get; private set; }

        public IReadOnlyList<string> GetInstalledBrowsers() => ["Test Browser"];

        public bool IsBrowserRunning(string browserName) => false;

        public Task<string> ImportDataAsync(string browserName, string optionsJson)
        {
            LastBrowserName = browserName;
            LastOptionsJson = optionsJson;
            return Task.FromResult("import complete");
        }
    }
}
