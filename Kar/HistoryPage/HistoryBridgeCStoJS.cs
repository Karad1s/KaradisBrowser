using System;
using System.IO;
using System.Threading.Tasks;
using CefSharp.Wpf;

namespace Kar.HistoryPage
{
    /// <summary>
    /// Класс-мост для интеграции C# и JavaScript (CefSharp JS Binding).
    /// Предоставляет методы для управления историей посещений из пользовательского интерфейса (веб-страницы).
    /// </summary>
    public class HistoryBridge
    {
        private const int PageSize = 50;
        private readonly ChromiumWebBrowser _browser;

        public HistoryBridge(ChromiumWebBrowser browser)
        {
            _browser = browser ?? throw new ArgumentNullException(nameof(browser));
        }

        public async Task<string> GetHistoryPage(string? searchText, int pageNumber)
        {
            if (!await IsHistoryPageAsync().ConfigureAwait(false))
            {
                return System.Text.Json.JsonSerializer.Serialize(new HistoryPageResult([], 0));
            }

            if (pageNumber < 0 || pageNumber > int.MaxValue / PageSize)
            {
                throw new ArgumentOutOfRangeException(nameof(pageNumber));
            }

            HistoryPageResult page = await Task.Run(() =>
                    App.HistoryRepo.GetHistoryPageAsync(searchText ?? string.Empty, pageNumber * PageSize, PageSize))
                .ConfigureAwait(false);
            return System.Text.Json.JsonSerializer.Serialize(page);
        }

        /// <summary>
        /// Асинхронно очищает всю историю посещений в базе данных.
        /// </summary>
        /// <returns>Задача, представляющая асинхронную операцию.</returns>
        public async Task ClearHistoryAsync()
        {
            if (!await IsHistoryPageAsync().ConfigureAwait(false))
            {
                return;
            }

            await App.HistoryRepo.ClearAsync();
        }

        /// <summary>
        /// Асинхронно удаляет конкретную запись из истории по ее URL.
        /// </summary>
        /// <param name="url">URL-адрес, который необходимо удалить.</param>
        /// <returns>Задача, представляющая асинхронную операцию.</returns>
        public async Task DeleteItem(string url)
        {
            if (!await IsHistoryPageAsync().ConfigureAwait(false))
            {
                return;
            }

            await App.HistoryRepo.DeleteItemAsync(url);
        }

        /// <summary>
        /// Асинхронно получает список наиболее часто посещаемых сайтов.
        /// </summary>
        /// <param name="limit">Максимальное количество возвращаемых записей.</param>
        /// <returns>JSON-строка, содержащая массив популярных сайтов.</returns>
        public async Task<string> GetPopularSites(int limit)
        {
            bool isHomepage = await _browser.Dispatcher
                .InvokeAsync(() => IsHomepageUrl(_browser.Address))
                .Task
                .ConfigureAwait(false);
            if (!isHomepage)
            {
                return "[]";
            }

            var popularSites = await App.HistoryRepo.GetPopularSitesAsync(limit);
            return System.Text.Json.JsonSerializer.Serialize(popularSites);
        }

        private Task<bool> IsHistoryPageAsync()
        {
            return _browser.Dispatcher
                .InvokeAsync(() => IsPageUrl(_browser.Address, BrowserConfig.HistoryHtmlPath))
                .Task;
        }

        private static bool IsHomepageUrl(string url)
        {
            return IsPageUrl(url, BrowserConfig.HomepageHtmlPath);
        }

        private static bool IsPageUrl(string url, string expectedPath)
        {
            try
            {
                return Uri.TryCreate(url, UriKind.Absolute, out Uri? address) &&
                    address.IsFile &&
                    string.Equals(
                        Path.GetFullPath(address.LocalPath),
                        Path.GetFullPath(expectedPath),
                        StringComparison.OrdinalIgnoreCase);
            }
            catch (ArgumentException)
            {
                return false;
            }
        }
    }
}