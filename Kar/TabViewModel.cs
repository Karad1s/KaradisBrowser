using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using System.Windows.Media;

namespace Kar
{
    /// <summary>
    /// Вью-модель для отдельной вкладки браузера.
    /// Отвечает за состояние вкладки (заголовок, URL, иконка, история навигации) и навигационные команды.
    /// </summary>
    public class TabViewModel : INotifyPropertyChanged, IDisposable
    {
        private string? _title;
        private string? _url;
        private string? _favicon;
        private IBrowserOperations? _browserOperations;
        private string _currentSearchEngine = "Google";
        private readonly IDispatcherService _dispatcherService;
        private TabLifecycleState _lifecycleState = TabLifecycleState.Active;
        private long? _javascriptHeapBytes;
        private long? _sharedCefWorkingSetBytes;
        private ImageSource? _previewImage;

        /// <summary>
        /// Флаг режима инкогнито (приватного просмотра).
        /// </summary>
        public bool isIncognito { get; set; } = false;

        /// <summary>
        /// Список истории навигации внутри текущей вкладки (хранит посещенные URL).
        /// </summary>
        public List<string> NavigationHistory { get; set; } = new List<string>();

        /// <summary>
        /// Текущий индекс в списке истории навигации NavigationHistory.
        /// </summary>
        public int CurrentHistoryIndex { get; set; } = -1;

        /// <summary>
        /// Заголовок веб-страницы вкладки.
        /// </summary>
        public string? Title
        { 
            get => _title;
            set { _title = value; OnPropertyChanged(); }
        }

        /// <summary>
        /// Текущий адрес (URL) веб-страницы вкладки.
        /// </summary>
        public string? Url
        {
            get => _url;
            set 
            { 
                _url = value; 
                PreviewImage = null;
                OnPropertyChanged();
            }
        }

        public ImageSource? PreviewImage
        {
            get => _previewImage;
            set
            {
                if (ReferenceEquals(_previewImage, value))
                {
                    return;
                }

                _previewImage = value;
                OnPropertyChanged();
            }
        }

        /// <summary>
        /// Путь к файлу или URL иконки (Favicon) страницы.
        /// </summary>
        public string? Favicon
        {
            get => _favicon;
            set { _favicon = value; OnPropertyChanged(); }
        }

        /// <summary>
        /// Интерфейс для взаимодействия с движком браузера CefSharp.
        /// Настраивает подписку на изменение адреса.
        /// </summary>
        public IBrowserOperations? BrowserOperations
        {
            get => _browserOperations;
            set
            {
                if (_browserOperations != null)
                {
                    _browserOperations.AddressChanged -= OnBrowserAddressChanged;
                }
                _browserOperations = value;
                if (_browserOperations != null)
                {
                    _browserOperations.AddressChanged += OnBrowserAddressChanged;
                }
                OnPropertyChanged();
            }
        }

        /// <summary>
        /// Поисковая система, выбранная для этой вкладки.
        /// </summary>
        public string CurrentSearchEngine
        {
            get => _currentSearchEngine;
            set
            {
                if(_currentSearchEngine != value)
                {
                    _currentSearchEngine = value;
                    OnPropertyChanged(nameof(CurrentSearchEngine));
                }
            }
        }

        public TabLifecycleState LifecycleState
        {
            get => _lifecycleState;
            set
            {
                if (_lifecycleState == value)
                {
                    return;
                }

                _lifecycleState = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(LifecycleStateName));
            }
        }

        public string LifecycleStateName => LifecycleState switch
        {
            TabLifecycleState.Active => "Активная",
            TabLifecycleState.Inactive => "Неактивная",
            TabLifecycleState.Background => "Фоновая",
            TabLifecycleState.Sleeping => "Спящая",
            _ => throw new ArgumentOutOfRangeException()
        };

        public long? JavascriptHeapBytes
        {
            get => _javascriptHeapBytes;
            set
            {
                if (_javascriptHeapBytes == value)
                {
                    return;
                }

                _javascriptHeapBytes = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(JavascriptHeapUsage));
            }
        }

        public string JavascriptHeapUsage => TabMemoryMetrics.FormatBytes(JavascriptHeapBytes);

        public long? SharedCefWorkingSetBytes
        {
            get => _sharedCefWorkingSetBytes;
            set
            {
                if (_sharedCefWorkingSetBytes == value)
                {
                    return;
                }

                _sharedCefWorkingSetBytes = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(SharedCefWorkingSetUsage));
            }
        }

        public string SharedCefWorkingSetUsage => TabMemoryMetrics.FormatBytes(SharedCefWorkingSetBytes);

        /// <summary>
        /// Команда для перехода назад по истории вкладки.
        /// </summary>
        public ICommand BackCommand { get; }

        /// <summary>
        /// Команда для перехода вперед по истории вкладки.
        /// </summary>
        public ICommand ForwardCommand { get; }

        /// <summary>
        /// Команда перезагрузки страницы.
        /// </summary>
        public ICommand ReloadCommand { get; }

        /// <summary>
        /// Команда перехода на домашнюю страницу.
        /// </summary>
        public ICommand HomeCommand { get; }

        /// <summary>
        /// Инициализирует вью-модель вкладки и привязывает навигационные команды к операциям браузера.
        /// </summary>
        /// <param name="dispatcherService">Сервис для вызова операций в главном потоке.</param>
        public TabViewModel(IDispatcherService dispatcherService)
        {
            _dispatcherService = dispatcherService ?? throw new ArgumentNullException(nameof(dispatcherService));

            BackCommand = new RelayCommand(obj =>
            {
                if (BrowserOperations?.CanGoBack == true)
                {
                    BrowserOperations.GoBack();
                    return;
                }

                MoveInNavigationHistory(-1);
            });
            ForwardCommand = new RelayCommand(obj =>
            {
                if (BrowserOperations?.CanGoForward == true)
                {
                    BrowserOperations.GoForward();
                    return;
                }

                MoveInNavigationHistory(1);
            });
            ReloadCommand = new RelayCommand(obj => BrowserOperations?.Reload());
            HomeCommand = new RelayCommand(obj =>
            {
                string filePath = BrowserConfig.HomepageHtmlPath;

                if (File.Exists(filePath))
                {
                    this.Url = $"file:///{filePath.Replace('\\', '/')}";
                }
            });
        }

        /// <summary>
        /// Обработчик события изменения адреса CEF. 
        /// Обновляет локальную историю навигации вкладки (NavigationHistory) для работы кнопок Вперед/Назад.
        /// </summary>
        private void OnBrowserAddressChanged(object? sender, string newUrl)
        {
            _dispatcherService.Invoke(() => RecordNavigation(newUrl));
        }

        internal void RecordNavigation(string newUrl)
        {
            if (CurrentHistoryIndex >= 0 && CurrentHistoryIndex < NavigationHistory.Count)
            {
                if (NavigationHistory[CurrentHistoryIndex] == newUrl)
                {
                    return;
                }

                if (CurrentHistoryIndex > 0 && NavigationHistory[CurrentHistoryIndex - 1] == newUrl)
                {
                    CurrentHistoryIndex--;
                    return;
                }

                if (CurrentHistoryIndex + 1 < NavigationHistory.Count &&
                    NavigationHistory[CurrentHistoryIndex + 1] == newUrl)
                {
                    CurrentHistoryIndex++;
                    return;
                }
            }

            if (CurrentHistoryIndex >= 0 && CurrentHistoryIndex < NavigationHistory.Count - 1)
            {
                NavigationHistory.RemoveRange(
                    CurrentHistoryIndex + 1,
                    NavigationHistory.Count - CurrentHistoryIndex - 1);
            }

            NavigationHistory.Add(newUrl);
            CurrentHistoryIndex = NavigationHistory.Count - 1;
        }

        private void MoveInNavigationHistory(int offset)
        {
            int targetIndex = CurrentHistoryIndex + offset;
            if (targetIndex < 0 || targetIndex >= NavigationHistory.Count)
            {
                return;
            }

            CurrentHistoryIndex = targetIndex;
            Url = NavigationHistory[targetIndex];
        }

        /// <summary>
        /// Событие изменения свойств для обновления привязок в UI.
        /// </summary>
        public event PropertyChangedEventHandler? PropertyChanged;

        /// <summary>
        /// Безопасный вызов события PropertyChanged с учетом потока UI.
        /// </summary>
        protected void OnPropertyChanged([CallerMemberName] string? Name = null)
        {
            if (_dispatcherService.CheckAccess())
            {
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(Name));
            }
            else
            {
                _dispatcherService.Invoke(() =>
                {
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(Name));
                });
            }
        }

        /// <summary>
        /// Освобождает ресурсы вкладки и отписывается от событий CEF.
        /// </summary>
        public void Dispose()
        {
            PreviewImage = null;
            if (BrowserOperations != null)
            {
                BrowserOperations.AddressChanged -= OnBrowserAddressChanged;
                if (BrowserOperations is IDisposable disposableOps)
                {
                    disposableOps.Dispose();
                }
                BrowserOperations = null;
            }
        }
    }
}
