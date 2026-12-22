using Microsoft.Data.Sqlite;
using System;
using System.Collections.Generic;
using System.Globalization;

namespace Kar.HistoryPage
{
    /// <summary>
    /// Объект передачи данных (DTO), представляющий отдельную запись в истории посещений браузера.
    /// </summary>
    public class HistoryItemDto
    {
        /// <summary>URL-адрес посещенной страницы.</summary>
        public string url { get; set; } = string.Empty;

        /// <summary>Заголовок веб-страницы.</summary>
        public string title { get; set; } = string.Empty;

        /// <summary>Время последнего посещения страницы (в формате UTC строки).</summary>
        public string VisitTime { get; set; } = string.Empty;

        /// <summary>Количество переходов по данному URL.</summary>
        public int VisitCount { get; set; } = 1;
    }

    public sealed record HistoryPageResult(List<HistoryItemDto> Items, long TotalCount);

    /// <summary>
    /// Интерфейс для работы с хранилищем истории браузера.
    /// Определяет основные CRUD-операции.
    /// </summary>
    public interface ISearchHistoryRepository
    {
        /// <summary>Инициализирует базу данных (создает таблицы при их отсутствии).</summary>
        Task InitializeAsync();

        /// <summary>Сохраняет информацию о посещенной странице или обновляет данные существующей.</summary>
        Task SaveQueryAsync(string url, string title);

        /// <summary>Полностью очищает историю посещений.</summary>
        Task ClearAsync();

        /// <summary>Возвращает список всех записей истории.</summary>
        Task<List<HistoryItemDto>> GetHistoryAsync();

        /// <summary>Возвращает страницу истории, при необходимости отфильтрованную по тексту.</summary>
        Task<HistoryPageResult> GetHistoryPageAsync(string searchText, int offset, int limit);

        /// <summary>Возвращает топ самых посещаемых сайтов.</summary>
        Task<List<HistoryItemDto>> GetPopularSitesAsync(int limit);

        /// <summary>Удаляет конкретную запись по URL.</summary>
        Task DeleteItemAsync(string url);

        /// <summary>Объединяет импортированные записи с локальной историей.</summary>
        Task<int> ImportEntriesAsync(IReadOnlyCollection<HistoryItemDto> entries);
    }

    /// <summary>
    /// Реализация репозитория истории посещений с использованием локальной базы данных SQLite.
    /// </summary>
    public class SqliteSearchHistoryRepository : ISearchHistoryRepository
    {
        private readonly string _connectionString;

        /// <summary>
        /// Инициализирует новый экземпляр репозитория.
        /// </summary>
        /// <param name="dbPath">Путь к файлу базы данных SQLite.</param>
        public SqliteSearchHistoryRepository(string dbPath)
        {
            _connectionString = $"Data source = {dbPath}";
        }

        /// <summary>
        /// Создает таблицу SearchHistory, если она не существует, 
        /// а также выполняет миграцию схемы (добавляет колонку VisitCount для старых версий БД).
        /// </summary>
        public async Task InitializeAsync()
        {
            using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync();
            var cmd = conn.CreateCommand();

            cmd.CommandText = @"
                CREATE TABLE IF NOT EXISTS SearchHistory(
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Url TEXT NOT NULL UNIQUE,
                    Title TEXT,
                    VisitTimeUtc TEXT NOT NULL,
                    VisitCount INTEGER DEFAULT 1
                )";

            await cmd.ExecuteNonQueryAsync();

            try
            {
                // Попытка обновления схемы (миграция для совместимости с предыдущими версиями)
                cmd.CommandText = "ALTER TABLE SearchHistory ADD COLUMN VisitCount INTEGER DEFAULT 1";
                await cmd.ExecuteNonQueryAsync();
            }
            catch
            {
                // Колонка уже существует, игнорируем ошибку
            }

            cmd.CommandText = @"
                CREATE INDEX IF NOT EXISTS IX_SearchHistory_VisitTimeUtc
                ON SearchHistory(VisitTimeUtc DESC)";
            await cmd.ExecuteNonQueryAsync();
        }

        /// <summary>
        /// Добавляет новую запись в историю. Если URL уже существует, обновляет заголовок, 
        /// время последнего визита и увеличивает счетчик посещений (Upsert-логика).
        /// </summary>
        /// <param name="url">Посещенный URL.</param>
        /// <param name="title">Заголовок страницы.</param>
        public async Task SaveQueryAsync(string url, string title)
        {
            if (string.IsNullOrWhiteSpace(url)) return;

            using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync();

            // Запрос с использованием конструкции ON CONFLICT для атомарного обновления/вставки
            string upsetQuery = @"
                INSERT INTO SearchHistory (Url, Title, VisitTimeUtc)
                VALUES (@url, @title, @visitTime)
                ON CONFLICT(Url) DO UPDATE SET
                    Title=excluded.Title,
                    VisitTimeUtc=excluded.VisitTimeUtc,
                    VisitCount=SearchHistory.VisitCount + 1";

            using var cmd = new SqliteCommand(upsetQuery, conn);

            cmd.Parameters.AddWithValue("@url", url);
            cmd.Parameters.AddWithValue("@title", title ?? string.Empty);
            cmd.Parameters.AddWithValue("@visitTime", DateTime.UtcNow.ToString("o"));

            await cmd.ExecuteNonQueryAsync();
        }

        /// <summary>
        /// Удаляет все записи из таблицы истории.
        /// </summary>
        public async Task ClearAsync()
        {
            using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync();

            using var cmd = new SqliteCommand("DELETE FROM SearchHistory", conn);
            await cmd.ExecuteNonQueryAsync();
        }

        /// <summary>
        /// Извлекает всю историю посещений, отсортированную по времени по убыванию (от новых к старым).
        /// </summary>
        /// <returns>Список объектов HistoryItemDto.</returns>
        public async Task<List<HistoryItemDto>> GetHistoryAsync()
        {
            var list = new List<HistoryItemDto>();
            using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync();

            string query = "SELECT Url, Title, VisitTimeUtc, VisitCount FROM SearchHistory ORDER BY VisitTimeUtc DESC";
            using var cmd = new SqliteCommand(query, conn);
            using var reader = await cmd.ExecuteReaderAsync();

            while (await reader.ReadAsync())
            {
                list.Add(new HistoryItemDto
                {
                    url = reader.IsDBNull(0) ? string.Empty : reader.GetString(0),
                    title = reader.IsDBNull(1) ? string.Empty : reader.GetString(1),
                    VisitTime = reader.IsDBNull(2) ? string.Empty : reader.GetString(2),
                    VisitCount = reader.IsDBNull(3) ? 1 : reader.GetInt32(3)
                });
            }

            return list;
        }

        public async Task<HistoryPageResult> GetHistoryPageAsync(string searchText, int offset, int limit)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(offset);
            if (limit is < 1 or > 100)
            {
                throw new ArgumentOutOfRangeException(nameof(limit), "History page size must be between 1 and 100.");
            }

            searchText = searchText?.Trim() ?? string.Empty;
            if (searchText.Length > 256)
            {
                throw new ArgumentException("History search text cannot exceed 256 characters.", nameof(searchText));
            }

            using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync();

            string filter = string.IsNullOrEmpty(searchText)
                ? string.Empty
                : " WHERE contains_ignore_case(COALESCE(Title, ''), @query) = 1 OR contains_ignore_case(Url, @query) = 1";
            if (!string.IsNullOrEmpty(searchText))
            {
                conn.CreateFunction<string, string, int>(
                    "contains_ignore_case",
                    (value, query) => value.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ? 1 : 0);
            }

            using var countCommand = conn.CreateCommand();
            countCommand.CommandText = $"SELECT COUNT(*) FROM SearchHistory{filter}";
            if (!string.IsNullOrEmpty(searchText))
            {
                countCommand.Parameters.AddWithValue("@query", searchText);
            }
            long totalCount = Convert.ToInt64(await countCommand.ExecuteScalarAsync(), CultureInfo.InvariantCulture);

            using var pageCommand = conn.CreateCommand();
            pageCommand.CommandText = $@"
                SELECT Url, Title, VisitTimeUtc, VisitCount
                FROM SearchHistory{filter}
                ORDER BY VisitTimeUtc DESC
                LIMIT @limit OFFSET @offset";
            if (!string.IsNullOrEmpty(searchText))
            {
                pageCommand.Parameters.AddWithValue("@query", searchText);
            }
            pageCommand.Parameters.AddWithValue("@limit", limit);
            pageCommand.Parameters.AddWithValue("@offset", offset);

            var items = new List<HistoryItemDto>(limit);
            using var reader = await pageCommand.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                items.Add(new HistoryItemDto
                {
                    url = reader.IsDBNull(0) ? string.Empty : reader.GetString(0),
                    title = reader.IsDBNull(1) ? string.Empty : reader.GetString(1),
                    VisitTime = reader.IsDBNull(2) ? string.Empty : reader.GetString(2),
                    VisitCount = reader.IsDBNull(3) ? 1 : reader.GetInt32(3)
                });
            }

            return new HistoryPageResult(items, totalCount);
        }

        /// <summary>
        /// Удаляет запись из базы данных по точному совпадению URL.
        /// </summary>
        /// <param name="url">URL для удаления.</param>
        public async Task DeleteItemAsync(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return;

            using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync();

            using var cmd = new SqliteCommand("DELETE FROM SearchHistory WHERE Url = @url", conn);
            cmd.Parameters.AddWithValue("@url", url);
            await cmd.ExecuteNonQueryAsync();
        }

        public async Task<int> ImportEntriesAsync(IReadOnlyCollection<HistoryItemDto> entries)
        {
            ArgumentNullException.ThrowIfNull(entries);

            using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync();
            using var transaction = await conn.BeginTransactionAsync();
            using var cmd = conn.CreateCommand();
            cmd.Transaction = (SqliteTransaction)transaction;
            cmd.CommandText = @"
                INSERT INTO SearchHistory (Url, Title, VisitTimeUtc, VisitCount)
                VALUES (@url, @title, @visitTime, @visitCount)
                ON CONFLICT(Url) DO UPDATE SET
                    Title = CASE
                        WHEN excluded.VisitTimeUtc > SearchHistory.VisitTimeUtc THEN excluded.Title
                        ELSE SearchHistory.Title
                    END,
                    VisitTimeUtc = MAX(SearchHistory.VisitTimeUtc, excluded.VisitTimeUtc),
                    VisitCount = MAX(SearchHistory.VisitCount, excluded.VisitCount)";
            var urlParameter = cmd.Parameters.Add("@url", SqliteType.Text);
            var titleParameter = cmd.Parameters.Add("@title", SqliteType.Text);
            var visitTimeParameter = cmd.Parameters.Add("@visitTime", SqliteType.Text);
            var visitCountParameter = cmd.Parameters.Add("@visitCount", SqliteType.Integer);

            int importedCount = 0;
            foreach (HistoryItemDto entry in entries)
            {
                if (entry is null ||
                    string.IsNullOrEmpty(entry.url) ||
                    entry.url.Length > 8_192 ||
                    (entry.title?.Length ?? 0) > 2_048 ||
                    !TryNormalizeWebUrl(entry.url, out string normalizedUrl) ||
                    !DateTimeOffset.TryParse(
                        entry.VisitTime,
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                        out DateTimeOffset visitTime))
                {
                    continue;
                }

                urlParameter.Value = normalizedUrl;
                titleParameter.Value = entry.title ?? string.Empty;
                visitTimeParameter.Value = visitTime.ToString("O", CultureInfo.InvariantCulture);
                visitCountParameter.Value = Math.Max(1, entry.VisitCount);
                await cmd.ExecuteNonQueryAsync();
                importedCount++;
            }

            await transaction.CommitAsync();
            return importedCount;
        }

        /// <summary>
        /// Возвращает список самых популярных сайтов, сортируя их сначала по количеству посещений, 
        /// а затем по времени последнего визита.
        /// </summary>
        /// <param name="limit">Количество возвращаемых записей.</param>
        /// <returns>Список популярных сайтов.</returns>
        public async Task<List<HistoryItemDto>> GetPopularSitesAsync(int limit)
        {
            var list = new List<HistoryItemDto>();
            using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync();

            string query = "SELECT Url, Title, VisitCount FROM SearchHistory ORDER BY VisitCount DESC, VisitTimeUtc DESC LIMIT @limit";
            using var cmd = new SqliteCommand(query, conn);
            cmd.Parameters.AddWithValue("@limit", limit);

            using var reader = await cmd.ExecuteReaderAsync();

            while (await reader.ReadAsync())
            {
                list.Add(new HistoryItemDto
                {
                    url = reader.IsDBNull(0) ? string.Empty : reader.GetString(0),
                    title = reader.IsDBNull(1) ? string.Empty : reader.GetString(1),
                    VisitCount = reader.IsDBNull(2) ? 1 : reader.GetInt32(2)
                });
            }
            return list;
        }

        private static bool TryNormalizeWebUrl(string? value, out string normalizedUrl)
        {
            normalizedUrl = string.Empty;
            if (!Uri.TryCreate(value, UriKind.Absolute, out Uri? uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
                !string.IsNullOrEmpty(uri.UserInfo))
            {
                return false;
            }

            normalizedUrl = uri.AbsoluteUri;
            return true;
        }
    }
}