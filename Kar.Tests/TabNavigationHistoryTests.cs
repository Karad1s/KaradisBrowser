using Kar;
using Xunit;

namespace Kar.Tests;

public class TabNavigationHistoryTests
{
    [Fact]
    public void BackAndForwardCommandsUseStoredHistoryAfterTabWake()
    {
        var tab = CreateTab();
        tab.NavigationHistory.AddRange(new[] { "https://a.example", "https://b.example" });
        tab.CurrentHistoryIndex = 1;
        tab.Url = "https://b.example";

        tab.BackCommand.Execute(null);

        Assert.Equal(0, tab.CurrentHistoryIndex);
        Assert.Equal("https://a.example", tab.Url);

        tab.ForwardCommand.Execute(null);

        Assert.Equal(1, tab.CurrentHistoryIndex);
        Assert.Equal("https://b.example", tab.Url);
    }

    [Fact]
    public void RecordNavigationRecognizesBackAndForwardWithoutAppendingEntries()
    {
        var tab = CreateTab();
        tab.NavigationHistory.AddRange(new[] { "https://a.example", "https://b.example", "https://c.example" });
        tab.CurrentHistoryIndex = 2;

        tab.RecordNavigation("https://b.example");

        Assert.Equal(1, tab.CurrentHistoryIndex);
        Assert.Equal(3, tab.NavigationHistory.Count);

        tab.RecordNavigation("https://c.example");

        Assert.Equal(2, tab.CurrentHistoryIndex);
        Assert.Equal(3, tab.NavigationHistory.Count);
    }

    [Fact]
    public void RecordNavigationRemovesForwardEntriesForNewNavigation()
    {
        var tab = CreateTab();
        tab.NavigationHistory.AddRange(new[] { "https://a.example", "https://b.example", "https://c.example" });
        tab.CurrentHistoryIndex = 1;

        tab.RecordNavigation("https://d.example");

        Assert.Equal(new[] { "https://a.example", "https://b.example", "https://d.example" }, tab.NavigationHistory);
        Assert.Equal(2, tab.CurrentHistoryIndex);
    }

    private static TabViewModel CreateTab()
    {
        return new TabViewModel(new InlineDispatcherService());
    }

    private sealed class InlineDispatcherService : IDispatcherService
    {
        public void Invoke(Action action) => action();

        public bool CheckAccess() => true;
    }
}
