using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using WinState = System.Windows.WindowState;
using CefSharp;
using CefSharp.DevTools.Target;
using CefSharp.Wpf;
using Kar.Handlers;
using System.Windows.Threading;

namespace Kar
{
    /// <summary>
    /// Interaction logic for MainWindow.xaml
    /// </summary>
    public partial class MainWindow : Window
    {
        private WinState _prevWindowState;
        private WindowStyle _prevWindowStyle;
        private ResizeMode _prevResizeMode;

        private Rect _normalWindowBounds;

        private readonly Dictionary<TabViewModel, ChromiumWebBrowser> _browserCache = new Dictionary<TabViewModel, ChromiumWebBrowser>();
        private readonly Dictionary<TabViewModel, Homepage.HomeBridgeCStoJS> _homeBridgeCache = new Dictionary<TabViewModel, Homepage.HomeBridgeCStoJS>();
        private readonly Dictionary<TabViewModel, long> _tabIdleStartedAt = new Dictionary<TabViewModel, long>();
        private readonly Dictionary<TabViewModel, DateTime> _tabPreviewCapturedAt = new Dictionary<TabViewModel, DateTime>();
        private readonly HashSet<TabViewModel> _tabPreviewCaptureInProgress = new HashSet<TabViewModel>();
        private readonly DispatcherTimer _tabLifecycleTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(15)
        };
        private readonly DispatcherTimer _memoryMonitorTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(10)
        };
        private TabViewModel? _lastSelectedTab;
        private bool _memoryRefreshInProgress;

        private bool _devToolsVisible = false;

        private enum DevToolsDock
        {
            Bottom, Left, Right, Top
        }
        private DevToolsDock _devToolsDock = DevToolsDock.Bottom;
        private double _devToolsSize =0;

        private TabViewModel? _devToolsTab;

        public MainViewModel ViewModel { get; set; } = null!;

        /// <summary>
        /// Конструктор главного окна. Инициализирует компоненты, 
        /// настраивает вью-модель, подписки на закрытие и изменение коллекции вкладок,
        /// а также динамически привязывает шорткаты.
        /// </summary>
        public MainWindow()
        {
            InitializeComponent();
            SourceInitialized += MainWindow_SourceInitialized;

            if (System.ComponentModel.DesignerProperties.GetIsInDesignMode(this))
            {
                return;
            }

            // Создаем MainViewModel с потокобезопасной службой диспетчеризации
            ViewModel = new MainViewModel(new WpfDispatcherService(this.Dispatcher));
            ViewModel.CloseRequested += () => Close();

            // Обработчик удаления вкладки — очищает кэш браузера для предотвращения утечек памяти
            ViewModel.Tabs.CollectionChanged += (s, e) =>
            {
                if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Remove &&
                    e.OldItems != null)
                {
                    foreach (TabViewModel oldTab in e.OldItems)
                    {
                        _tabIdleStartedAt.Remove(oldTab);
                        _tabPreviewCapturedAt.Remove(oldTab);
                        _tabPreviewCaptureInProgress.Remove(oldTab);
                        DoDelCache(oldTab);
                    }
                }
            };

            _tabLifecycleTimer.Tick += TabLifecycleTimer_Tick;
            _memoryMonitorTimer.Tick += MemoryMonitorTimer_Tick;

            // Ограничиваем максимальные размеры окна текущими границами экрана
            this.SourceInitialized += (s, e) =>
            {
                var screen = GetCurrentScreenBounds(true);
                this.MaxHeight = screen.Height;
                this.MaxWidth = screen.Width;
            };

            ApplyShortcuts();

            this.DataContext = ViewModel;
            SetupTabManager();
            Loaded += MainWindow_Loaded;
        }

        /// <summary>
        /// Управляет толщиной рамки окна при изменении состояния (убирает рамку в режиме Maximized).
        /// </summary>
        private void MainWindow_StateChanged(object sender, EventArgs e)
        {
            if (this.WindowState == WinState.Maximized)
            {
                this.BorderThickness = new Thickness(0);
            }
            else
            {
                this.BorderThickness = new Thickness(1);
            }
        }

        /// <summary>
        /// Регистрирует перехватчик (Hook) оконных сообщений Windows для кастомной обработки геометрии окна.
        /// </summary>
        private void MainWindow_SourceInitialized(object? sender, EventArgs e)
        {
            IntPtr handle = new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(handle)?.AddHook(WindowProc);
        }

        private void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            InitializeTabLifecycleStates();
            _tabLifecycleTimer.Start();
            _memoryMonitorTimer.Start();
            UpdBrowserUI();
        }

        /// <summary>
        /// Обработчик кнопки закрытия окна.
        /// </summary>
        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        /// <summary>
        /// Вызывается при закрытии окна. Сохраняет сессию и освобождает браузеры вкладок.
        /// </summary>
        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            base.OnClosing(e);
            if (e.Cancel)
            {
                return;
            }

            if (ViewModel != null)
            {
                ViewModel.SaveCurrentSession();
            }

            _tabLifecycleTimer.Stop();
            _memoryMonitorTimer.Stop();

            foreach (var tab in _browserCache.Keys.ToArray())
            {
                DoDelCache(tab);
            }
        }

        /// <summary>
        /// Сворачивает окно приложения.
        /// </summary>
        private void MinimizeButton_Click(object sender, RoutedEventArgs e) => this.WindowState = WinState.Minimized;

        /// <summary>
        /// Разворачивает окно на весь экран или восстанавливает его прежний размер.
        /// </summary>
        private void MaximizeButton_Click(object sender, RoutedEventArgs e)
        {
            if (this.WindowState == WinState.Maximized)
            {
                this.WindowState = WinState.Normal;
            }
            else
            {
                this.WindowState = WinState.Maximized;
            }
        }

        /// <summary>
        /// Получает границы экрана для текущего окна с помощью Win32 API.
        /// </summary>
        /// <param name="workingAreaOnly">True, если нужно исключить панель задач (рабочая область), иначе False.</param>
        private Rect GetCurrentScreenBounds(bool workingAreaOnly)
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            IntPtr monitor = MonitorFromWindow(hwnd, 2); // MONITOR_DEFAULTTONEAREST = 2
            if (monitor != IntPtr.Zero)
            {
                MONITORINFO monitorInfo = new MONITORINFO();
                monitorInfo.cbSize = Marshal.SizeOf(typeof(MONITORINFO));
                if (GetMonitorInfo(monitor, ref monitorInfo))
                {
                    var rect = workingAreaOnly ? monitorInfo.rcWork : monitorInfo.rcMonitor;
                    return new Rect(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
                }
            }
            
            return workingAreaOnly
                ? new Rect(SystemParameters.WorkArea.Left, SystemParameters.WorkArea.Top, SystemParameters.WorkArea.Width, SystemParameters.WorkArea.Height)
                : new Rect(0, 0, SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight);
        }

        /// <summary>
        /// Включает или отключает полноэкранный режим (например, при просмотре видео на YouTube).
        /// Скрывает верхнюю панель и строку адреса.
        /// </summary>
        /// <param name="isFullScreen">True для перехода в полноэкранный режим, False для возврата.</param>
        public void ToggleFullScreen(bool isFullScreen)
        {
            Dispatcher.Invoke(() =>
            {
                if (isFullScreen)
                {
                    // Сохраняем текущее состояние перед переходом в полноэкранный режим
                    _prevWindowState = this.WindowState;
                    _prevWindowStyle = this.WindowStyle;
                    _prevResizeMode = this.ResizeMode;

                    if (this.WindowState == WinState.Normal)
                    {
                        _normalWindowBounds = new Rect(this.Left, this.Top, this.Width, this.Height);
                    }

                    var screen = GetCurrentScreenBounds(false);

                    // Убираем рамки и разворачиваем на полный экран
                    this.WindowStyle = WindowStyle.None;
                    this.ResizeMode = ResizeMode.NoResize;
                    this.WindowState = WinState.Normal;

                    this.MaxHeight = double.PositiveInfinity;
                    this.MaxWidth = double.PositiveInfinity;

                    this.Left = screen.Left;
                    this.Top = screen.Top;
                    this.Width = screen.Width;
                    this.Height = screen.Height;

                    // Скрываем элементы управления браузера
                    TopRow.Height = new GridLength(0);
                    PanelControl.Height = new GridLength(0);
                }
                else
                {
                    // Восстанавливаем прежний стиль окна
                    this.WindowState = _prevWindowState;
                    this.WindowStyle = _prevWindowStyle;

                    var workArea = GetCurrentScreenBounds(true);
                    this.MaxHeight = workArea.Height;
                    this.MaxWidth = workArea.Width;

                    if (_prevWindowState == WinState.Normal)
                    {
                        this.WindowState = WinState.Normal;
                        this.Left = _normalWindowBounds.Left;
                        this.Top = _normalWindowBounds.Top;
                        this.Width = _normalWindowBounds.Width;
                        this.Height = _normalWindowBounds.Height;
                    }
                    else
                    {
                        this.WindowState = _prevWindowState;
                    }

                    // Показываем элементы управления обратно
                    TopRow.Height = new GridLength(34);
                    PanelControl.Height = new GridLength(45);
                }
            });
        }

        /// <summary>
        /// Вызывается при выборе поисковой подсказки в выпадающем списке.
        /// </summary>
        private void SuggestionList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (SuggestionList.SelectedItem is string selected)
            {
                UrlTextBox.Text = selected;
                SuggestionPopup.IsOpen = false;

                MapsToUrl(selected);
            }
        }

        /// <summary>
        /// Переводит поисковый запрос подсказки в отформатированный URL во вью-модели.
        /// </summary>
        private void MapsToUrl(string query)
        {
            if (string.IsNullOrWhiteSpace(query)) return;

            if (ViewModel.SelectedTab is { } selectedTab)
            {
                string currentSearchEngine = selectedTab.CurrentSearchEngine ?? ViewModel.GlobalSearchEngine;
                string finalUrl = ViewModel.FormatSearchQuery(query, currentSearchEngine);

                selectedTab.Url = finalUrl;
            }
        }

        /// <summary>
        /// Обработчик изменения ввода в адресной строке. Асинхронно запрашивает автодополнение
        /// и открывает всплывающее окно подсказок SuggestionPopup.
        /// </summary>
        private async void UrlTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!UrlTextBox.IsFocused)
            {
                SuggestionPopup.IsOpen = false;
                return;
            }

            string query = UrlTextBox.Text;

            // Если введено более 2-х символов и это не прямая ссылка
            if (query.Length > 2 && !query.StartsWith("http"))
            {
                await ViewModel.LoadSearchSuggestionsAsync(query);

                if (ViewModel.SearchSuggestions.Any())
                {
                    SuggestionList.ItemsSource = ViewModel.SearchSuggestions;
                    SuggestionPopup.PlacementTarget = UrlTextBox;
                    SuggestionPopup.IsOpen = true;
                }
                else
                {
                    SuggestionPopup.IsOpen = false;
                }
            }
            else
            {
                SuggestionPopup.IsOpen = false;
            }
        }

        /// <summary>
        /// Вызывается при нажатии клавиш в адресной строке. По Enter инициирует переход.
        /// </summary>
        private void UrlTextBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;

                SuggestionPopup.IsOpen = false;

                string userInput = UrlTextBox.Text;
                var selectedTab = ViewModel.SelectedTab;
                if (selectedTab != null)
                {
                    Debug.WriteLine($"Для вкладки выбран: '{selectedTab.CurrentSearchEngine}'\nГлобально: '{ViewModel.GlobalSearchEngine}'");
                    selectedTab.Url = ViewModel.FormatSearchQuery(userInput, selectedTab.CurrentSearchEngine);
                }

                Keyboard.ClearFocus();
            }
        }

        /// <summary>
        /// Настраивает перерисовку браузера при смене активной вкладки во вью-модели.
        /// </summary>
        private void SetupTabManager()
        {
            ViewModel.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName == nameof(ViewModel.SelectedTab))
                {
                    UpdateSelectedTabLifecycle();
                    if (_devToolsVisible && _devToolsTab != ViewModel.SelectedTab)
                    {
                        if (_devToolsTab is not null &&
                            _browserCache.TryGetValue(_devToolsTab, out var devToolsBrowser) &&
                            devToolsBrowser.IsBrowserInitialized)
                        {
                            devToolsBrowser.GetBrowser().CloseDevTools();
                        }

                        _devToolsVisible = false;
                        _devToolsTab = null;
                        CloseDevTools();
                    }
                    UpdBrowserUI();
                    //UpdDevTools();
                }
                else if (e.PropertyName == nameof(ViewModel.SelectedSearchSystem))
                {
                    Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
                    {
                        UrlTextBox.Focus();
                        UrlTextBox.SelectAll();
                    }));
                }
            };
        }

        private void InitializeTabLifecycleStates()
        {
            var selectedTab = ViewModel.SelectedTab;
            _lastSelectedTab = selectedTab;
            long now = Stopwatch.GetTimestamp();

            foreach (var tab in ViewModel.Tabs)
            {
                if (tab == selectedTab)
                {
                    tab.LifecycleState = TabLifecycleState.Active;
                    continue;
                }

                tab.LifecycleState = TabLifecycleState.Inactive;
                _tabIdleStartedAt[tab] = now;
            }
        }

        private void UpdateSelectedTabLifecycle()
        {
            var selectedTab = ViewModel.SelectedTab;
            if (selectedTab == _lastSelectedTab)
            {
                return;
            }

            if (_lastSelectedTab != null && ViewModel.Tabs.Contains(_lastSelectedTab))
            {
                _lastSelectedTab.LifecycleState = TabLifecycleState.Inactive;
                _tabIdleStartedAt[_lastSelectedTab] = Stopwatch.GetTimestamp();
                UpdateBrowserVisibility(_lastSelectedTab);
            }

            if (selectedTab != null)
            {
                _tabIdleStartedAt.Remove(selectedTab);
                selectedTab.LifecycleState = TabLifecycleState.Active;
                UpdateBrowserVisibility(selectedTab);
            }

            _lastSelectedTab = selectedTab;
        }

        private void TabLifecycleTimer_Tick(object? sender, EventArgs e)
        {
            long now = Stopwatch.GetTimestamp();

            foreach (var tab in ViewModel.Tabs.ToArray())
            {
                if (tab == ViewModel.SelectedTab)
                {
                    tab.LifecycleState = TabLifecycleState.Active;
                    _tabIdleStartedAt.Remove(tab);
                    continue;
                }

                if (!_tabIdleStartedAt.TryGetValue(tab, out long idleStartedAt))
                {
                    idleStartedAt = now;
                    _tabIdleStartedAt[tab] = idleStartedAt;
                }

                var elapsedIdle = Stopwatch.GetElapsedTime(idleStartedAt, now);
                var nextState = TabLifecyclePolicy.GetState(false, elapsedIdle);
                if (tab.LifecycleState == nextState)
                {
                    continue;
                }

                tab.LifecycleState = nextState;
                if (nextState == TabLifecycleState.Sleeping)
                {
                    tab.JavascriptHeapBytes = null;
                    DoDelCache(tab);
                }
                else
                {
                    UpdateBrowserVisibility(tab);
                }
            }
        }

        private void UpdateBrowserVisibility(TabViewModel tab)
        {
            if (_browserCache.TryGetValue(tab, out var browser) && browser.IsBrowserInitialized)
            {
                bool hidden = tab.LifecycleState == TabLifecycleState.Background;
                browser.GetBrowser().GetHost().WasHidden(hidden);
            }
        }

        private async void MemoryMonitorTimer_Tick(object? sender, EventArgs e)
        {
            if (_memoryRefreshInProgress)
            {
                return;
            }

            _memoryRefreshInProgress = true;
            try
            {
                foreach (var entry in _browserCache.ToArray())
                {
                    if (!entry.Value.IsBrowserInitialized)
                    {
                        continue;
                    }

                    try
                    {
                        var heapBytes = await TabMemoryMetrics.GetJavascriptHeapBytesAsync(entry.Value);
                        if (_browserCache.TryGetValue(entry.Key, out var currentBrowser) &&
                            currentBrowser == entry.Value)
                        {
                            entry.Key.JavascriptHeapBytes = heapBytes;
                        }
                    }
                    catch (ObjectDisposedException ex)
                    {
                        Debug.WriteLine($"[Memory] Вкладка закрылась во время замера: {ex.Message}");
                    }
                    catch (TaskCanceledException ex)
                    {
                        Debug.WriteLine($"[Memory] Истекло время замера вкладки: {ex.Message}");
                    }
                    catch (InvalidOperationException ex)
                    {
                        Debug.WriteLine($"[Memory] Замер вкладки завершился ошибкой: {ex.Message}");
                    }
                }

                long? sharedCefBytes;
                try
                {
                    sharedCefBytes = TabMemoryMetrics.GetSharedCefWorkingSetBytes();
                }
                catch (System.ComponentModel.Win32Exception ex)
                {
                    Debug.WriteLine($"[Memory] Не удалось получить память процессов CEF: {ex.Message}");
                    sharedCefBytes = null;
                }

                foreach (var tab in ViewModel.Tabs)
                {
                    tab.SharedCefWorkingSetBytes = sharedCefBytes;
                }
            }
            finally
            {
                _memoryRefreshInProgress = false;
            }
        }

        /// <summary>
        /// Основной метод обновления пользовательского интерфейса браузера CefSharp.
        /// Извлекает из кэша или создает новый экземпляр ChromiumWebBrowser для выбранной вкладки,
        /// настраивает JS-мосты и регистрирует кастомные обработчики событий (LifeSpan, Request, Download и др.).
        /// </summary>
        private void UpdBrowserUI()
        {
            var sw = Stopwatch.StartNew();
            var selectedTab = ViewModel.SelectedTab;
            if (selectedTab == null) return;

            if (_devToolsVisible && _devToolsTab != selectedTab)
            {
                if(_devToolsTab!=null&&_browserCache.TryGetValue(_devToolsTab,out var oldbrowser))
                {
                    if (oldbrowser.IsBrowserInitialized)
                    {
                        oldbrowser.GetBrowser().CloseDevTools();
                    }
                }
                CloseDevTools();

                _devToolsVisible = false;
                _devToolsTab = null;
            }

            Debug.WriteLine($"[CEF] SelectedTab: {sw.ElapsedMilliseconds} ms");

            if (_browserCache.TryGetValue(selectedTab,out var cachedBrowser))
            {
                if(BrowserViewHost.Children.Count == 0 || BrowserViewHost.Children[0] != cachedBrowser)
                {
                    BrowserViewHost.Children.Clear();
                    BrowserViewHost.Children.Add(cachedBrowser);
                }

                UpdateBrowserVisibility(selectedTab);
                return;
            }


            if(!TryGetBrowserSize(out var browserSize))
            {
                Dispatcher.BeginInvoke(
                    DispatcherPriority.Loaded,
                    new Action(UpdBrowserUI));
                return;
            }

            var newBrowser = new ChromiumWebBrowser();
            Debug.WriteLine($"[CEF] ChromiumWebBrowser created: {sw.ElapsedMilliseconds} ms");

            var downloadHandler = new CustomDownloadHandler();

            var browserOps = new CefSharpBrowserOperations(newBrowser);
            selectedTab.BrowserOperations = browserOps;

            // Handlers

            downloadHandler.DownloadStateChanged += OnDownloadStateChanged;
            newBrowser.MenuHandler = new CustomMenuHandler();

            newBrowser.LifeSpanHandler = new CustomLifeSpanHandler(url => ViewModel.AddNewTab(url), url => OpenPopupInWindow(url));
            newBrowser.RequestHandler = new CustomRequestHandler(url => ViewModel.AddNewTab(url));
            newBrowser.KeyboardHandler = new CustomKeyboardHandler(this);
            newBrowser.DownloadHandler = downloadHandler;

            // Js bridges

            newBrowser.JavascriptObjectRepository.Settings.LegacyBindingEnabled = true;
            newBrowser.JavascriptObjectRepository.Register("SettingsHandler", new SettingBridge(), options: BindingOptions.DefaultBinder);
            newBrowser.JavascriptObjectRepository.Register(
                "csharpSettingsBridge",
                new Settings.BrowserSettingsBridge(ViewModel.AppSettingsBridge, newBrowser),
                options: BindingOptions.DefaultBinder);
            newBrowser.JavascriptObjectRepository.Register(
                "HistoryBridgeCStoJS",
                new HistoryPage.HistoryBridge(newBrowser),
                options: BindingOptions.DefaultBinder);
            var homeBridge = new Homepage.HomeBridgeCStoJS(
                newBrowser,
                query => ViewModel.FormatSearchQuery(query, selectedTab.CurrentSearchEngine));
            _homeBridgeCache[selectedTab] = homeBridge;
            newBrowser.JavascriptObjectRepository.Register("HomeBridgeCStoJS", homeBridge, options: BindingOptions.DefaultBinder);

            // Title

            newBrowser.TitleChanged += async (s, args) =>
            {
                Dispatcher.Invoke(() =>
                {
                    selectedTab.Title = args.NewValue.ToString() ?? "Загрузка...";
                });

                var webBrowser = (ChromiumWebBrowser)s;
                string CurrentUrl = webBrowser.Address;
                string pageTitle = args.NewValue.ToString() ?? "Без названия";

                // Пропускаем служебные страницы при сохранении в историю
                if (string.IsNullOrWhiteSpace(CurrentUrl) || CurrentUrl.StartsWith("chrome-devtools://") || CurrentUrl.StartsWith("file://") ||
                CurrentUrl.StartsWith("chrome://") || CurrentUrl == "about:blank")
                {
                    return;
                }

                try
                {
                    await App.HistoryRepo.SaveQueryAsync(CurrentUrl, pageTitle);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Ошибка при сохранении истории: {ex.Message}");
                }
            };

            newBrowser.DisplayHandler = new CustomDisplayHandler(selectedTab, Dispatcher, ToggleFullScreen);

            // Address binding
            System.Windows.Data.Binding myBinding = new System.Windows.Data.Binding("Url")
            {
                Source = selectedTab,
                NotifyOnTargetUpdated = true,
                Mode = BindingMode.TwoWay,
            };

            newBrowser.SetBinding(ChromiumWebBrowser.AddressProperty, myBinding);
            Debug.WriteLine($"[CEF] Binding assigned: {sw.ElapsedMilliseconds} ms");

            // Loading

            newBrowser.LoadingStateChanged += OnNewBrowserLoadingStateChanged;

            _browserCache[selectedTab] = newBrowser;

            newBrowser.IsBrowserInitializedChanged += (s, e) =>
            {
                Debug.WriteLine(
                    $"[CEF] IsBrowserInitialized = {newBrowser.IsBrowserInitialized}, {sw.ElapsedMilliseconds} ms");

                if (newBrowser.IsBrowserInitialized)
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (_browserCache.TryGetValue(selectedTab, out var currentBrowser) &&
                            currentBrowser == newBrowser)
                        {
                            UpdateBrowserVisibility(selectedTab);
                        }
                    }));
                }
            };
            newBrowser.FrameLoadStart += (s, e) =>
            {
                if (e.Frame.IsMain)
                    Debug.WriteLine($"[CEF] FrameLoadStart: {e.Url}, {sw.ElapsedMilliseconds} ms");
            };

            newBrowser.FrameLoadEnd += (s, e) =>
            {
                if (e.Frame.IsMain)
                    Debug.WriteLine($"[CEF] FrameLoadEnd: {e.Url}, {sw.ElapsedMilliseconds} ms");
            };

            newBrowser.LoadingStateChanged += (s, e) =>
            {
                Debug.WriteLine(
                    $"[CEF] LoadingStateChanged: " +
                    $"Loading={e.IsLoading}");
            };
            
            

            var activeBrowser = _browserCache[selectedTab];
            Debug.WriteLine($"[CEF] Before Children.Add: {sw.ElapsedMilliseconds} ms");
            // Заменяем текущий отображаемый браузер на активный
            if (BrowserViewHost.Children.Count == 0 || BrowserViewHost.Children[0] != activeBrowser)
            {
                BrowserViewHost.Children.Clear();
                BrowserViewHost.Children.Add(activeBrowser);
            }
            Debug.WriteLine($"[CEF] After Children.Add: {sw.ElapsedMilliseconds} ms");
        }

        private void OnNewBrowserLoadingStateChanged(object? sender, LoadingStateChangedEventArgs e)
        {
            if (e.IsLoading || sender is not ChromiumWebBrowser browser) return;

            Dispatcher.BeginInvoke(DispatcherPriority.Render,
                new Action(() =>
                {
                    var tab = _browserCache
                        .FirstOrDefault(x => x.Value == browser)
                        .Key;

                    // Вкладка уже закрыта.
                    if (tab == null)
                        return;

                    // Пользователь уже переключился
                    // на другую вкладку.
                    if (ViewModel.SelectedTab != tab)
                        return;

                    if (BrowserViewHost.Children.Count == 0 ||
                        BrowserViewHost.Children[0] != browser)
                    {
                        BrowserViewHost.Children.Clear();
                        BrowserViewHost.Children.Add(browser);
                    }

                    browser.LoadingStateChanged -= OnNewBrowserLoadingStateChanged;
                })
                );
        }

        /// <summary>
        /// Удаляет вкладку из кэша браузеров и корректно освобождает связанные ресурсы.
        /// </summary>
        private void DoDelCache(TabViewModel tab)
        {
            if (tab == null) return;

            tab.Dispose();

            if (!_browserCache.ContainsKey(tab)) return;

            var browser = _browserCache[tab];
            if (_homeBridgeCache.Remove(tab, out var homeBridge))
            {
                homeBridge.Dispose();
            }

            if(_devToolsTab == tab)
            {
                if (browser.IsBrowserInitialized)
                {
                    browser.GetBrowser().CloseDevTools();
                }

                CloseDevTools();
                _devToolsVisible = false;
                _devToolsTab = null;
            }

            BindingOperations.ClearAllBindings(browser);

            if (BrowserViewHost.Children.Contains(browser))
            {
                BrowserViewHost.Children.Clear();
            }

            browser.Dispose();
            _browserCache.Remove(tab);
        }

        /// <summary>
        /// Открывает окно инструментов разработчика (Chrome DevTools) для текущей активной вкладки.
        /// </summary>
        public void ShowDevTools()
        {
            Dispatcher.Invoke(() =>
            {
                var selectedTab = ViewModel.SelectedTab;

                if (selectedTab == null)
                    return;

                if (!_browserCache.TryGetValue(selectedTab, out var browser))
                    return;

                if (!browser.IsBrowserInitialized)
                {
                    Debug.WriteLine("[DevTools] Браузер ещё не инициализирован.");
                    return;
                }

                
                if (_devToolsVisible && _devToolsTab == selectedTab)
                {
                    browser.GetBrowser().CloseDevTools();

                    CloseDevTools();

                    _devToolsVisible = false;
                    _devToolsTab = null;

                    Debug.WriteLine("[DevTools] Закрыт.");

                    return;
                }

                
                if (_devToolsVisible && _devToolsTab != null)
                {
                    if (_browserCache.TryGetValue(_devToolsTab, out var oldBrowser))
                    {
                        if (oldBrowser.IsBrowserInitialized)
                        {
                            oldBrowser.GetBrowser().CloseDevTools();
                        }
                    }

                    _devToolsVisible = false;
                    _devToolsTab = null;
                }
                if (_devToolsSize <= 0)
                {
                    _devToolsSize = GetDevToolsSize();
                }

                if(browser.IsBrowserInitialized && browser.GetBrowser() != null)
                {
                    browser.GetBrowser().CloseDevTools();
                }

                SetDevToolsDock(_devToolsDock);

                
                BrowserHost.UpdateLayout();
                DevToolsHost.UpdateLayout();

                if (DevToolsHost.HostHandle == IntPtr.Zero)
                {
                    Debug.WriteLine("[DevTools] HostHandle ещё не создан.");

                    Dispatcher.BeginInvoke(
                        DispatcherPriority.Loaded,
                        new Action(() =>
                        {
                            if(ViewModel.SelectedTab == selectedTab&&_browserCache.TryGetValue(selectedTab,out var currentBrowser))

                            OpenDevTools(selectedTab, browser);
                        }));

                    return;
                }

                OpenDevTools(selectedTab, browser);
            });
        }
        private void OpenDevTools(
                TabViewModel selectedTab,
                ChromiumWebBrowser browser)
        {
            if (!_browserCache.ContainsKey(selectedTab))
                return;

            if (!browser.IsBrowserInitialized)
                return;

            DevToolsHost.UpdateLayout();

            if (DevToolsHost.HostHandle == IntPtr.Zero)
            {
                Debug.WriteLine("[DevTools] HostHandle всё ещё равен нулю.");
                return;
            }

            int width = DevToolsHost.WidthInPixels;
            int height = DevToolsHost.HeightInPixels;

            var windowInfo = new WindowInfo();

            windowInfo.SetAsChild(
                DevToolsHost.HostHandle,
                0,
                0,
                width,
                height
            );

            if (browser.IsBrowserInitialized && browser.GetBrowser() != null)
            {
                browser.GetBrowser().ShowDevTools(windowInfo);
            }

            _devToolsVisible = true;
            _devToolsTab = selectedTab;

            Debug.WriteLine(
                $"[DevTools] Открыт внутри окна: {width}x{height}"
            );
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                DevToolsHost.UpdateLayout();
                DevToolsHost.ResizeDevTools();
                DevToolsHost.Focus();
            }));
        }

        private async void TabPreviewToolTip_Opened(object sender, RoutedEventArgs e)
        {
            if (sender is not ToolTip toolTip ||
                toolTip.DataContext is not TabViewModel tab ||
                !_browserCache.TryGetValue(tab, out ChromiumWebBrowser? browser) ||
                !browser.IsBrowserInitialized)
            {
                return;
            }

            if (tab.PreviewImage is not null &&
                _tabPreviewCapturedAt.TryGetValue(tab, out DateTime capturedAt) &&
                DateTime.UtcNow - capturedAt < TimeSpan.FromSeconds(5))
            {
                return;
            }
            if (!_tabPreviewCaptureInProgress.Add(tab))
            {
                return;
            }

            string? capturedUrl = tab.Url;
            byte[]? screenshot = null;
            try
            {
                using var devToolsClient = browser.GetDevToolsClient();
                var screenshotResponse = await devToolsClient.Page
                    .CaptureScreenshotAsync(CefSharp.DevTools.Page.CaptureScreenshotFormat.Jpeg, 60)
                    .ConfigureAwait(true);
                byte[] capturedScreenshot = screenshotResponse.Data;
                screenshot = capturedScreenshot;

                if (!_browserCache.TryGetValue(tab, out ChromiumWebBrowser? currentBrowser) ||
                    !ReferenceEquals(currentBrowser, browser) ||
                    !string.Equals(tab.Url, capturedUrl, StringComparison.Ordinal))
                {
                    return;
                }

                using var stream = new System.IO.MemoryStream(capturedScreenshot);
                var preview = new BitmapImage();
                preview.BeginInit();
                preview.CacheOption = BitmapCacheOption.OnLoad;
                preview.DecodePixelWidth = 256;
                preview.StreamSource = stream;
                preview.EndInit();
                preview.Freeze();

                tab.PreviewImage = preview;
                _tabPreviewCapturedAt[tab] = DateTime.UtcNow;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[TabPreview] Screenshot capture failed: {ex.GetType().Name}");
            }
            finally
            {
                _tabPreviewCaptureInProgress.Remove(tab);
                if (screenshot is not null)
                {
                    Array.Clear(screenshot);
                }
            }
        }

        private void CloseDevTools()
        {
            

            BrowserRow.Height = new GridLength(1, GridUnitType.Star);
            DevToolsRow.Height = new GridLength(0);
            DevToolsSplitterRow.Height = new GridLength(0);

            BrowserColumn.Width = new GridLength(1, GridUnitType.Star);
            DevToolsColumn.Width = new GridLength(0);
            DevToolsSplitterColumn.Width = new GridLength(0);

            Grid.SetRow(BrowserViewHost, 0);
            Grid.SetColumn(BrowserViewHost, 0);

            Grid.SetRow(DevToolsCont, 0);
            Grid.SetColumn(DevToolsCont, 0);

            Grid.SetRow(DevToolsSplitter, 0);
            Grid.SetColumn(DevToolsSplitter, 0);

            BrowserHost.UpdateLayout();
            // Повторно подключить активный браузер после закрытия DevTools
            var selectedTab = ViewModel?.SelectedTab;
            if (selectedTab != null && _browserCache.TryGetValue(selectedTab, out var activeBrowser))
            {
                if (BrowserViewHost.Children.Count == 0 || BrowserViewHost.Children[0] != activeBrowser)
                {
                    BrowserViewHost.Children.Clear();
                    BrowserViewHost.Children.Add(activeBrowser);
                    activeBrowser.InvalidateVisual();
                }
            }
            
        }

        private double GetDevToolsSize()
        {
            return _devToolsDock switch
            {
                DevToolsDock.Left or DevToolsDock.Right => Math.Max(300, BrowserHost.ActualWidth * 0.40),
                DevToolsDock.Top or DevToolsDock.Bottom => Math.Max(250, BrowserHost.ActualHeight * 0.40),
            
            _=>400
            };
        }

        private void SetDevToolsDock(DevToolsDock dock)
        {
            _devToolsDock = dock;

            BrowserRow.Height = new GridLength(1, GridUnitType.Star);
            BrowserColumn.Width = new GridLength(1, GridUnitType.Star);

            DevToolsSplitterRow.Height = new GridLength(0);
            DevToolsSplitterColumn.Width = new GridLength(0);

            DevToolsRow.Height = new GridLength(0);
            DevToolsColumn.Width = new GridLength(0);

            Grid.SetRow(BrowserViewHost, 0);
            Grid.SetColumn(BrowserViewHost, 0);

            Grid.SetRow(DevToolsSplitter, 0);
            Grid.SetColumn(DevToolsSplitter, 0);

            Grid.SetRow(DevToolsCont, 0);
            Grid.SetColumn(DevToolsCont, 0);

            switch (dock)
            {
                case DevToolsDock.Bottom:

                    BrowserRow.Height =
                        new GridLength(1, GridUnitType.Star);

                    DevToolsSplitterRow.Height =
                        new GridLength(5);

                    DevToolsRow.Height =
                        new GridLength(_devToolsSize, GridUnitType.Pixel);

                    Grid.SetRow(BrowserViewHost, 0);
                    Grid.SetRow(DevToolsSplitter, 1);
                    Grid.SetRow(DevToolsCont, 2);

                    Grid.SetColumn(BrowserViewHost, 0);
                    Grid.SetColumn(DevToolsSplitter, 0);
                    Grid.SetColumn(DevToolsCont, 0);

                    DevToolsSplitter.ResizeDirection =
                        GridResizeDirection.Rows;
                    DevToolsSplitter.HorizontalAlignment =
                        System.Windows.HorizontalAlignment.Stretch;
                    DevToolsSplitter.VerticalAlignment =
                        VerticalAlignment.Stretch;

                    break;


                case DevToolsDock.Top:

                    DevToolsRow.Height =
                        new GridLength(_devToolsSize, GridUnitType.Pixel);

                    DevToolsSplitterRow.Height =
                        new GridLength(5);

                    BrowserRow.Height =
                        new GridLength(1, GridUnitType.Star);

                    Grid.SetRow(DevToolsCont, 0);
                    Grid.SetRow(DevToolsSplitter, 1);
                    Grid.SetRow(BrowserViewHost, 2);

                    Grid.SetColumn(DevToolsCont, 0);
                    Grid.SetColumn(DevToolsSplitter, 0);
                    Grid.SetColumn(BrowserViewHost, 0);

                    DevToolsSplitter.ResizeDirection =
                        GridResizeDirection.Rows;
                    DevToolsSplitter.HorizontalAlignment =
                        System.Windows.HorizontalAlignment.Stretch;
                    DevToolsSplitter.VerticalAlignment =
                        VerticalAlignment.Stretch;
                    break;

                case DevToolsDock.Left:

                    DevToolsColumn.Width =
                        new GridLength(_devToolsSize,GridUnitType.Pixel);

                    DevToolsSplitterColumn.Width =
                        new GridLength(5);

                    BrowserColumn.Width =
                        new GridLength(1, GridUnitType.Star);

                    Grid.SetColumn(DevToolsCont, 0);
                    Grid.SetColumn(DevToolsSplitter, 1);
                    Grid.SetColumn(BrowserViewHost, 2);

                    Grid.SetRow(DevToolsCont, 0);
                    Grid.SetRow(DevToolsSplitter, 0);
                    Grid.SetRow(BrowserViewHost, 0);

                    DevToolsSplitter.ResizeDirection =
                        GridResizeDirection.Columns;
                    DevToolsSplitter.HorizontalAlignment =
                        System.Windows.HorizontalAlignment.Stretch;
                    DevToolsSplitter.VerticalAlignment =
                        VerticalAlignment.Stretch;

                    break;

                case DevToolsDock.Right:

                    BrowserColumn.Width =
                        new GridLength(1, GridUnitType.Star);

                    DevToolsSplitterColumn.Width =
                        new GridLength(5);

                    DevToolsColumn.Width =
                        new GridLength(_devToolsSize, GridUnitType.Pixel);

                    Grid.SetColumn(BrowserViewHost, 0);
                    Grid.SetColumn(DevToolsSplitter, 1);
                    Grid.SetColumn(DevToolsCont, 2);

                    Grid.SetRow(BrowserViewHost, 0);
                    Grid.SetRow(DevToolsSplitter, 0);
                    Grid.SetRow(DevToolsCont, 0);

                    DevToolsSplitter.ResizeDirection =
                        GridResizeDirection.Columns;
                    DevToolsSplitter.HorizontalAlignment =
                        System.Windows.HorizontalAlignment.Stretch;
                    DevToolsSplitter.VerticalAlignment =
                        VerticalAlignment.Stretch;
                    break;
            }
            BrowserHost.UpdateLayout();
            DevToolsHost.UpdateLayout();
            DevToolsHost.ResizeDevTools();
        }

        /// <summary>
        /// Загружает горячие клавиши из файла конфигурации shortcut.yaml 
        /// и динамически регистрирует их привязки (InputBindings) к командам главного окна.
        /// </summary>
        public void ApplyShortcuts()
        {
            var shortcuts = Shortcut.ShortcutLoader.LoadShortcut();
            System.Diagnostics.Debug.WriteLine($"[YAML] Загружено шорткатов из файла: {shortcuts.Count}");
            var gestureConverter = new KeyGestureConverter();
            byte addedBindingsCount = 0;

            foreach (var shortcut in shortcuts)
            {
                try
                {
                    if (gestureConverter.ConvertFromString(shortcut.Gesture) is KeyGesture keyGesture)
                    {
                        ICommand? targetCommand = null;

                        switch (shortcut.Action)
                        {
                            case "NewTab":
                                targetCommand = ViewModel.AddTabCommand;
                                break;
                            case "CloseTab":
                                targetCommand = ViewModel.CloseTabCommand;
                                break;
                            case "OpenSettings":
                                targetCommand = ViewModel.SettingsCommand;
                                break;
                            case "OpenHistory":
                                targetCommand = ViewModel.HistoryCommand;
                                break;
                            case "ToggleFullScreen":
                                targetCommand = new RelayCommand(_ =>
                                {
                                    if (WindowState != WinState.Maximized)
                                    {
                                        ToggleFullScreen(WindowState == WinState.Maximized);
                                    }
                                    else
                                    {
                                        ToggleFullScreen(WindowState == WinState.Normal);
                                    }
                                }); 
                                break;
                            case "ShowDevTools":
                                targetCommand = new RelayCommand(_ => ShowDevTools());
                                break;
                            case "Reload":
                                targetCommand = new RelayCommand(_ =>
                                {
                                    if (ViewModel.SelectedTab is { } selectedTab &&
                                        _browserCache.TryGetValue(selectedTab, out var browser))
                                    {
                                        browser.Reload();
                                    }
                                });
                                break;
                            case "ReopenClosedTab":
                                targetCommand = ViewModel.ReopenClosedTabCommand;
                                break;
                        }

                        if (targetCommand != null)
                        {
                            this.InputBindings.Add(new KeyBinding(targetCommand, keyGesture));
                            addedBindingsCount++;
                        }
                        else
                        {
                            Debug.WriteLine($"[YAML] Действие '{shortcut.Action}' не распознано в switch.");
                        }
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Ошибка при применении горячей клавиши '{shortcut.Gesture}' для действия '{shortcut.Action}': {ex.Message}");
                }
            }
            Debug.WriteLine($"[WPF] Успешно привязано горячих клавиш к окну: {addedBindingsCount}");
        }

        /// <summary>
        /// Открывает всплывающее диалоговое окно (например, для страниц авторизации Google/VK OAuth)
        /// в отдельном дочернем WPF окне.
        /// </summary>
        /// <param name="url">URL-адрес страницы входа.</param>
        public void OpenPopupInWindow(string url)
        {
            var popupBrowser = new ChromiumWebBrowser(url);

            var popupWindow = new Window
            {
                Title = "Авторизация",
                Content = popupBrowser,
                Width = 600,
                Height = 700,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                Owner = this
            };

            popupWindow.Closed += (s, e) =>
            {
                popupBrowser.Dispose();
            };

            popupWindow.Show();
        }

        /// <summary>
        /// Обработчик обновления статуса загрузки. Обновляет модель недавних загрузок.
        /// </summary>
        private void OnDownloadStateChanged(object? sender, DownloadItem e)
        {
            var downloads = ViewModel.RecentDownloads;
            var existingItem = downloads.FirstOrDefault(d => d.Id == e.Id);

            if (existingItem != null)
            {
                existingItem.Update(e);
            }
            else
            {
                var newItem = new DownloadItemModel
                {
                    Id = e.Id
                };
                newItem.Update(e);
                downloads.Insert(0, newItem);

                // Ограничиваем список недавних загрузок пятью элементами
                if (downloads.Count > 5)
                {
                    downloads.RemoveAt(downloads.Count - 1);
                }
            }
        }

        private bool TryGetBrowserSize(out System.Windows.Size size)
        {
            size = new System.Windows.Size(
                Math.Max(1, BrowserViewHost.ActualWidth),
                Math.Max(1, BrowserViewHost.ActualHeight)
                );
            return BrowserViewHost.ActualWidth > 0 && BrowserViewHost.ActualHeight > 0;
        }

        private void AddTabButton_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            var btnBorder = sender as Border;
            if (btnBorder == null) return;

            e.Handled = true;
            if (!SystemParameters.ClientAreaAnimation)
            {
                ViewModel.AddTabCommand.Execute(null);
                return;
            }

            //Получение точных координат кнопки
            System.Windows.Point btnInTopBar = btnBorder.TransformToAncestor(TopBar).Transform(new System.Windows.Point(0, 0));
            System.Windows.Point canvasInTopBar = AnimationOverlay.TransformToAncestor(TopBar).Transform(new System.Windows.Point(0, 0));

            System.Windows.Point btnPosition = new System.Windows.Point(
                btnInTopBar.X - canvasInTopBar.X,
                btnInTopBar.Y - canvasInTopBar.Y
            );


            double targetTabWidth = 140.0;

            btnBorder.Opacity = 0;
            // Копия кнопки новой вкладки
            Border ghostCopy = new Border
            {
                Width = btnBorder.ActualWidth+4,
                Height = btnBorder.ActualHeight+6,
                Background = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#161D31")),
                CornerRadius = new CornerRadius(8,8,0,0),
                BorderBrush = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#14FFFFFF")),
                BorderThickness = new Thickness(1,1,1,0),
                
                
            };

            // Оригинальная кнопка новой вкладки
            Border ghostOriginal = new Border
            {
                Width = btnBorder.ActualWidth,
                Height = btnBorder.ActualHeight,
                Background = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#1AFFFFFF")),
                CornerRadius = new CornerRadius(8),
                RenderTransform = new TranslateTransform()
            };

            Canvas.SetLeft(ghostCopy, btnPosition.X);
            Canvas.SetTop(ghostCopy, btnPosition.Y);
            Canvas.SetLeft(ghostOriginal, btnPosition.X);
            Canvas.SetTop(ghostOriginal, btnPosition.Y);

            AnimationOverlay.Children.Add(ghostCopy);
            AnimationOverlay.Children.Add(ghostOriginal);

            Storyboard sb = new Storyboard();
            Duration duration = new Duration(TimeSpan.FromMilliseconds(220));
            CubicEase easing = new CubicEase { EasingMode = EasingMode.EaseOut };

            // Ориг кнопка уежает вправо на ширину вкладки
            DoubleAnimation moveOriginalAnim = new DoubleAnimation
            {
                To = targetTabWidth + 4, // Сдвиг с margin
                Duration = duration,
                EasingFunction = easing
            };
            Storyboard.SetTarget(moveOriginalAnim, ghostOriginal);
            Storyboard.SetTargetProperty(moveOriginalAnim, new PropertyPath("RenderTransform.(TranslateTransform.X)"));

            // Копия увиличивается в ширину до размера вкладки
            DoubleAnimation expandCopyWidthAnim = new DoubleAnimation
            {
                To = targetTabWidth,
                Duration = duration,
                EasingFunction = easing
            };

            Storyboard.SetTarget(expandCopyWidthAnim, ghostCopy);
            Storyboard.SetTargetProperty(expandCopyWidthAnim, new PropertyPath(FrameworkElement.WidthProperty));

            sb.Children.Add(moveOriginalAnim);
            sb.Children.Add(expandCopyWidthAnim);

            // Создаем вкладку по окончанию анимации
            sb.Completed += (s, ev) =>
            {
                AnimationOverlay.Children.Clear();
                btnBorder.Opacity = 1;

                if (DataContext is MainViewModel vm && vm.AddTabCommand.CanExecute(null)) vm.AddTabCommand.Execute(null);
            };
            sb.Begin();
        }


        /// <summary>
        /// Регистрирует мост настроек настроек с JS для указанного инстанса ChromiumWebBrowser.
        /// </summary>
        private void RegisterSettingsBridge(ChromiumWebBrowser browser)
        {
            if (ViewModel?.AppSettingsBridge == null)
            {
                System.Diagnostics.Debug.WriteLine("[Мост JS] Oшибка: AppSettingsBridge равен null!");
                return;
            }

            browser.JavascriptObjectRepository.Settings.LegacyBindingEnabled = true;

            try
            {
                browser.JavascriptObjectRepository.Register(
                    "csharpSettingsBridge",
                    new Settings.BrowserSettingsBridge(ViewModel.AppSettingsBridge, browser),
                    options: BindingOptions.DefaultBinder);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Мост JS] Ошибка при регистрации csharpSettingsBridge: {ex.Message}");
            }
        }

        /// <summary>
        /// Системная процедура обработки сообщений окна Windows Hook. Перехватывает WM_GETMINMAXINFO.
        /// </summary>
        private IntPtr WindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == 0x0024) // WM_GETMINMAXINFO
            {
                WmGetMinMaxInfo(hwnd, lParam);
                handled = true;
            }
            return IntPtr.Zero;
        }

        // P/Invoke импорт функций Win32 API для корректного разворачивания кастомного окна WPF
        [DllImport("user32.dll")]
        private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MINMAXINFO
        {
            public POINT ptReserved;
            public POINT ptMaxSize;
            public POINT ptMaxPosition;
            public POINT ptMinTrackSize;
            public POINT ptMaxTrackSize;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        /// <summary>
        /// Рассчитывает размеры развернутого окна (Maximized) с учетом текущего монитора и размера панели задач.
        /// Исключает дефолтное поведение Windows, когда кастомное окно без рамок закрывает панель задач.
        /// </summary>
        private void WmGetMinMaxInfo(IntPtr hwnd, IntPtr lParam)
        {
            MINMAXINFO mmi = (MINMAXINFO)Marshal.PtrToStructure<MINMAXINFO>(lParam);

            IntPtr monitor = MonitorFromWindow(hwnd, 2);
            if (monitor != IntPtr.Zero)
            {
                MONITORINFO monitorInfo = new MONITORINFO();
                monitorInfo.cbSize = Marshal.SizeOf(typeof(MONITORINFO));
                GetMonitorInfo(monitor, ref monitorInfo);

                RECT area = (this.WindowStyle == WindowStyle.None) ? monitorInfo.rcMonitor : monitorInfo.rcWork;

                mmi.ptMaxSize.X = Math.Abs(area.Right - area.Left);
                mmi.ptMaxSize.Y = Math.Abs(area.Bottom - area.Top);
                mmi.ptMaxPosition.X = Math.Abs(area.Left);
                mmi.ptMaxPosition.Y = Math.Abs(area.Top);
            }
            Marshal.StructureToPtr(mmi, lParam, true);
        }

        /// <summary>
        /// Вспомогательный класс моста JS для открытия настроек ОС Windows по умолчанию.
        /// </summary>
        public class SettingBridge
        {
            /// <summary>
            /// Запускает встроенный интерфейс настроек приложений ОС Windows по умолчанию.
            /// </summary>
            public void OpenSettings()
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:defaultapps") { UseShellExecute = true });
            }
        }

        private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
        }

        private void Border_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {

        }


        private void DevToolsBottom_Click(object sender, RoutedEventArgs e)
        {
            SetDevToolsDock(DevToolsDock.Bottom);
        }
        private void DevToolsTop_Click(object sender, RoutedEventArgs e)
        {
            SetDevToolsDock(DevToolsDock.Top);
        }
        private void DevToolsLeft_Click(object sender, RoutedEventArgs e)
        {
            SetDevToolsDock(DevToolsDock.Left);
        }
        private void DevToolsRight_Click(object sender, RoutedEventArgs e)
        {
            SetDevToolsDock(DevToolsDock.Right);
        }

        private void DevToolsSplitter_DragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
        {
            if (!_devToolsVisible) return;
            if (_devToolsDock == DevToolsDock.Bottom || _devToolsDock == DevToolsDock.Top)
            {
                _devToolsSize = DevToolsRow.ActualHeight;
            }
            else _devToolsSize = DevToolsColumn.ActualWidth;

            _devToolsSize = Math.Max(200, _devToolsSize);

            DevToolsHost.UpdateLayout();
            DevToolsHost.ResizeDevTools();

            Debug.WriteLine($"[DevTools] Новый размер окно разработчика: {_devToolsSize:0}px");
        }
    }
}