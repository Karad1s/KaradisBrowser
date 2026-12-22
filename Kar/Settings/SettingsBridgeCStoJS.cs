using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Win32;
using System.Windows;
namespace Kar.Settings
{
    /// <summary>
    /// Интерфейс сервиса управления настройками приложения.
    /// Абстрагирует логику чтения и записи конфигурационных данных.
    /// </summary>
    public interface ISettingsService
    {
        /// <summary>Загружает настройки из хранилища.</summary>
        /// <returns>Строка с данными настроек (обычно в формате JSON).</returns>
        string LoadSettings();

        /// <summary>Сохраняет настройки в хранилище.</summary>
        /// <param name="settings">Строка с данными настроек для сохранения.</param>
        void SaveSettings(string settings);
    }

    /// <summary>
    /// Реализация сервиса настроек, использующая локальную файловую систему для хранения данных.
    /// </summary>
    public class FileSettingsService : ISettingsService
    {
        private readonly string _filePath;
        private static readonly Lazy<string> DefaultSettings = new(LoadDefaultSettings);

        /// <summary>
        /// Инициализирует новый экземпляр файлового сервиса настроек.
        /// </summary>
        /// <param name="filePath">Полный путь к файлу конфигурации.</param>
        public FileSettingsService(string filePath) => _filePath = filePath;

        /// <summary>Returns saved settings or the embedded defaults if this is the first launch.</summary>
        public static string DefaultSettingsJson => DefaultSettings.Value;

        public string LoadSettings() =>
            File.Exists(_filePath) ? File.ReadAllText(_filePath) : DefaultSettingsJson;

        public void SaveSettings(string settings)
        {
            string? directory = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(_filePath, settings);
        }

        private static string LoadDefaultSettings()
        {
            using Stream stream = typeof(FileSettingsService).Assembly
                .GetManifestResourceStream("Kar.Settings.DefaultSettings.json") ??
                throw new InvalidOperationException("В сборке отсутствуют настройки по умолчанию.");
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
    }

    /// <summary>
    /// Класс-мост для интеграции C# и JavaScript (CefSharp JS Binding).
    /// Обеспечивает доступ к чтению и записи настроек из пользовательского веб-интерфейса браузера.
    /// </summary>
    public class SettingsBridge
    {
        private readonly ISettingsService _settingsService;
        private readonly IBrowserDataImportService _browserDataImportService;
        private readonly PasswordVaultService? _passwordVaultService;

        /// <summary>
        /// Событие, возникающее при успешном сохранении настроек.
        /// Позволяет другим компонентам приложения (например, UI) реагировать на изменение конфигурации.
        /// </summary>
        public event Action<string>? OnSettingsSaved;

        /// <summary>
        /// Инициализирует новый экземпляр моста настроек с использованием внедрения зависимостей (DI).
        /// </summary>
        /// <param name="settingsService">Сервис для работы с хранилищем настроек.</param>
        public SettingsBridge(
            ISettingsService settingsService,
            IBrowserDataImportService browserDataImportService,
            PasswordVaultService? passwordVaultService = null)
        {
            _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
            _browserDataImportService = browserDataImportService ??
                throw new ArgumentNullException(nameof(browserDataImportService));
            _passwordVaultService = passwordVaultService;
        }
           
        /// <summary>
        /// Вызывается из JavaScript для получения текущих настроек.
        /// </summary>
        /// <returns>Строка с настройками.</returns>
        public string GetSettings() => _settingsService.LoadSettings();

        /// <summary>
        /// Вызывается из JavaScript для сохранения новых настроек.
        /// Перехватывает возможные исключения ввода-вывода.
        /// </summary>
        /// <param name="settings">Новые данные настроек (обычно JSON-строка).</param>
        /// <returns>Возвращает true, если сохранение прошло успешно, иначе false.</returns>
        public bool SaveSettings(string settings)
        {
            Debug.WriteLine("C# успешно получил данные из JavaScript!", "Диагностика моста");
            try
            {
                _settingsService.SaveSettings(settings);
                OnSettingsSaved?.Invoke(settings);
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Ошибка при сохранении настроек: {ex.Message}");
                return false;
            }
        }


        public string GetInstalledBrowsers()
        {
            return JsonSerializer.Serialize(_browserDataImportService.GetInstalledBrowsers());
        }

        public bool IsBrowserRunning(string browserName) =>
            _browserDataImportService.IsBrowserRunning(browserName);

        public Task<string> ImportData(string browserName, string optionsJson) =>
            _browserDataImportService.ImportDataAsync(browserName, optionsJson);

        public async Task<string> GetPasswordVaultStatus()
        {
            if (_passwordVaultService is null)
            {
                return JsonSerializer.Serialize(new PasswordVaultStatus(false, false, 0));
            }

            return JsonSerializer.Serialize(await _passwordVaultService.GetStatusAsync().ConfigureAwait(false));
        }

        public Task<string> CreatePasswordVault(string masterPassword) =>
            _passwordVaultService?.CreateVaultAsync(masterPassword) ??
            Task.FromResult("Ошибка: хранилище паролей недоступно.");

        public Task<string> UnlockPasswordVault(string masterPassword) =>
            _passwordVaultService?.UnlockVaultAsync(masterPassword) ??
            Task.FromResult("Ошибка: хранилище паролей недоступно.");

        public Task<string> LockPasswordVault() =>
            _passwordVaultService?.LockVaultAsync() ??
            Task.FromResult("Ошибка: хранилище паролей недоступно.");

        public Task<string> ImportPasswordsFromCsvAsync(string csvPath) =>
            _passwordVaultService?.ImportCsvFileAsync(csvPath) ??
            Task.FromResult("Ошибка: хранилище паролей недоступно.");
    }

    public sealed class BrowserSettingsBridge
    {
        private readonly SettingsBridge _settingsBridge;
        private readonly CefSharp.Wpf.ChromiumWebBrowser _browser;

        public BrowserSettingsBridge(
            SettingsBridge settingsBridge,
            CefSharp.Wpf.ChromiumWebBrowser browser)
        {
            _settingsBridge = settingsBridge ?? throw new ArgumentNullException(nameof(settingsBridge));
            _browser = browser ?? throw new ArgumentNullException(nameof(browser));
        }

        public async Task<string> GetSettings()
        {
            return await IsSettingsPageAsync().ConfigureAwait(false)
                ? _settingsBridge.GetSettings()
                : "{}";
        }

        public async Task<bool> SaveSettings(string settings)
        {
            if (!await IsSettingsPageAsync().ConfigureAwait(false))
            {
                return false;
            }

            return await _browser.Dispatcher
                .InvokeAsync(() => _settingsBridge.SaveSettings(settings))
                .Task
                .ConfigureAwait(false);
        }

        public async Task<string> GetInstalledBrowsers()
        {
            return await IsSettingsPageAsync().ConfigureAwait(false)
                ? _settingsBridge.GetInstalledBrowsers()
                : "[]";
        }

        public async Task<bool> IsBrowserRunning(string browserName)
        {
            return await IsSettingsPageAsync().ConfigureAwait(false) &&
                _settingsBridge.IsBrowserRunning(browserName);
        }

        public async Task<string> GetPasswordVaultStatus()
        {
            return await IsSettingsPageAsync().ConfigureAwait(false)
                ? await _settingsBridge.GetPasswordVaultStatus().ConfigureAwait(false)
                : JsonSerializer.Serialize(new PasswordVaultStatus(false, false, 0));
        }

        public async Task<string> CreatePasswordVault(string masterPassword)
        {
            return await IsSettingsPageAsync().ConfigureAwait(false)
                ? await _settingsBridge.CreatePasswordVault(masterPassword).ConfigureAwait(false)
                : "Ошибка: управление хранилищем доступно только на странице настроек.";
        }

        public async Task<string> UnlockPasswordVault(string masterPassword)
        {
            return await IsSettingsPageAsync().ConfigureAwait(false)
                ? await _settingsBridge.UnlockPasswordVault(masterPassword).ConfigureAwait(false)
                : "Ошибка: управление хранилищем доступно только на странице настроек.";
        }

        public async Task<string> LockPasswordVault()
        {
            return await IsSettingsPageAsync().ConfigureAwait(false)
                ? await _settingsBridge.LockPasswordVault().ConfigureAwait(false)
                : "Ошибка: управление хранилищем доступно только на странице настроек.";
        }

        public async Task<string> ImportData(string browserName, string optionsJson)
        {
            if (!await IsSettingsPageAsync().ConfigureAwait(false))
            {
                return "Ошибка: импорт доступен только на странице настроек.";
            }

            return await _settingsBridge.ImportData(browserName, optionsJson).ConfigureAwait(false);
        }

        public async Task<string> ImportPasswordsFromCsv()
        {
            if (!await IsSettingsPageAsync().ConfigureAwait(false))
            {
                return "Ошибка: импорт доступен только на странице настроек.";
            }

            PasswordVaultStatus? vaultStatus = JsonSerializer.Deserialize<PasswordVaultStatus>(
                await _settingsBridge.GetPasswordVaultStatus().ConfigureAwait(false));
            if (vaultStatus?.Unlocked != true)
            {
                return "Ошибка: сначала создайте и разблокируйте хранилище в разделе «Пароли».";
            }

            string? csvPath = await _browser.Dispatcher
                .InvokeAsync(() =>
                {
                    var dialog = new OpenFileDialog
                    {
                        Title = "Выберите CSV-файл экспортированных паролей",
                        Filter = "CSV-файлы (*.csv)|*.csv",
                        CheckFileExists = true,
                        Multiselect = false
                    };
                    Window owner = Window.GetWindow(_browser) ??
                        throw new InvalidOperationException("Не удалось определить окно браузера.");
                    return dialog.ShowDialog(owner) == true ? dialog.FileName : null;
                })
                .Task
                .ConfigureAwait(false);

            if (csvPath is null)
            {
                return "Предупреждение: импорт паролей отменён.";
            }

            if (!await IsSettingsPageAsync().ConfigureAwait(false))
            {
                return "Ошибка: импорт доступен только на странице настроек.";
            }

            return await _settingsBridge.ImportPasswordsFromCsvAsync(csvPath).ConfigureAwait(false);
        }

        private Task<bool> IsSettingsPageAsync()
        {
            return _browser.Dispatcher
                .InvokeAsync(() =>
                {
                    try
                    {
                        return Uri.TryCreate(_browser.Address, UriKind.Absolute, out Uri? address) &&
                            address.IsFile &&
                            string.Equals(
                                Path.GetFullPath(address.LocalPath),
                                Path.GetFullPath(BrowserConfig.SettingsHtmlPath),
                                StringComparison.OrdinalIgnoreCase);
                    }
                    catch (ArgumentException)
                    {
                        return false;
                    }
                })
                .Task;
        }
    }
}