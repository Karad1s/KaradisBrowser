using CefSharp;
using CefSharp.Wpf;
using Kar.Bookmarks;
using Kar.HistoryPage;
using Kar.Settings;
using System.IO;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;

namespace Kar
{
    /// <summary>
    /// Interaction logic for App.xaml
    /// </summary>
    public partial class App : System.Windows.Application
    {

        /// <summary>
        /// Репозиторий для хранения и управления историей поиска и посещений.
        /// </summary>
        public static ISearchHistoryRepository HistoryRepo { get; private set; } = null!;
        public static IBookmarkRepository BookmarksRepo { get; private set; } = null!;
        public static IBrowserDataImportService BrowserDataImporter { get; private set; } = null!;
        public static PasswordVaultService PasswordVault { get; private set; } = null!;

        /// <summary>
        /// Вызывается при запуске приложения. Инициализирует CefSharp (Chromium Embedded Framework),
        /// базу данных истории SQLite и настраивает базовые параметры рендеринга.
        /// </summary>
        /// <param name="e">Аргументы события запуска.</param>
        protected override async void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            var startupTimer = Stopwatch.StartNew();

            SQLitePCL.Batteries.Init();
            string browserDataDirectory = BrowserConfig.UserDataDir;
            IReadOnlyList<string> migrationWarnings = Array.Empty<string>();
            try
            {
                migrationWarnings = await BrowserUserDataMigration.MigrateAsync(
                    AppDomain.CurrentDomain.BaseDirectory,
                    Environment.CurrentDirectory,
                    browserDataDirectory,
                    FileSettingsService.DefaultSettingsJson);
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    $"Не удалось перенести пользовательские данные в папку профиля. " +
                    $"Исходные файлы сохранены, но могут остаться в старой папке приложения.\n\n{ex.Message}",
                    "Перенос пользовательских данных",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }

            if (migrationWarnings.Count > 0)
            {
                MessageBox.Show(
                    "Некоторые старые файлы данных не удалось перенести или удалить из папки приложения. " +
                    $"Закройте другие экземпляры браузера и проверьте их вручную: {string.Join(", ", migrationWarnings)}",
                    "Перенос пользовательских данных",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }

            HistoryRepo = new SqliteSearchHistoryRepository(BrowserConfig.HistoryDbPath);
            BookmarksRepo = new SqliteBookmarkRepository(
                Path.Combine(browserDataDirectory, "bookmarks.db"));
            BrowserDataImporter = new BrowserDataImportService(HistoryRepo, BookmarksRepo);
            PasswordVault = new PasswordVaultService(
                Path.Combine(browserDataDirectory, "password-vault.json"));
            var historyTimer = Stopwatch.StartNew();
            Task historyInitialization = Task.Run(() => HistoryRepo.InitializeAsync());
            Task bookmarksInitialization = Task.Run(() => BookmarksRepo.InitializeAsync());

            // Настройка параметров CefSettings для оптимизации производительности
            CefSettings settings = new CefSettings();

            settings.CachePath = Path.Combine(browserDataDirectory, "CEF");

            // Включение аппаратного ускорения GPU и растеризации
            settings.CefCommandLineArgs.Add("enable_gpu", "1");
            settings.CefCommandLineArgs.Add("enable-gpu-rasterization", "1");
            settings.CefCommandLineArgs.Add("enable-begin-frame-scheduling", "1");
            settings.CefCommandLineArgs.Add("ignore-gpu-blocklist", "1");
            settings.SetOffScreenRenderingBestPerformanceArgs();
            settings.CefCommandLineArgs.Add("enable-webgl", "1");

            // Разрешение выполнения нескольких задач CEF в конкурентном режиме
            CefSharpSettings.ConcurrentTaskExecution = true;

            // Разрешение кросс-доменного доступа к локальным файлам (необходимо для работы страниц настроек/истории)
            settings.CefCommandLineArgs.Add("allow-file-access-from-files", "1");
            settings.CefCommandLineArgs.Add("disable-web-security", "1");
            
            // Инициализация инфраструктуры CEF
            var cefTimer = Stopwatch.StartNew();
            if (!Cef.Initialize(settings, performDependencyCheck: true, browserProcessHandler: null))
            {
                throw new InvalidOperationException("Не удалось инициализировать CefSharp.");
            }
            Debug.WriteLine($"[Startup] CEF инициализирован за {cefTimer.ElapsedMilliseconds} мс.");

            await Task.WhenAll(historyInitialization, bookmarksInitialization);
            Debug.WriteLine($"[Startup] База истории готова за {historyTimer.ElapsedMilliseconds} мс.");

            var mainWindow = new MainWindow();
            MainWindow = mainWindow;
            ShutdownMode = ShutdownMode.OnMainWindowClose;
            mainWindow.Show();
            Debug.WriteLine($"[Startup] Главное окно создано за {startupTimer.ElapsedMilliseconds} мс.");
        }

        /// <summary>
        /// Вызывается перед выходом из приложения. Корректно завершает работу CEF.
        /// </summary>
        /// <param name="e">Аргументы события выхода.</param>
        protected override void OnExit(ExitEventArgs e)
        {
            PasswordVault?.Dispose();
            // Корректное освобождение ресурсов и завершение процессов CefSharp
            Cef.Shutdown();
            base.OnExit(e);
        }
    }
}
