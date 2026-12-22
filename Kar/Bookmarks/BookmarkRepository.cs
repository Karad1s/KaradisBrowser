using Microsoft.Data.Sqlite;

namespace Kar.Bookmarks;

public sealed class BookmarkDto
{
    public string Url { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
}

public interface IBookmarkRepository
{
    Task InitializeAsync();
    Task<int> ImportAsync(IReadOnlyCollection<BookmarkDto> bookmarks);
    Task<List<BookmarkDto>> GetPageAsync(int offset, int limit);
}

public sealed class SqliteBookmarkRepository : IBookmarkRepository
{
    private readonly string _connectionString;

    public SqliteBookmarkRepository(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath
        }.ToString();
    }

    public async Task InitializeAsync()
    {
        using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();
        using var command = connection.CreateCommand();
        command.CommandText = @"
            CREATE TABLE IF NOT EXISTS ImportedBookmarks (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                Url TEXT NOT NULL UNIQUE,
                Title TEXT NOT NULL
            )";
        await command.ExecuteNonQueryAsync();
    }

    public async Task<int> ImportAsync(IReadOnlyCollection<BookmarkDto> bookmarks)
    {
        ArgumentNullException.ThrowIfNull(bookmarks);

        using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();
        using var transaction = await connection.BeginTransactionAsync();
        using var command = connection.CreateCommand();
        command.Transaction = (SqliteTransaction)transaction;
        command.CommandText = @"
            INSERT INTO ImportedBookmarks (Url, Title)
            VALUES (@url, @title)
            ON CONFLICT(Url) DO UPDATE SET Title = excluded.Title";
        var urlParameter = command.Parameters.Add("@url", SqliteType.Text);
        var titleParameter = command.Parameters.Add("@title", SqliteType.Text);

        int importedCount = 0;
        foreach (BookmarkDto bookmark in bookmarks)
        {
            if (bookmark is null ||
                string.IsNullOrEmpty(bookmark.Url) ||
                bookmark.Url.Length > 8_192 ||
                (bookmark.Title?.Length ?? 0) > 2_048 ||
                !Uri.TryCreate(bookmark.Url, UriKind.Absolute, out Uri? uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
                !string.IsNullOrEmpty(uri.UserInfo))
            {
                continue;
            }

            urlParameter.Value = uri.AbsoluteUri;
            titleParameter.Value = bookmark.Title ?? string.Empty;
            await command.ExecuteNonQueryAsync();
            importedCount++;
        }

        await transaction.CommitAsync();
        return importedCount;
    }

    public async Task<List<BookmarkDto>> GetPageAsync(int offset, int limit)
    {
        offset = Math.Max(0, offset);
        limit = Math.Clamp(limit, 1, 100);
        var bookmarks = new List<BookmarkDto>();
        using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();
        using var command = connection.CreateCommand();
        command.CommandText = @"
            SELECT Url, Title
            FROM ImportedBookmarks
            ORDER BY Id
            LIMIT @limit OFFSET @offset";
        command.Parameters.AddWithValue("@limit", limit);
        command.Parameters.AddWithValue("@offset", offset);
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
}
