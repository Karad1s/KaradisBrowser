using CefSharp;
using CefSharp.Wpf;
using Kar.HistoryPage;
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
            HistoryRepo = new SqliteSearchHistoryRepository("history.db");
            var historyTimer = Stopwatch.StartNew();
            Task historyInitialization = Task.Run(() => HistoryRepo.InitializeAsync());

            // Настройка параметров CefSettings для оптимизации производительности
            CefSettings settings = new CefSettings();

            settings.CachePath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "KaradisBrowser",
                "CEF");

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

            await historyInitialization;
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
            // Корректное освобождение ресурсов и завершение процессов CefSharp
            Cef.Shutdown();
            base.OnExit(e);
        }
    }
}
