using Kar.HistoryPage;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Kar.Tests;

public sealed class HistoryPageRepositoryTests
{
    [Fact]
    public async Task HistoryPageReturnsOnlyRequestedRowsFromLargeHistory()
    {
        SQLitePCL.Batteries.Init();
        string root = Path.Combine(Path.GetTempPath(), $"kar-history-large-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);

        try
        {
            var repository = new SqliteSearchHistoryRepository(Path.Combine(root, "history.db"));
            await repository.InitializeAsync();
            var entries = Enumerable.Range(0, 2_000)
                .Select(index => new HistoryItemDto
                {
                    url = $"https://example.test/{index}",
                    title = $"History entry {index}",
                    VisitTime = DateTime.UtcNow.AddSeconds(-index).ToString("O"),
                    VisitCount = 1
                })
                .ToArray();
            await repository.ImportEntriesAsync(entries);

            HistoryPageResult page = await repository.GetHistoryPageAsync(string.Empty, 950, 50);

            Assert.Equal(2_000, page.TotalCount);
            Assert.Equal(50, page.Items.Count);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task HistoryPagesAreBoundedAndSearchIsUnicodeCaseInsensitive()
    {
        SQLitePCL.Batteries.Init();
        string root = Path.Combine(Path.GetTempPath(), $"kar-history-page-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);

        try
        {
            var repository = new SqliteSearchHistoryRepository(Path.Combine(root, "history.db"));
            await repository.InitializeAsync();
            await repository.SaveQueryAsync("https://example.test/one", "Привет мир");
            await repository.SaveQueryAsync("https://example.test/100%_literal", "Wildcard entry");
            await repository.SaveQueryAsync("https://example.test/other", "Other entry");

            HistoryPageResult firstPage = await repository.GetHistoryPageAsync(string.Empty, 0, 2);
            HistoryPageResult secondPage = await repository.GetHistoryPageAsync(string.Empty, 2, 2);
            HistoryPageResult cyrillicSearch = await repository.GetHistoryPageAsync("ПРИВЕТ", 0, 10);
            HistoryPageResult percentSearch = await repository.GetHistoryPageAsync("%", 0, 10);
            HistoryPageResult underscoreSearch = await repository.GetHistoryPageAsync("_", 0, 10);

            Assert.Equal(3, firstPage.TotalCount);
            Assert.Equal(2, firstPage.Items.Count);
            Assert.Single(secondPage.Items);
            Assert.Single(cyrillicSearch.Items);
            Assert.Equal("Привет мир", cyrillicSearch.Items[0].title);
            Assert.Single(percentSearch.Items);
            Assert.Single(underscoreSearch.Items);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(root, recursive: true);
        }
    }
}
