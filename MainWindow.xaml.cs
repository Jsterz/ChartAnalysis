using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ChartAnalysis.Models;
using ChartAnalysis.Services;

namespace ChartAnalysis
{
    /// <summary>
    /// Interaction logic for MainWindow.xaml.
    /// </summary>
    public partial class MainWindow : Window
    {

        private readonly AiAnalysisService _aiService = new();
        private readonly AiProviderService _providerService = new();
        private readonly StockQuoteService _quoteService = new();
        // One shared daily-close cache for the window's lifetime: coalesces
        // concurrent symbol requests, caps in-flight fetches and replays fresh
        // results; cancelled on the real close path (see MainWindow_Closing).
        private readonly ConstituentTrendCache _trendCache;
        private readonly DispatcherTimer _autoTimer = new();
        private readonly DispatcherTimer _countdownTimer = new();
        private readonly DispatcherTimer _analysisTimeoutTimer = new();
        private readonly DispatcherTimer _quoteTimer = new();
        private MarketIndex _selectedIndex = IndexCatalog.DefaultIndex;
        private IReadOnlyList<IndexConstituent> _indexHeavyweights = IndexCatalog.DefaultIndex.Heavyweights;
        private string _marketContext = string.Empty;
        private IndexSnapshot? _liveIndexSnapshot;

        // The one bound heavyweight list. Quote refreshes copy new values into these
        // rows in place (HeavyweightSync) instead of replacing ItemsSource, so the
        // virtualized list keeps its containers/scroll position between refreshes.
        private readonly ObservableCollection<IndexConstituent> _heavyweightItems = new();

        // Frozen-brush cache behind BrushFromHex: status/badge colours are applied on
        // every analysis step, so parsing and freezing a new brush per call was steady
        // allocation churn during auto mode. Declared before the static brushes below
        // that populate it during type initialization.
        private static readonly Dictionary<string, SolidColorBrush> BrushCache = new(StringComparer.OrdinalIgnoreCase);

        // Countdowns brighten while active so a running timer stands out from static grey info.

        private const double ChartZoomMin = 1.0;
        private const double ChartZoomMax = 3.0;
        private const double ChartZoomStep = 0.25;
        private double _chartZoom = ChartZoomMin;
        private double _viewerZoom = ChartZoomMin;
        private const double PanDragThreshold = 3;
        private bool _chartPanning;
        private bool _chartPanMoved;
        private Point _chartPanStartPoint;
        private double _chartPanStartX;
        private double _chartPanStartY;
        private double _chartPanX;
        private double _chartPanY;
        private bool _viewerPanning;
        private bool _viewerPanMoved;
        private Point _viewerPanStartPoint;
        private double _viewerPanStartX;
        private double _viewerPanStartY;
        private double _viewerPanX;
        private double _viewerPanY;

        private readonly SettingsService _settingsService;
        private AppSettings _settings;
        private bool _forceClose;
        private bool _trayHintShown;
        private bool _loadingSettings;
        private bool _loadingAiFields;
        private CancellationTokenSource? _analysisCts;
        private bool _autoStoppedOnCancel;
        private byte[]? _lastImageBytes;
        private byte[]? _viewerImageBytes;
        private string _lastImageSource = string.Empty;
        private DateTime? _nextRunAt;
        private DateTime? _analysisDeadline;
        private DateTime _lastEntryAlertAt;
        private bool _isBusy;
        private bool _autoRunNowRequested;
        private bool _forceAutoCapture;
        private bool _hasIndexQuotes;
        private DateTime? _lastQuotesUpdatedAt;
        private CancellationTokenSource? _quoteCts;

        private bool _suppressProviderChange;

        // Suppresses only the context menu opened by the release of the right press
        // that dismissed the open market index menu; see ContextMenuPressSuppression.
        private readonly ChartAnalysis.Controls.ContextMenuPressSuppression _marketIndexContextMenuSuppression = new();

        // Set on the real exit path (not hide-to-tray): in-flight async work
        // (the analysis pipeline, quote/model loads) checks it after every
        // await so a continuation can never touch the UI or the cleared
        // history of a window that has already closed.
        private bool _closed;

        // Last-saved AI settings snapshot; the Save button is enabled only while the
        // AI settings fields differ from it (see CaptureAiSettingsSnapshot).
        private string _savedAiProviderName = string.Empty;
        private string _savedAiApiBaseUrl = string.Empty;
        private string _savedAiApiKey = string.Empty;
        private string _savedAiModel = string.Empty;
        private bool _aiComboEditorsHooked;
        // The editable TextBox currently hooked in each AI combo (see
        // HookAiComboBoxEditors): a re-applied template hands the combo a new
        // TextBox instance, so the dictionary both prevents double-subscribing
        // and detects instance changes to re-hook.
        private readonly Dictionary<ComboBox, TextBox> _aiComboEditors = new();
        private int _analysisCount;

        // In-RAM history of AI prompt/response exchanges; the arrow buttons step through it.
        private const int MaxAnalysisHistory = 100;
        // Live market data (heavyweight quotes and chart series) polls at this
        // cadence while the selected market is open, regardless of the slower
        // common interval used by news and auto mode.
        private static readonly TimeSpan LiveMarketRefreshInterval = TimeSpan.FromSeconds(10);

        // History (screenshots + prompt/response payloads) is kept in RAM only for the
        // session - never written to disk - so this byte budget bounds memory use.
        private const long MaxHistoryBytes = 128L * 1024 * 1024;

        // Full-screen previews are decoded at display width instead of native resolution;
        // the full bytes stay available for copy/save and the raw viewer.
        private const int PreviewDecodePixelWidth = 1600;
        private readonly List<AnalysisHistoryEntry> _analysisHistory = new();
        private int _historyPosition = -1;
        private PromptResponseWindow? _promptViewerWindow;
        // Whether the non-modal request/response viewer was showing when the
        // main window went to the tray; the restore path re-shows it only then.
        private bool _promptViewerWasVisible;

        // --- Merged Newsfeed drawer (news feed + economic calendar + heavyweights tabs) ---
        private NewsfeedSettings _newsfeedSettings = new();
        private readonly ObservableCollection<NewsItem> _news = new();
        private readonly ObservableCollection<CalendarItem> _calendar = new();
        private readonly DispatcherTimer _newsfeedRefreshTimer = new();
        private readonly DispatcherTimer _newsfeedCountdownTimer = new();
        private readonly ArticleSummaryService _articleSummaryService = new();
        private CancellationTokenSource? _articleReadCts;
        private int _articleReadVersion;


        private CalendarItem? _nextCalendarEvent;
        // Render cache for the coming-up labels: the 1 Hz tick would otherwise
        // rebuild the same strings every second; re-render only when the event
        // itself or the displayed granularity (second, or minute for events
        // over an hour away) actually changes.
        private CalendarItem? _lastComingUpEvent;
        private int _lastComingUpDisplayValue;
        // Whether any coming-up state (idle or event) has been rendered yet:
        // the idle line must be painted once even before the first event
        // exists, so NextEventText does not sit blank on a fresh start.
        private bool _comingUpRendered;
        private bool _newsfeedRefreshing;

        private TrayIcon? CurrentTray => (System.Windows.Application.Current as App)?.Tray;
        private enum ContentSection { Analysis, Chart, Newsfeed }
        private ContentSection _activeSection = ContentSection.Analysis;
        private bool _syncingSectionRadios;
        private bool _newsfeedOpen;
        private bool _newsfeedImportantOnly;
        private bool _newsfeedPrewarmed;

        private string _chartSymbolKey = string.Empty;

        // Section layers (Analysis / Chart / Newsfeed) swap with a horizontal slide.
        // Each transition bumps the version so stale completion callbacks are ignored.
        private int _sectionTransitionVersion;

        // Inner ScrollViewers of the virtualized lists, found once and reused:
        // the visual-tree walk runs on every refresh and every expired
        // countdown tick, which is not free. Entries are dropped whenever a
        // list's visual tree is rebuilt (Loaded refires on template
        // re-application), because a re-applied template builds a new
        // ScrollViewer instance.
        private readonly Dictionary<ItemsControl, ScrollViewer> _listScrollViewerCache = new();

        public MainWindow(SettingsService settingsService)
        {
            InitializeComponent();

            // Any button outside the menu chrome (header actions, content/banner/viewer
            // buttons) closes an open menu automatically.
            AddHandler(
                System.Windows.Controls.Primitives.ButtonBase.ClickEvent,
                new RoutedEventHandler(WindowButton_ClickCloseMenu),
                handledEventsToo: true);

            // The market index menu stays open until we close it (StaysOpen="True"), so
            // presses outside its popup close it deterministically on the tunnel pass.
            PreviewMouseLeftButtonDown += MainWindow_PreviewMouseLeftButtonDown;
            PreviewMouseDown += MainWindow_PreviewMouseNonLeftButtonDown;
            PreviewMouseUp += MainWindow_PreviewMouseUp;
            MarketIndexPickerButton.ContextMenuOpening += MarketIndexPickerButton_ContextMenuOpening;
            Deactivated += MainWindow_Deactivated;

            _settingsService = settingsService;
            _settings = settingsService.Settings;
            InitializeChartPreferences();

            // Fit inside the work area on smaller/portrait screens.
            var workArea = SystemParameters.WorkArea;
            if (Width > workArea.Width) Width = workArea.Width;
            if (Height > workArea.Height) Height = workArea.Height;

            _trendCache = new ConstituentTrendCache(ConstituentTrendCache.CreateLoader(_quoteService));

            // The About page always shows the running build's metadata.
            AboutVersionText.Text = AppInfo.VersionText;
            MenuVersionText.Text = AppInfo.VersionText;
            AboutDeveloperNameText.Text = AppInfo.DeveloperName;
            AboutDeveloperRoleText.Text = AppInfo.DeveloperRole;
            AboutDeveloperLocationText.Text = AppInfo.DeveloperLocation;

            // ContextMenu.ItemContainerStyle is not applied to items that are already
            // MenuItems, so each picker entry carries the shared dropdown item style
            // explicitly (light text on the dark popup, hover/selected highlights).
            var marketIndexItemStyle = (Style)FindResource("DropdownMenuItemStyle");
            foreach (var index in IndexCatalog.All)
            {
                var item = new MenuItem
                {
                    Header = index.DisplayName,
                    Tag = index,
                    Style = marketIndexItemStyle,
                };
                item.Click += MarketIndexMenuItem_Click;
                MarketIndexMenu.Items.Add(item);
            }
            MarketIndexMenu.PlacementTarget = MarketIndexPickerButton;
            IndexConstituentsList.ItemsSource = _heavyweightItems;

            // Load the saved provider list from ChartAnalysis.json (the same shared document
            // that holds newsfeed, theme and app shell settings).
            LoadProviderSettingsFile();

            // Re-select the provider that was in use when the app last closed.
            var activeProviderId = ProviderSettingsFile.LoadActiveProvider();
            if (!string.IsNullOrWhiteSpace(activeProviderId)
                && AiProviderCatalog.All.Any(p =>
                    p.Id.Equals(activeProviderId, StringComparison.OrdinalIgnoreCase)))
            {
                _settings.ProviderId = activeProviderId;
            }

            InitializeNewsfeed();
            InitializeThemeSettings();

            _autoTimer.Tick += AutoTimer_Tick;
            _countdownTimer.Interval = TimeSpan.FromSeconds(1);
            _countdownTimer.Tick += CountdownTimer_Tick;
            _analysisTimeoutTimer.Interval = TimeSpan.FromSeconds(1);
            _analysisTimeoutTimer.Tick += AnalysisTimeoutTimer_Tick;
            // Interval/start are set by ApplyCommonRefreshInterval (General settings).
            _quoteTimer.Tick += QuoteTimer_Tick;

            SizeChanged += MainWindow_SizeChanged;
            Loaded += MainWindow_Loaded;
            Closing += MainWindow_Closing;
            StateChanged += MainWindow_StateChanged;
            Closed += (_, _) => ThemeManager.ThemeChanged -= ThemeManager_ThemeChanged;
            ThemeManager.ThemeChanged += ThemeManager_ThemeChanged;

            // The 1 Hz coming-up countdown only drives on-screen labels: while
            // the window sits in the tray there is nothing to count down, so
            // park the timer for the whole hidden period (HideToTray/Show both
            // flip IsVisible and run through here).
            IsVisibleChanged += MainWindow_IsVisibleChanged;

            ApplySettingsToUi();
            Topmost = _settings.AlwaysOnTop;

            ResetVerdict();
            UpdateScheduleUi();
            UpdateHistoryNavButtons();
            SetStatus("Ready - toggle Auto to analyze the chart.");

            // Load all background information right away (news feed, economic calendar
            // and heavyweight quotes) so opening the newsfeed view later is instant.
            _ = RefreshIndexQuotesAsync();
            _ = RefreshNewsfeedAsync(resetScroll: true);
        }

        private void MainWindow_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            UpdatePanelWidths();
        }

        /// <summary>Matches the Windows title bar shade to the active colour theme.</summary>
        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            WindowTheme.ApplyTitleBar(this);
        }

        private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            HookAiComboBoxEditors();

            // Background loads were kicked off in the constructor; if they already
            // finished, pre-realize the (hidden) newsfeed panel now that there is a
            // real layout size, so the first open does not hitch on layout.
            PrewarmNewsfeedPanel();

            UpdatePanelWidths();


            // Fill the selected provider's fields (URL, key, model). Only fetch the live
            // model list when there is a URL and either a key or a keyless local endpoint:
            // a prefilled provider with no key yet would just 401 and show an error.
            var provider = AiProviderCatalog.Get(
                (ProviderComboBox.SelectedItem as ComboBoxItem)?.Tag as string);
            if (provider.ApiBaseUrl.Length > 0)
            {
                var canFetchModels = !string.IsNullOrWhiteSpace(provider.ApiKey)
                    || !AiAnalysisService.RequiresApiKey(provider.ApiBaseUrl);
                await ApplyProviderAsync(provider, forceRefresh: canFetchModels, preserveModel: _settings.Model);

                // The window may have been closed while the model list loaded;
                // nothing left to touch here in that case.
                if (_closed) return;
            }
        }

        private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
        {
            // AppTemplate shell behaviour: cancel close when Minimize on close is enabled.
            // With Minimize to tray also enabled, hide to the tray; otherwise minimize
            // normally to the taskbar. ForceClose (tray Exit) bypasses this.
            if (!_forceClose && _settings.MinimizeToTrayOnClose)
            {
                e.Cancel = true;
                if (_settings.MinimizeToTrayOnMinimize)
                {
                    HideToTray();
                    ShowTrayHintOnce();
                }
                else
                {
                    WindowState = WindowState.Minimized;
                }
                return;
            }

            // Past this point the window is really exiting (not hiding to the
            // tray, which returned above and keeps the session): mark it so
            // in-flight async pipelines bail out at their next await instead of
            // touching a closing window or the history being cleared below.
            _closed = true;
            DisposeEmbeddedArticleBrowser();

            // Daily-close history fetches are shared across rows; stop them and drop
            // the cache so late completions cannot touch the closing window.
            _trendCache.CancelAll();

            _newsfeedRefreshTimer.Stop();
            _newsfeedCountdownTimer.Stop();
            // The next-analysis countdown and the AI-timeout countdown have no
            // run left to count down to either.
            _countdownTimer.Stop();
            _analysisTimeoutTimer.Stop();

            _quoteCts?.Cancel();
            _quoteTimer.Stop();

            if (_autoTimer.IsEnabled)
            {
                StopAuto();
            }

            // Remember the provider in use so the next start re-selects it.
            PersistActiveProvider();

            // Stop any in-flight analysis so its continuation cannot touch a closing window.
            _analysisCts?.Cancel();

            // Stop any in-flight article read; its continuation must not touch a closing window.
            _articleReadCts?.Cancel();
            _articleReadCts?.Dispose();
            _articleReadCts = null;

            // Real exit (not close-to-tray, which returned above and keeps the session):
            // drop the in-RAM history with the session; nothing was written to disk.
            // The non-modal viewer must not outlive the history it displays.
            _promptViewerWindow?.Close();
            _analysisHistory.Clear();
            _historyPosition = -1;

            ClearResults(showStatus: false);
        }

        // ===== Menu (right-docked panel with Settings / AI / About tabs) =====

        private const double MenuSidebarWidth = 322;
        private const double MinSideBySideContentWidth = 492;
        private const double SideBySideMinWidth = MenuSidebarWidth + MinSideBySideContentWidth;

        private enum MenuPage { None, Settings, About }

        private MenuPage _activeMenuPage = MenuPage.None;
        private MenuPage _pendingMenuPage = MenuPage.None;
        private int _menuAnimationVersion;
        private bool _menuAnimating;
        private bool _menuClosing;
        private double _sidePanelWidth = 560;
        private bool _panelAnimating;
        private bool _panelClosing;
        private int _panelAnimationVersion;

        /// <summary>Client-area width: panels are arranged inside the window frame.</summary>
        private double ClientWidth => RootGrid.ActualWidth > 0 ? RootGrid.ActualWidth : ActualWidth;

        private bool IsSideBySideLayout => ClientWidth >= SideBySideMinWidth;

        private double MenuPanelTargetWidth()
        {
            var width = IsSideBySideLayout ? MenuSidebarWidth : ClientWidth;
            return width > 0 ? width : MenuSidebarWidth;
        }

        private void WindowButton_ClickCloseMenu(object sender, RoutedEventArgs e)
        {
            if (e.OriginalSource is not DependencyObject source) return;

            var button = FindButtonBase(source);
            if (button is not Button)
            {
                // Ignore ComboBox toggles / RepeatButtons; only real content/header buttons count.
                return;
            }

            if (ReferenceEquals(button, MenuBtn)) return;
            if (MenuPanel.IsAncestorOf(button)
                || SettingsPanel.IsAncestorOf(button)
                || AboutPanel.IsAncestorOf(button))
            {
                return;
            }

            if (MenuPanel.Visibility != Visibility.Visible
                && _activeMenuPage == MenuPage.None
                && _pendingMenuPage == MenuPage.None)
            {
                return;
            }

            if (_menuAnimating && _menuClosing) return;
            CloseMenuAndSettings();
        }

        private static System.Windows.Controls.Primitives.ButtonBase? FindButtonBase(DependencyObject? source)
        {
            while (source is not null)
            {
                if (source is System.Windows.Controls.Primitives.ButtonBase button) return button;
                source = source is Visual || source is System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(source)
                    : LogicalTreeHelper.GetParent(source);
            }

            return null;
        }

        private void MenuBtn_Click(object sender, RoutedEventArgs e)
        {
            // Ignore clicks while a slide animation is in flight (including a page retracting
            // before the menu closes) so the two-tier retraction cannot be interrupted.
            if (_menuAnimating || (_panelAnimating && _panelClosing)) return;

            if (MenuPanel.Visibility == Visibility.Visible)
            {
                CloseMenuAndSettings();
                return;
            }

            // Opening the menu only slides the sidebar in; a tab opens when the user picks it.
            ShowMenuPanel();
            UpdateMenuButtonState();
            UpdateMenuTabStates();
        }

        private void ShowMenuPanel(bool animate = true, Action? onShown = null)
        {
            if (MenuPanel.Visibility == Visibility.Visible && !_menuClosing)
            {
                onShown?.Invoke();
                return;
            }

            var version = ++_menuAnimationVersion;
            var targetWidth = MenuPanelTargetWidth();
            if (!animate)
            {
                _menuAnimating = false;
                _menuClosing = false;
                MenuPanel.BeginAnimation(WidthProperty, null);
                MenuPanel.Width = targetWidth;
                MenuPanel.Visibility = Visibility.Visible;
                onShown?.Invoke();
                return;
            }

            _menuAnimating = true;
            _menuClosing = false;
            MenuPanel.BeginAnimation(WidthProperty, null);
            MenuPanel.Width = 0;
            MenuPanel.Visibility = Visibility.Visible;
            var showAnimation = new DoubleAnimation(0, targetWidth, TimeSpan.FromMilliseconds(180))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };
            showAnimation.Completed += (_, _) =>
            {
                if (version != _menuAnimationVersion) return;
                _menuAnimating = false;
                _menuClosing = false;
                MenuPanel.BeginAnimation(WidthProperty, null);
                MenuPanel.Width = MenuPanelTargetWidth();
                UpdateMenuButtonState();
                onShown?.Invoke();
            };
            MenuPanel.BeginAnimation(WidthProperty, showAnimation);
        }

        private void HideMenuPanel(bool animate = true)
        {
            if (MenuPanel.Visibility != Visibility.Visible) return;

            if (!animate)
            {
                _menuAnimationVersion++;
                _menuAnimating = false;
                _menuClosing = false;
                MenuPanel.BeginAnimation(WidthProperty, null);
                MenuPanel.Width = MenuPanelTargetWidth();
                MenuPanel.Visibility = Visibility.Collapsed;
                UpdateMenuButtonState();
                return;
            }

            if (_menuAnimating && _menuClosing) return;

            var currentWidth = MenuPanel.ActualWidth > 0 ? MenuPanel.ActualWidth : MenuPanel.Width;
            if (double.IsNaN(currentWidth) || currentWidth <= 0) currentWidth = MenuPanelTargetWidth();
            var version = ++_menuAnimationVersion;
            _menuAnimating = true;
            _menuClosing = true;
            var hideAnimation = new DoubleAnimation(currentWidth, 0, TimeSpan.FromMilliseconds(150))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn }
            };
            hideAnimation.Completed += (_, _) =>
            {
                if (version != _menuAnimationVersion) return;
                _menuAnimating = false;
                _menuClosing = false;
                MenuPanel.BeginAnimation(WidthProperty, null);
                MenuPanel.Width = MenuPanelTargetWidth();
                MenuPanel.Visibility = Visibility.Collapsed;
                UpdateMenuButtonState();
            };
            MenuPanel.BeginAnimation(WidthProperty, hideAnimation);
        }

        private void ShowMenuPanelIfHidden()
        {
            if (MenuPanel.Visibility == Visibility.Visible && !_menuClosing) return;
            ShowMenuPanel();
        }

        private void CloseMenuAndSettings()
        {
            CancelPendingPanelShow();

            // Two-tier retraction: an open page panel contracts first, and only once it
            // has fully retracted does the menu itself slide away.
            Action closeMenu = () => HideMenuPanel(animate: true);
            switch (_activeMenuPage)
            {
                case MenuPage.Settings: HideSettingsPanel(animate: true, onHidden: closeMenu); break;
                case MenuPage.About: HideAboutPanel(animate: true, onHidden: closeMenu); break;
                default: closeMenu(); break;
            }

            UpdateMenuTabStates();
        }

        private void UpdateMenuButtonState()
        {
            var open = MenuPanel.Visibility == Visibility.Visible;
            MenuBtn.Background = (Brush)FindResource(open ? "AccentBrush" : "CardHoverBrush");
            MenuBtn.Foreground = (Brush)FindResource(open ? "AccentForegroundBrush" : "TextBrush");
            MenuBtn.FontWeight = open ? FontWeights.SemiBold : FontWeights.Normal;
        }

        private void UpdateMenuTabStates()
        {
            ApplyMenuTabState(SettingsTab, _activeMenuPage == MenuPage.Settings,
                "TabSettingsBrush", "TabSettingsBorderBrush");
            ApplyMenuTabState(AboutTab, _activeMenuPage == MenuPage.About,
                "TabAboutBrush", "TabAboutBorderBrush");
        }

        private void ApplyMenuTabState(Button tab, bool active, string activeBackgroundKey, string activeBorderKey)
        {
            tab.Background = (Brush)FindResource(active ? activeBackgroundKey : "TabInactiveBrush");
            tab.BorderBrush = active ? (Brush)FindResource(activeBorderKey) : Brushes.Transparent;
            tab.Foreground = (Brush)FindResource(active ? "TextBrush" : "LabelBrush");
        }

        private void UpdatePanelWidths()
        {
            var clientWidth = ClientWidth;
            if (clientWidth <= 0) return;

            var sideBySide = IsSideBySideLayout;
            var menuWidth = sideBySide ? MenuSidebarWidth : clientWidth;
            if (!_menuAnimating)
            {
                MenuPanel.Width = menuWidth;
            }

            if (sideBySide)
            {
                _sidePanelWidth = Math.Max(0, clientWidth - menuWidth);
                var menuOffset = new Thickness(0, 0, menuWidth, 0);
                SettingsPanel.Margin = menuOffset;
                AboutPanel.Margin = menuOffset;
            }
            else
            {
                _sidePanelWidth = clientWidth;
                SettingsPanel.Margin = new Thickness(0);
                AboutPanel.Margin = new Thickness(0);
            }

            SettingsPanel.Width = _sidePanelWidth;
            AboutPanel.Width = _sidePanelWidth;
        }

        // Menu tab buttons switch the expanded page (or close it if it is already open).
        private void MenuSettings_Click(object sender, RoutedEventArgs e)
        {
            if (IsMenuPageOpen(MenuPage.Settings))
            {
                CloseSettingsPanel_Click(sender, e);
                return;
            }
            ShowMenuPage(MenuPage.Settings);
        }

        private void MenuAbout_Click(object sender, RoutedEventArgs e)
        {
            if (IsMenuPageOpen(MenuPage.About))
            {
                CloseAboutPanel_Click(sender, e);
                return;
            }
            ShowMenuPage(MenuPage.About);
        }

        private void CloseSettingsPanel_Click(object sender, RoutedEventArgs e)
        {
            CancelPendingPanelShow();
            HideSettingsPanel(animate: true, onHidden: ShowPendingPanel);
        }

        private void CloseAboutPanel_Click(object sender, RoutedEventArgs e)
        {
            CancelPendingPanelShow();
            HideAboutPanel(animate: true, onHidden: ShowPendingPanel);
        }

        // No-engine banner buttons (parity with LocalAiServer). ChartAnalysis has no
        // engine detection yet, so the banner itself stays collapsed; the handlers
        // route like the reference.
        private void OpenInstallGuide_Click(object sender, RoutedEventArgs e) => ShowMenuPage(MenuPage.About);
        private void RecheckEngines_Click(object sender, RoutedEventArgs e)
        {
            // No engine detection in ChartAnalysis yet; nothing to re-check.
        }


        private void PreviewImage_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (sender is not Image image || image.Source is null) return;

            if (e.ClickCount == 2 && _chartZoom > ChartZoomMin + 0.0001)
            {
                _chartPanning = false;
                _chartPanMoved = false;
                if (image.IsMouseCaptured) image.ReleaseMouseCapture();
                ResetChartZoom();
                e.Handled = true;
                return;
            }

            if (_chartZoom <= ChartZoomMin + 0.0001)
            {
                OpenPreviewImageViewer(image);
                e.Handled = true;
                return;
            }

            _chartPanning = true;
            _chartPanMoved = false;
            _chartPanStartPoint = e.GetPosition(ChartPreviewSurface);
            _chartPanStartX = _chartPanX;
            _chartPanStartY = _chartPanY;
            image.CaptureMouse();
            e.Handled = true;
        }

        private void PreviewImage_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
        {
            if (!_chartPanning || sender is not Image || e.LeftButton != System.Windows.Input.MouseButtonState.Pressed)
            {
                return;
            }

            var point = e.GetPosition(ChartPreviewSurface);
            var dx = point.X - _chartPanStartPoint.X;
            var dy = point.Y - _chartPanStartPoint.Y;
            if (!_chartPanMoved)
            {
                if (Math.Abs(dx) < PanDragThreshold && Math.Abs(dy) < PanDragThreshold) return;
                _chartPanMoved = true;
            }

            SetChartPan(_chartPanStartX + dx, _chartPanStartY + dy);
            e.Handled = true;
        }

        private void PreviewImage_MouseLeftButtonUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (!_chartPanning) return;

            var moved = _chartPanMoved;
            _chartPanning = false;
            _chartPanMoved = false;
            if (sender is Image image)
            {
                if (image.IsMouseCaptured) image.ReleaseMouseCapture();
                if (!moved) OpenPreviewImageViewer(image);
            }
            e.Handled = true;
        }

        private void PreviewImage_LostMouseCapture(object sender, System.Windows.Input.MouseEventArgs e)
        {
            _chartPanning = false;
            _chartPanMoved = false;
        }

        /// <summary>
        /// Opens the existing full-screen image viewer for the analyzed chart preview.
        /// Shared by clicking the preview image and its keyboard/mouse gesture.
        /// </summary>
        private void OpenPreviewImageViewer(Image image)
        {
            _viewerImageBytes = _lastImageBytes;

            FullScreenImage.Source = image.Source;
            ViewerStatusText.Text = string.Empty;

            var canExport = _viewerImageBytes is { Length: > 0 };
            CopySnapshotButton.IsEnabled = canExport;

            // Every snapshot starts at 1.0x.
            _viewerZoom = ChartZoomMin;
            ApplyViewerZoom();
            ImageViewerLayer.Visibility = Visibility.Visible;
            UpdateViewerZoomButtons();
        }

        private void ZoomInButton_Click(object sender, RoutedEventArgs e)
        {
            SetChartZoom(_chartZoom + ChartZoomStep);
        }

        private void ZoomOutButton_Click(object sender, RoutedEventArgs e)
        {
            SetChartZoom(_chartZoom - ChartZoomStep);
        }

        private void SetChartZoom(double zoom)
        {
            _chartZoom = Math.Clamp(
                Math.Round(zoom / ChartZoomStep) * ChartZoomStep,
                ChartZoomMin,
                ChartZoomMax);
            ChartZoomTransform.ScaleX = _chartZoom;
            ChartZoomTransform.ScaleY = _chartZoom;
            ApplyChartPan();
            UpdateZoomButtons();
            if (PreviewImage is not null)
            {
                PreviewImage.Cursor = _chartZoom > ChartZoomMin + 0.0001
                    ? System.Windows.Input.Cursors.SizeAll
                    : System.Windows.Input.Cursors.Hand;
            }
        }

        private void ApplyChartPan()
        {
            if (ChartPanTransform is null || PreviewImage is null) return;
            var maxX = Math.Max(0, PreviewImage.ActualWidth * (_chartZoom - ChartZoomMin) / 2.0);
            var maxY = Math.Max(0, PreviewImage.ActualHeight * (_chartZoom - ChartZoomMin) / 2.0);
            _chartPanX = Math.Clamp(_chartPanX, -maxX, maxX);
            _chartPanY = Math.Clamp(_chartPanY, -maxY, maxY);
            ChartPanTransform.X = _chartPanX;
            ChartPanTransform.Y = _chartPanY;
        }

        private void SetChartPan(double x, double y)
        {
            _chartPanX = x;
            _chartPanY = y;
            ApplyChartPan();
        }

        private void ChartPreviewSurface_SizeChanged(object sender, SizeChangedEventArgs e) => ApplyChartPan();

        private void ResetChartZoom()
        {
            _chartPanX = 0;
            _chartPanY = 0;
            SetChartZoom(ChartZoomMin);
        }

        private void UpdateZoomButtons()
        {
            if (ZoomInButton is null || ZoomOutButton is null) return;

            var hasImage = PreviewImage?.Source is not null;
            ZoomInButton.IsEnabled = hasImage && _chartZoom < ChartZoomMax - 0.0001;
            ZoomOutButton.IsEnabled = hasImage && _chartZoom > ChartZoomMin + 0.0001;
        }

        private void ImageViewerLayer_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            CloseImageViewer();
            e.Handled = true;
        }

        private void FullScreenImage_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (sender is not Image image || image.Source is null) return;

            // Double-click while zoomed in returns to fully zoomed out (fit).
            if (e.ClickCount == 2 && _viewerZoom > ChartZoomMin + 0.0001)
            {
                _viewerPanning = false;
                _viewerPanMoved = false;
                if (image.IsMouseCaptured) image.ReleaseMouseCapture();
                _viewerPanX = 0;
                _viewerPanY = 0;
                SetViewerZoom(ChartZoomMin);
                e.Handled = true;
                return;
            }

            // Clicking the expanded chart again returns to the normal Analysis view,
            // the same way Esc closes it. While zoomed in, the click pans instead.
            if (_viewerZoom <= ChartZoomMin + 0.0001)
            {
                CloseImageViewer();
                e.Handled = true;
                return;
            }

            _viewerPanning = true;
            _viewerPanMoved = false;
            _viewerPanStartPoint = e.GetPosition(ImageViewerLayer);
            _viewerPanStartX = _viewerPanX;
            _viewerPanStartY = _viewerPanY;
            image.CaptureMouse();
            e.Handled = true;
        }

        private void FullScreenImage_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
        {
            if (!_viewerPanning || sender is not Image || e.LeftButton != System.Windows.Input.MouseButtonState.Pressed)
            {
                return;
            }

            var point = e.GetPosition(ImageViewerLayer);
            var dx = point.X - _viewerPanStartPoint.X;
            var dy = point.Y - _viewerPanStartPoint.Y;
            if (!_viewerPanMoved)
            {
                if (Math.Abs(dx) < PanDragThreshold && Math.Abs(dy) < PanDragThreshold) return;
                _viewerPanMoved = true;
            }

            SetViewerPan(_viewerPanStartX + dx, _viewerPanStartY + dy);
            e.Handled = true;
        }

        private void FullScreenImage_MouseLeftButtonUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (!_viewerPanning) return;
            _viewerPanning = false;
            _viewerPanMoved = false;
            if (sender is Image image && image.IsMouseCaptured) image.ReleaseMouseCapture();
            e.Handled = true;
        }

        private void FullScreenImage_LostMouseCapture(object sender, System.Windows.Input.MouseEventArgs e)
        {
            _viewerPanning = false;
            _viewerPanMoved = false;
        }

        private void CloseImageViewer()
        {
            if (ImageViewerLayer.Visibility != Visibility.Visible) return;
            ImageViewerLayer.Visibility = Visibility.Collapsed;
            FullScreenImage.Source = null;
            _viewerImageBytes = null;
            _viewerZoom = ChartZoomMin;
            _viewerPanX = 0;
            _viewerPanY = 0;
            ApplyViewerZoom();
        }

        private void ViewerZoomInButton_Click(object sender, RoutedEventArgs e)
        {
            SetViewerZoom(_viewerZoom + ChartZoomStep);
        }

        private void ViewerZoomOutButton_Click(object sender, RoutedEventArgs e)
        {
            SetViewerZoom(_viewerZoom - ChartZoomStep);
        }

        private void ImageViewerLayer_PreviewMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
        {
            if (ImageViewerLayer.Visibility != Visibility.Visible) return;
            SetViewerZoom(_viewerZoom + (e.Delta > 0 ? ChartZoomStep : -ChartZoomStep));
            e.Handled = true;
        }

        private void SetViewerZoom(double zoom)
        {
            _viewerZoom = Math.Clamp(
                Math.Round(zoom / ChartZoomStep) * ChartZoomStep,
                ChartZoomMin,
                ChartZoomMax);
            ApplyViewerZoom();
            UpdateViewerZoomButtons();
        }

        private void ApplyViewerZoom()
        {
            if (ViewerZoomTransform is null) return;
            ViewerZoomTransform.ScaleX = _viewerZoom;
            ViewerZoomTransform.ScaleY = _viewerZoom;
            ApplyViewerPan();
        }

        private void ApplyViewerPan()
        {
            if (ViewerPanTransform is null || FullScreenImage is null) return;
            var maxX = Math.Max(0, FullScreenImage.ActualWidth * (_viewerZoom - ChartZoomMin) / 2.0);
            var maxY = Math.Max(0, FullScreenImage.ActualHeight * (_viewerZoom - ChartZoomMin) / 2.0);
            _viewerPanX = Math.Clamp(_viewerPanX, -maxX, maxX);
            _viewerPanY = Math.Clamp(_viewerPanY, -maxY, maxY);
            ViewerPanTransform.X = _viewerPanX;
            ViewerPanTransform.Y = _viewerPanY;
            FullScreenImage.Cursor = _viewerZoom > ChartZoomMin + 0.0001
                ? System.Windows.Input.Cursors.SizeAll
                : System.Windows.Input.Cursors.Arrow;
        }

        private void SetViewerPan(double x, double y)
        {
            _viewerPanX = x;
            _viewerPanY = y;
            ApplyViewerPan();
        }

        private void FullScreenImage_SizeChanged(object sender, SizeChangedEventArgs e) => ApplyViewerPan();

        private void UpdateViewerZoomButtons()
        {
            if (ViewerZoomInButton is null || ViewerZoomOutButton is null) return;
            var hasImage = FullScreenImage?.Source is not null;
            ViewerZoomInButton.IsEnabled = hasImage && _viewerZoom < ChartZoomMax - 0.0001;
            ViewerZoomOutButton.IsEnabled = hasImage && _viewerZoom > ChartZoomMin + 0.0001;
        }

        private void CopySnapshotButton_Click(object sender, RoutedEventArgs e)
        {
            if (_viewerImageBytes is not { Length: > 0 } bytes) return;

            try
            {
                Clipboard.SetImage(CreateBitmapImage(bytes, null));
                ViewerStatusText.Text = "Copied to the clipboard.";
                SetStatus("Snapshot copied to the clipboard.");
            }
            catch (Exception ex)
            {
                ViewerStatusText.Text = "Could not copy the snapshot.";
                SetStatus("Could not copy snapshot: " + ex.Message, true);
            }

            e.Handled = true;
        }

        /// <summary>
        /// Opens the request/response viewer for the selected history entry. The window is
        /// non-modal so the arrow buttons can step through the analysis history while it is open.
        /// </summary>
        private void ShowRawExchangeButton_Click(object sender, RoutedEventArgs e)
        {
            if (_promptViewerWindow is { IsLoaded: true })
            {
                _promptViewerWindow.Activate();
                return;
            }

            PromptResponseWindow viewer;
            if (_analysisHistory.Count == 0)
            {
                // Nothing stored yet: still allow inspecting the most recent attempt (e.g. a
                // failed exchange, whose prompt/response live on the AI service).
                var prompt = _aiService.LastRequestText;
                var response = _aiService.LastResponseText;
                if (string.IsNullOrWhiteSpace(prompt) && string.IsNullOrWhiteSpace(response))
                {
                    SetStatus("No AI request has been sent yet - run an analysis first.", true);
                    return;
                }

                viewer = new PromptResponseWindow(prompt, response, _lastImageBytes)
                {
                    Owner = this,
                    Title = "AI request & response - latest attempt"
                };
            }
            else
            {
                // The position can be stale (history cleared on exit, eviction
                // edge cases) - never index the list blindly.
                if (_historyPosition < 0 || _historyPosition >= _analysisHistory.Count) return;

                var entry = _analysisHistory[_historyPosition];
                viewer = new PromptResponseWindow(
                    entry.Prompt, entry.RawResponse, LoadChartPng(entry))
                {
                    Owner = this
                };
                ApplyViewerCaption(viewer);
            }

            viewer.Closed += (_, _) => _promptViewerWindow = null;
            _promptViewerWindow = viewer;
            viewer.Show();
        }

        /// <summary>
        /// Copies the analysis currently displayed (the entry at the history position, so
        /// it works while browsing older results too) as plain formatted text to the
        /// clipboard. Fully synchronous: no await, so nothing can touch the UI after close.
        /// </summary>
        private void CopyAnalysisButton_Click(object sender, RoutedEventArgs e)
        {
            // The position can be stale (history cleared on exit, eviction edge cases) -
            // never index the list blindly; the same guard the raw viewer uses.
            if (_historyPosition < 0 || _historyPosition >= _analysisHistory.Count) return;

            var entry = _analysisHistory[_historyPosition];
            try
            {
                Clipboard.SetText(BuildAnalysisReportText(entry), TextDataFormat.UnicodeText);
                SetStatus("Analysis copied.");
            }
            catch (Exception ex)
            {
                // The clipboard is shared OS state - another process can hold it open
                // (OLE_E_CLIPLOCK / OpenClipboard failures). Report, never crash.
                SetStatus("Could not copy the analysis: " + ex.Message, true);
            }

            e.Handled = true;
        }

        /// <summary>
        /// Saves the displayed analysis through a Save dialog: the TXT option writes the
        /// same formatted text as Copy analysis; the JSON option writes the raw AI JSON
        /// verbatim and nothing else. User-chosen save locations get plain File.WriteAllText
        /// (the snapshot save dialog already writes PNGs this way) - a failure is a status
        /// message, never a crash.
        /// </summary>
        private void SaveReportButton_Click(object sender, RoutedEventArgs e)
        {
            if (_historyPosition < 0 || _historyPosition >= _analysisHistory.Count) return;

            var entry = _analysisHistory[_historyPosition];
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Save analysis report",
                Filter = "Text report (*.txt)|*.txt|JSON report (*.json)|*.json",
                DefaultExt = ".txt",
                AddExtension = true,

                // Timestamp-based default; the format contains only filename-safe
                // characters (the "current" analysis is what is shown, not "now").
                // Invariant culture: th-TH/ar-SA calendars would otherwise change
                // the documented yyyy-MM-dd_HHmm shape of the default filename.
                FileName = $"ChartAnalysis_{entry.Timestamp.ToString("yyyy-MM-dd_HHmm", CultureInfo.InvariantCulture)}.txt"
            };

            if (dialog.ShowDialog(this) != true) return;

            // Honour an explicitly typed .json extension even if the TXT filter was
            // still selected - the extension is the user's real intent.
            var asJson = dialog.FilterIndex == 2
                || dialog.FileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase);

            try
            {
                File.WriteAllText(
                    dialog.FileName,
                    asJson ? GetRawAnalysisJson(entry) : BuildAnalysisReportText(entry));
                SetStatus("Report saved to " + dialog.FileName);
            }
            catch (Exception ex)
            {
                // Read-only folders, full drives, a USB stick pulled between the dialog
                // and the write - all arrive here as one status line.
                SetStatus("Could not save the report: " + ex.Message, true);
            }

            e.Handled = true;
        }

        /// <summary>
        /// The raw AI JSON for an entry: the prettified payload the parser stored on the
        /// result, falling back to the verbatim response body if that is unavailable.
        /// </summary>
        private static string GetRawAnalysisJson(AnalysisHistoryEntry entry)
        {
            return !string.IsNullOrWhiteSpace(entry.Result.RawJson)
                ? entry.Result.RawJson
                : entry.RawResponse;
        }

        private void PreviousAnalysisButton_Click(object sender, RoutedEventArgs e)
        {
            if (_historyPosition <= 0) return;

            _historyPosition--;
            ShowHistoryEntryAtPosition();
        }

        private void NextAnalysisButton_Click(object sender, RoutedEventArgs e)
        {
            if (_historyPosition >= _analysisHistory.Count - 1) return;

            _historyPosition++;
            ShowHistoryEntryAtPosition();
        }

        /// <summary>
        /// Shows the selected history entry on the main screen only: analyzed chart,
        /// AI verdict and the lower analysis cards (plus its chart screenshot). The
        /// heavyweight column in the newsfeed view is deliberately not touched - it
        /// always shows the live quotes. An open request/response viewer follows along.
        /// </summary>
        private void ShowHistoryEntryAtPosition()
        {
            UpdateHistoryNavButtons();

            var entry = _analysisHistory[_historyPosition];
            DisplayResult(entry.Result);
            UpdateCapturedBadge(entry);
            ResetChartZoom();

            var chartPng = LoadChartPng(entry);
            if (chartPng is not null)
            {
                UpdatePreview(chartPng);
            }
            else
            {
                _lastImageBytes = null;
                PreviewImage.Source = null;
                PreviewPlaceholder.Text = "Chart screenshot is no longer available for this analysis.";
                PreviewPlaceholder.Visibility = Visibility.Visible;
                ResetChartZoom();
            }

            SetStatus($"Viewing analysis {_historyPosition + 1} of {_analysisHistory.Count} "
                + $"({entry.Timestamp:HH:mm:ss})."
                + (_isBusy ? " A new analysis is still running in the background…" : string.Empty));

            if (_promptViewerWindow is { IsLoaded: true } viewer)
            {
                viewer.UpdateEntry(entry.Prompt, entry.RawResponse, LoadChartPng(entry));
                ApplyViewerCaption(viewer);
            }
        }

        private void ApplyViewerCaption(PromptResponseWindow viewer)
        {
            var entry = _analysisHistory[_historyPosition];
            viewer.Title = $"AI request & response - analysis {_historyPosition + 1} of "
                + $"{_analysisHistory.Count} · {entry.Timestamp:HH:mm:ss}";
        }

        /// <summary>
        /// Left arrow is dead at the oldest entry, right arrow at the newest. The copy/save
        /// report buttons follow the same position: they act on the entry currently
        /// displayed, so they stay dead until one exists - and stay usable while an analysis
        /// runs in the background, exactly like the arrows (history browsing never locks).
        /// </summary>
        private void UpdateHistoryNavButtons()
        {
            PreviousAnalysisButton.IsEnabled = _historyPosition > 0;
            NextAnalysisButton.IsEnabled = _historyPosition < _analysisHistory.Count - 1;

            // The position can be stale after a clear/eviction; never derive "has an
            // analysis" from the count alone.
            var hasEntry = _historyPosition >= 0 && _historyPosition < _analysisHistory.Count;
            HistoryPositionText.Text = hasEntry
                ? $"{_historyPosition + 1} of {_analysisHistory.Count}"
                : $"0 of 0";
            CopyAnalysisButton.IsEnabled = hasEntry;
            SaveReportButton.IsEnabled = hasEntry;
            UpdateZoomButtons();
        }

        /// <summary>
        /// Stores a completed analysis (result, prompt, response body and the chart screenshot
        /// that accompanied it) in the in-RAM analysis history. Nothing is written to disk;
        /// history is capped by entry count and by total stored bytes, evicting the
        /// oldest entries first.
        /// </summary>
        private void AddAnalysisHistoryEntry(
            AnalysisResult result,
            byte[] chartPng,
            string source,
            IndexSnapshot indexSnapshot)
        {
            _analysisHistory.Add(new AnalysisHistoryEntry
            {
                Result = result,
                Prompt = _aiService.LastRequestText,
                RawResponse = _aiService.LastResponseText,

                // Full-resolution bytes are kept in RAM for the session only.
                ChartPng = chartPng,
                ChartPngLength = chartPng.LongLength,
                Source = source,
                Timestamp = DateTime.Now,
                Model = _settings.Model,
                IndexSnapshot = indexSnapshot
            });

            EvictAnalysisHistory();

            // A new analysis becomes the selected entry; an open viewer follows straight away.
            _historyPosition = _analysisHistory.Count - 1;
            UpdateHistoryNavButtons();

            if (_promptViewerWindow is { IsLoaded: true } viewer)
            {
                var entry = _analysisHistory[_historyPosition];
                viewer.UpdateEntry(entry.Prompt, entry.RawResponse, LoadChartPng(entry));
                ApplyViewerCaption(viewer);
            }
        }

        /// <summary>Returns a history entry's in-RAM screenshot bytes, or null when it has none.</summary>
        private static byte[]? LoadChartPng(AnalysisHistoryEntry entry)
        {
            return entry.ChartPng is { Length: > 0 } bytes ? bytes : null;
        }

        /// <summary>Evicts oldest entries past the count/byte caps.</summary>
        private void EvictAnalysisHistory()
        {
            while (_analysisHistory.Count > 1
                && (_analysisHistory.Count > MaxAnalysisHistory || TotalHistoryBytes() > MaxHistoryBytes))
            {
                _analysisHistory.RemoveAt(0);
            }
        }

        private long TotalHistoryBytes()
        {
            long total = 0;
            foreach (var entry in _analysisHistory)
            {
                total += entry.ChartPngLength + 2L * (entry.Prompt.Length + entry.RawResponse.Length);
            }
            return total;
        }

        private bool IsAnyDropdownOpen() =>
            ThemeCombo.IsDropDownOpen
            || ProviderComboBox.IsDropDownOpen
            || ModelComboBox.IsDropDownOpen
            || MarketIndexMenu.IsOpen
            || StrategyComboBox.IsDropDownOpen;

        // Editable text entries, dropdowns and sliders keep their own Tab/arrow key
        // handling. Read-only selectable text (SelectableTextStyle) does not block them.
        private static bool IsEditableTextInputFocused() =>
            System.Windows.Input.Keyboard.FocusedElement switch
            {
                System.Windows.Controls.Primitives.TextBoxBase textBox => !textBox.IsReadOnly,
                PasswordBox => true,
                ComboBox => true,
                Slider => true,
                _ => false,
            };

        private void MainWindow_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            // Keyboard context-menu gestures (Shift+F10, Apps) must never be swallowed by
            // a suppression left behind by an unfinished mouse gesture.
            _marketIndexContextMenuSuppression.OnKeyDown();

            // On the Analysis page, Left/Right step through the stored analysis history
            // like the header arrows. Skip while typing, dragging a slider, in a dropdown,
            // viewing an expanded chart, or while a menu is open.
            if ((e.Key == System.Windows.Input.Key.Left || e.Key == System.Windows.Input.Key.Right)
                && _activeSection == ContentSection.Analysis
                && _analysisHistory.Count > 0
                && ImageViewerLayer.Visibility != Visibility.Visible
                && _activeMenuPage == MenuPage.None
                && MenuPanel.Visibility != Visibility.Visible
                && !IsAnyDropdownOpen()
                && !IsEditableTextInputFocused())
            {
                if (e.Key == System.Windows.Input.Key.Left)
                {
                    PreviousAnalysisButton_Click(this, new RoutedEventArgs());
                }
                else
                {
                    NextAnalysisButton_Click(this, new RoutedEventArgs());
                }
                e.Handled = true;
                return;
            }

            // Plain Tab / Shift+Tab cycle the content sections (Analysis -> Chart -> Newsfeed).
            // Skip with Ctrl/Alt/Win held, while typing or dragging a slider, in a dropdown,
            // viewing an expanded chart, or while a menu is open.
            if (e.Key == System.Windows.Input.Key.Tab
                && (System.Windows.Input.Keyboard.Modifiers
                    & (System.Windows.Input.ModifierKeys.Control
                        | System.Windows.Input.ModifierKeys.Alt
                        | System.Windows.Input.ModifierKeys.Windows)) == System.Windows.Input.ModifierKeys.None
                && ImageViewerLayer.Visibility != Visibility.Visible
                && _activeMenuPage == MenuPage.None
                && MenuPanel.Visibility != Visibility.Visible
                && !IsAnyDropdownOpen()
                && !IsEditableTextInputFocused())
            {
                var reverse = (System.Windows.Input.Keyboard.Modifiers
                    & System.Windows.Input.ModifierKeys.Shift) == System.Windows.Input.ModifierKeys.Shift;
                var nextSection = reverse
                    ? _activeSection switch
                    {
                        ContentSection.Analysis => ContentSection.Newsfeed,
                        ContentSection.Chart => ContentSection.Analysis,
                        _ => ContentSection.Chart,
                    }
                    : _activeSection switch
                    {
                        ContentSection.Analysis => ContentSection.Chart,
                        ContentSection.Chart => ContentSection.Newsfeed,
                        _ => ContentSection.Analysis,
                    };
                SetActiveSection(nextSection);
                e.Handled = true;
                return;
            }

            if (e.Key != System.Windows.Input.Key.Escape) return;

            // Esc closes the market index picker and returns focus to its heading.
            if (MarketIndexMenu.IsOpen)
            {
                MarketIndexMenu.IsOpen = false;
                MarketIndexPickerButton.Focus();
                e.Handled = true;
                return;
            }

            // An open dropdown consumes the first Esc to close itself before any page closes.
            if (IsAnyDropdownOpen()) return;

            if (ImageViewerLayer.Visibility == Visibility.Visible)
            {
                CloseImageViewer();
                e.Handled = true;
                return;
            }

            // Esc closes the open menu page (mirroring its header close button) before the menu.
            if (_activeMenuPage != MenuPage.None)
            {
                e.Handled = true;
                switch (_activeMenuPage)
                {
                    case MenuPage.Settings: CloseSettingsPanel_Click(this, e); break;
                    case MenuPage.About: CloseAboutPanel_Click(this, e); break;
                }
                return;
            }

            if (MenuPanel.Visibility == Visibility.Visible && !_menuClosing)
            {
                var hadPendingPage = _pendingMenuPage != MenuPage.None;
                if (hadPendingPage) CancelPendingPanelShow();
                if (_menuAnimating && _menuClosing)
                {
                    e.Handled = hadPendingPage;
                    return;
                }
                HideMenuPanel();
                e.Handled = true;
                return;
            }

            if (_newsfeedOpen)
            {
                SetActiveSection(ContentSection.Analysis);
                e.Handled = true;
            }
        }

        /// <summary>Drops a deferred tab show (superseded by a direct show, a tab close, or closing the menu).</summary>
        private void CancelPendingPanelShow()
        {
            _pendingMenuPage = MenuPage.None;
        }

        /// <summary>Expands the tab deferred by a tab switch, once the previous tab has fully contracted.</summary>
        private void ShowPendingPanel()
        {
            var page = _pendingMenuPage;
            CancelPendingPanelShow();
            if (page == MenuPage.None) return;
            OpenPanel(page);
        }

        private void ShowMenuPage(MenuPage page)
        {
            if (_activeMenuPage == page) return;

            // A panel is still sliding out: remember the latest selection and open it once done.
            if (_panelAnimating && _panelClosing)
            {
                _pendingMenuPage = page;
                return;
            }

            if (_activeMenuPage != MenuPage.None)
            {
                _pendingMenuPage = page;
                switch (_activeMenuPage)
                {
                    case MenuPage.Settings: HideSettingsPanel(animate: true, onHidden: ShowPendingPanel); break;
                    case MenuPage.About: HideAboutPanel(animate: true, onHidden: ShowPendingPanel); break;
                }
                return;
            }

            CancelPendingPanelShow();
            OpenPanel(page);
        }

        private void OpenPanel(MenuPage page)
        {
            CancelPendingPanelShow();

            HideSettingsPanel(animate: false);
            HideAboutPanel(animate: false);

            switch (page)
            {
                case MenuPage.Settings:
                    LoadSettingsIntoPanel();
                    LoadAiIntoPanel();
                    break;
            }

            _activeMenuPage = page;
            UpdatePanelWidths();

            // Opens anchored to the menu's left edge and expands leftwards.
            ShowMenuPanelIfHidden();
            var panel = PanelFor(page);
            if (panel is null) return;

            var version = ++_panelAnimationVersion;
            panel.Visibility = Visibility.Visible;
            _panelAnimating = true;
            _panelClosing = false;
            var showAnimation = new DoubleAnimation(0, _sidePanelWidth, TimeSpan.FromMilliseconds(180))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };
            showAnimation.Completed += (_, _) =>
            {
                if (version != _panelAnimationVersion) return;
                _panelAnimating = false;
                _panelClosing = false;
                panel.BeginAnimation(WidthProperty, null);
                panel.Width = _sidePanelWidth;
            };
            panel.BeginAnimation(WidthProperty, showAnimation);
            UpdateMenuButtonState();
            UpdateMenuTabStates();
        }

        private Border? PanelFor(MenuPage page) => page switch
        {
            MenuPage.Settings => SettingsPanel,
            MenuPage.About => AboutPanel,
            _ => null
        };

        private bool IsMenuPageOpen(MenuPage page) =>
            _activeMenuPage == page || PanelFor(page)?.Visibility == Visibility.Visible;

        private void HideSettingsPanel(bool animate = true, Action? onHidden = null) =>
            HidePanel(SettingsPanel, MenuPage.Settings, animate, onHidden);

        private void HideAboutPanel(bool animate = true, Action? onHidden = null) =>
            HidePanel(AboutPanel, MenuPage.About, animate, onHidden);

        private void HidePanel(Border panel, MenuPage page, bool animate, Action? onHidden)
        {
            if (_activeMenuPage == page)
            {
                _activeMenuPage = MenuPage.None;
                UpdateMenuTabStates();
            }

            if (panel.Visibility != Visibility.Visible)
            {
                onHidden?.Invoke();
                return;
            }

            if (!animate)
            {
                _panelAnimationVersion++;
                _panelAnimating = false;
                _panelClosing = false;
                panel.BeginAnimation(WidthProperty, null);
                panel.Width = _sidePanelWidth;
                panel.Visibility = Visibility.Collapsed;
                onHidden?.Invoke();
                return;
            }

            if (_panelAnimating && _panelClosing) return;

            var version = ++_panelAnimationVersion;
            _panelAnimating = true;
            _panelClosing = true;
            var animation = new DoubleAnimation(panel.ActualWidth, 0, TimeSpan.FromMilliseconds(150))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn }
            };
            animation.Completed += (_, _) =>
            {
                if (version != _panelAnimationVersion) return;
                panel.Visibility = Visibility.Collapsed;
                panel.BeginAnimation(WidthProperty, null);
                panel.Width = _sidePanelWidth;
                _panelAnimating = false;
                _panelClosing = false;
                onHidden?.Invoke();
            };
            panel.BeginAnimation(WidthProperty, animation);
        }


        // ===== Merged Newsfeed drawer (ported from the standalone Newsfeed app) =====

        private static readonly SolidColorBrush NewsfeedRedBrush = BrushFromHex("#FF5C5C");
        private static readonly SolidColorBrush NewsfeedAmberBrush = BrushFromHex("#F0A22E");
        private static readonly SolidColorBrush NewsfeedGrayBrush = BrushFromHex("#8E8E8E");

        private void InitializeNewsfeed()
        {
            _newsfeedSettings = NewsfeedSettingsService.Load();
            _newsfeedImportantOnly = _newsfeedSettings.ImportantOnly;
            SetToggleButtonPressed(NewsfeedImportantButton, pressed: _newsfeedImportantOnly);
            NewsfeedImportantButton.ToolTip = _newsfeedImportantOnly
                ? "Showing only important headlines - click again to show all"
                : "Show only important headlines";
            NewsList.ItemsSource = _news;
            CalendarList.ItemsSource = _calendar;
            ApplyNewsfeedImportantFilter();

            // ListViewItem marks MouseLeftButtonUp as handled (selection), so a
            // plain XAML handler on the ListView never sees clicks on items.
            NewsList.AddHandler(UIElement.MouseLeftButtonUpEvent,
                new System.Windows.Input.MouseButtonEventHandler(NewsList_MouseLeftButtonUp), handledEventsToo: true);
            CalendarList.AddHandler(UIElement.MouseLeftButtonUpEvent,
                new System.Windows.Input.MouseButtonEventHandler(CalendarList_MouseLeftButtonUp), handledEventsToo: true);

            // Left-button drag scrolling for all three newsfeed lists.
            AttachDragScroll(CalendarList);
            AttachDragScroll(NewsList);
            AttachDragScroll(IndexConstituentsList);
            IndexConstituentsList.SelectionChanged += IndexConstituentsList_SelectionChanged;

            _newsfeedRefreshTimer.Tick += async (_, _) => await RefreshNewsfeedAsync();
            _newsfeedCountdownTimer.Interval = TimeSpan.FromSeconds(1);
            _newsfeedCountdownTimer.Tick += NewsfeedCountdownTimer_Tick;
            _newsfeedCountdownTimer.Start();

            // Sync the Windows-startup entry with the saved setting (also refreshes
            // the registered exe path if the app was moved/rebuilt).
            StartupManager.Apply(_settings.RunAtStartup);
            ApplyCommonRefreshInterval();
            ApplyNewsfeedSettingsToUi();
            UpdateNewsfeedCounts();
            UpdateNewsfeedComingUp();
        }

        private bool _loadingThemeSelection;

        private void InitializeThemeSettings()
        {
            if (ThemeCombo.Items.Count == 0)
            {
                foreach (var themeName in ThemeCatalog.ThemeNames) ThemeCombo.Items.Add(themeName);
            }

            var currentTheme = ThemeCatalog.Normalize(_settings.Theme);
            _settings.Theme = currentTheme;
            ThemeManager.Apply(currentTheme);

            _loadingThemeSelection = true;
            try
            {
                ThemeCombo.SelectedItem = currentTheme;
                if (ThemeCombo.SelectedIndex < 0) ThemeCombo.SelectedIndex = 0;
            }
            finally
            {
                _loadingThemeSelection = false;
            }
        }

        private void ThemeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loadingThemeSelection || _loadingSettings) return;
            if (ThemeCombo.SelectedItem is not string selected) return;

            var themeName = ThemeCatalog.Normalize(selected);
            if (string.Equals(_settings.Theme, themeName, StringComparison.Ordinal)) return;
            _settings.Theme = themeName;
            try
            {
                _settingsService.Save();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                SetStatus($"Couldn't save theme: {ex.Message}");
            }

            ThemeManager.Apply(themeName);
        }

        /// <summary>Re-applies code-set theme colours after a theme switch.</summary>
        private void ThemeManager_ThemeChanged()
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(ThemeManager_ThemeChanged));
                return;
            }

            UpdateMenuButtonState();
            UpdateMenuTabStates();
        }

        private void SectionRadio_Checked(object sender, RoutedEventArgs e)
        {
            if (_syncingSectionRadios) return;
            // IsChecked="True" in XAML raises Checked while the remaining radios are not parsed yet.
            if (AnalysisSectionRadio is null || ChartSectionRadio is null || NewsfeedSectionRadio is null) return;
            if ((sender as FrameworkElement)?.Tag is not string tag) return;
            if (!Enum.TryParse<ContentSection>(tag, ignoreCase: false, out var section)) return;
            if (MenuPanel.Visibility == Visibility.Visible || _activeMenuPage != MenuPage.None)
            {
                CloseMenuAndSettings();
            }

            SetActiveSection(section);
        }

        private void SetActiveSection(ContentSection section)
        {
            if (section == _activeSection)
            {
                SyncSectionRadios(section);
                return;
            }

            var previous = _activeSection;
            _activeSection = section;
            _newsfeedOpen = section == ContentSection.Newsfeed;
            SyncSectionRadios(section);

            if (section == ContentSection.Newsfeed)
            {
                _newsfeedPrewarmed = true;
                // Opening the newsfeed closes the menu (the reverse is not
                // needed: the menu opens on top of the newsfeed view).
                CloseMenuAndSettings();
                // Jump the calendar to the current time (the next upcoming event).
                _ = Dispatcher.BeginInvoke(() => ScrollCalendarToCurrentTime(), DispatcherPriority.Loaded);
            }

            UpdateMainStatusBarVisibility();
            AnimateSectionChange(previous, section);

            // Shortest timeframe first: the 5min pane takes the scheduler's first slot.
            ChartViewFiveMin.SetActive(section == ContentSection.Chart);
            ChartViewHourly.SetActive(section == ContentSection.Chart);
            ChartView.SetActive(section == ContentSection.Chart);
            if (section == ContentSection.Chart) RefreshChartTabLiveData();
        }

        private void RefreshChartTabLiveData()
        {
            if (_closed) return;
            if (!_selectedIndex.HasQuoteData) return;
            if (!MarketTimeService.IsMarketOpen(_selectedIndex)) return;
            var interval = LiveRefreshInterval;
            if (_hasIndexQuotes && interval > TimeSpan.Zero && _lastQuotesUpdatedAt is { } at
                && DateTime.UtcNow - at < interval)
            {
                return;
            }

            _ = RefreshIndexQuotesAsync();
        }

        private FrameworkElement GetSectionLayer(ContentSection section) => section switch
        {
            ContentSection.Chart => ChartLayer,
            ContentSection.Newsfeed => NewsfeedLayer,
            _ => AnalysisLayer,
        };

        private TranslateTransform GetSectionTransform(ContentSection section) => section switch
        {
            ContentSection.Chart => ChartSlideTransform,
            ContentSection.Newsfeed => NewsfeedSlideTransform,
            _ => AnalysisSlideTransform,
        };

        /// <summary>
        /// Slides the old section out and the new one in, clipped by the results host.
        /// Moving to a section to the right in the switcher slides both leftwards (old
        /// exits left, new enters from the right); moving left reverses the direction.
        /// </summary>
        private void AnimateSectionChange(ContentSection previous, ContentSection section)
        {
            var version = ++_sectionTransitionVersion;

            var width = ResultsHostGrid.ActualWidth;
            if (width <= 0) width = Math.Max(ActualWidth - 32, 880);

            // +1 when moving to the right (Analysis -> Chart -> Newsfeed), -1 when moving left.
            var direction = (int)section > (int)previous ? 1 : -1;
            var duration = direction > 0 ? 280 : 240;
            var easeOut = new CubicEase { EasingMode = EasingMode.EaseOut };
            var easeIn = new CubicEase { EasingMode = EasingMode.EaseIn };

            // Cancel in-flight animations and snapshot where each layer currently sits.
            // Any third layer left over from an interrupted transition is hidden.
            foreach (var value in new[]
                     {
                         ContentSection.Analysis, ContentSection.Chart, ContentSection.Newsfeed,
                     })
            {
                var layer = GetSectionLayer(value);
                var transform = GetSectionTransform(value);
                var current = transform.X;
                transform.BeginAnimation(TranslateTransform.XProperty, null);
                transform.X = current;

                if (value != previous && value != section)
                {
                    layer.Visibility = Visibility.Collapsed;
                    layer.IsHitTestVisible = false;
                    transform.X = 0;
                }
            }

            var oldLayer = GetSectionLayer(previous);
            var oldTransform = GetSectionTransform(previous);
            var newLayer = GetSectionLayer(section);
            var newTransform = GetSectionTransform(section);

            var oldFrom = oldTransform.X;
            var oldTo = -direction * width;

            // A coalesced new layer that is already on screen continues from its
            // current offset; a collapsed one enters from offscreen on the far side.
            var newFrom = newLayer.Visibility == Visibility.Visible && Math.Abs(newTransform.X) > 0.5
                ? newTransform.X
                : direction * width;

            oldLayer.Visibility = Visibility.Visible;
            oldLayer.IsHitTestVisible = false;
            newLayer.Visibility = Visibility.Visible;
            newLayer.IsHitTestVisible = false;

            AnimateSlideX(oldTransform, oldFrom, oldTo, duration, easeIn, () =>
            {
                if (version != _sectionTransitionVersion) return;
                oldLayer.Visibility = Visibility.Collapsed;
                oldLayer.IsHitTestVisible = false;
                oldTransform.BeginAnimation(TranslateTransform.XProperty, null);
                oldTransform.X = 0;
            });
            AnimateSlideX(newTransform, newFrom, 0, duration, easeOut, () =>
            {
                if (version != _sectionTransitionVersion) return;
                if (_activeSection != section) return;
                newTransform.BeginAnimation(TranslateTransform.XProperty, null);
                newTransform.X = 0;
                newLayer.IsHitTestVisible = true;
            });
        }

        private void SyncSectionRadios(ContentSection section)
        {
            _syncingSectionRadios = true;
            try
            {
                AnalysisSectionRadio.IsChecked = section == ContentSection.Analysis;
                ChartSectionRadio.IsChecked = section == ContentSection.Chart;
                NewsfeedSectionRadio.IsChecked = section == ContentSection.Newsfeed;

                // Section-specific actions now live in the shared app header.
                AutoModeButton.Visibility = section == ContentSection.Analysis
                    ? Visibility.Visible : Visibility.Collapsed;
                NewsfeedImportantButton.Visibility = section == ContentSection.Newsfeed
                    ? Visibility.Visible : Visibility.Collapsed;
            }
            finally
            {
                _syncingSectionRadios = false;
            }
        }

        /// <summary>
        /// Scrolls the economic calendar so the item just before the current time
        /// (the most recent past event, with the next upcoming event right below it)
        /// is at the top. ScrollIntoView alone only scrolls minimally (the target
        /// can land at the bottom edge when coming from above), so explicitly align
        /// it to the top. Called when the newsfeed opens, on manual refresh, and
        /// whenever the next event's time passes while the view is open.
        /// </summary>
        private void ScrollCalendarToCurrentTime(bool ignoreOpenState = false)
        {
            if (!_newsfeedOpen && !ignoreOpenState) return;

            // Walk the live item collection instead of materializing a
            // Cast<...>().ToList() copy: this runs on every refresh and on every
            // expired countdown tick while the drawer is open.
            var items = CalendarList.Items;
            var now = DateTimeOffset.Now;

            CalendarItem? target = null;
            CalendarItem? firstUpcoming = null;
            CalendarItem? first = null;
            for (var i = 0; i < items.Count; i++)
            {
                if (items[i] is not CalendarItem item) continue;
                first ??= item;
                if (item.Scheduled <= now)
                {
                    // The most recent past event wins; keep replacing while
                    // the list is still in "past" territory.
                    target = item;
                }
                else
                {
                    firstUpcoming ??= item;
                }
            }

            target ??= firstUpcoming ?? first;
            if (target is null) return;

            CalendarList.ScrollIntoView(target);
            CalendarList.UpdateLayout();

            // One layout pass (above) so the target container exists for the alignment
            // below: ScrollIntoView alone only scrolls minimally, so explicitly align
            // it to the top.
            // The virtualizing panel scrolls in item units (extent = item count), so
            // the target's index is the offset that puts it at the viewport top.
            var index = items.IndexOf(target);
            if (index >= 0
                && CalendarList.ItemContainerGenerator.ContainerFromIndex(index) is System.Windows.Controls.ListViewItem container
                && GetListScrollViewer(CalendarList) is ScrollViewer scrollViewer)
            {
                // Item-unit scrolling: the extent height equals the item count.
                if (scrollViewer.ExtentHeight <= items.Count + 1)
                {
                    scrollViewer.ScrollToVerticalOffset(index);
                }
                else
                {
                    var offsetY = container.TransformToAncestor(scrollViewer)
                        .Transform(new System.Windows.Point(0, 0)).Y;
                    scrollViewer.ScrollToVerticalOffset(offsetY);
                }
            }
        }

        /// <summary>
        /// Realizes the hidden newsfeed panel's containers once, offscreen to the
        /// right (clipped by the results host) and collapsed again synchronously -
        /// before any frame is drawn - so the first time the newsfeed button is
        /// pressed there is no layout/virtualization hitch, and the calendar is
        /// already positioned at the current time. The forced layout pass runs at
        /// Background priority: doing it synchronously (from Loaded or the first
        /// refresh completing) stalled the first paint, because UpdateLayout on the
        /// freshly populated panel is real layout work.
        /// </summary>
        private void PrewarmNewsfeedPanel()
        {
            if (_newsfeedPrewarmed || _newsfeedOpen) return;
            if (_closed) return;
            if (_news.Count == 0 && _calendar.Count == 0) return;

            var width = ResultsHostGrid.ActualWidth;
            if (width <= 0) return;

            // Claim the prewarm now so a second refresh completing before the
            // deferred pass runs cannot schedule a duplicate.
            _newsfeedPrewarmed = true;

            _ = Dispatcher.BeginInvoke(() =>
            {
                // The window may really have exited before this deferred pass
                // ran, or the user may have opened the drawer (or toggled it
                // and be mid-slide): the close path owns the UI from here,
                // and the open path performs its own layout - touching the
                // transform during a slide would cancel the animation.
                // Nothing left to prewarm.
                if (_closed || _newsfeedOpen || NewsfeedLayer.Visibility == Visibility.Visible) return;

                var panelWidth = ResultsHostGrid.ActualWidth;
                if (panelWidth <= 0) return;

                var transform = NewsfeedSlideTransform;
                transform.BeginAnimation(TranslateTransform.XProperty, null);
                transform.X = panelWidth;

                NewsfeedLayer.Visibility = Visibility.Visible;
                NewsfeedLayer.IsHitTestVisible = false;
                NewsfeedLayer.UpdateLayout();

                ScrollCalendarToCurrentTime(ignoreOpenState: true);

                NewsfeedLayer.Visibility = Visibility.Collapsed;
                NewsfeedLayer.IsHitTestVisible = true;
                transform.X = 0;
            }, DispatcherPriority.Background);
        }

        private static void AnimateSlideX(
            TranslateTransform transform,
            double from,
            double to,
            int milliseconds,
            CubicEase ease,
            Action? completed)
        {
            transform.BeginAnimation(TranslateTransform.XProperty, null);
            transform.X = from;

            var animation = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(milliseconds))
            {
                EasingFunction = ease
            };
            if (completed is not null)
            {
                animation.Completed += (_, _) => completed();
            }

            transform.BeginAnimation(TranslateTransform.XProperty, animation);
        }

        /// <summary>
        /// While the newsfeed view is open, the main status bar (top) shows the newsfeed
        /// status (updated count, next calendar event, refresh interval) instead of the
        /// app status text; closing the view restores the app status.
        /// </summary>
        private void UpdateMainStatusBarVisibility()
        {
            var chartActive = _activeSection == ContentSection.Chart;
            var newsfeedActive = _activeSection == ContentSection.Newsfeed;
            AnalysisStatusPanel.Visibility = chartActive || newsfeedActive ? Visibility.Collapsed : Visibility.Visible;
            ChartStatusPanel.Visibility = chartActive ? Visibility.Visible : Visibility.Collapsed;
            NewsfeedStatusPanel.Visibility = newsfeedActive ? Visibility.Visible : Visibility.Collapsed;
            StatusDetailText.Visibility = newsfeedActive ? Visibility.Visible : Visibility.Collapsed;
            NewsfeedStatusInfoPanel.Visibility = newsfeedActive ? Visibility.Visible : Visibility.Collapsed;
            StatusText.Visibility = Visibility.Visible;
        }

        // ---- Newsfeed toolbar / settings ----

        /// <summary>
        /// The newsfeed header Important button toggles a filter over the headlines:
        /// while pressed, only important headlines (<see cref="NewsItem.IsImportant"/>)
        /// are shown. The economic calendar always shows only important G20-country
        /// events (<see cref="CalendarItem.IsImportantG20"/>), so the toggle does not
        /// affect it. Heavyweights are not filtered.
        /// </summary>
        private void NewsfeedImportantButton_Click(object sender, RoutedEventArgs e)
        {
            _newsfeedImportantOnly = !_newsfeedImportantOnly;
            SetToggleButtonPressed(NewsfeedImportantButton, pressed: _newsfeedImportantOnly);
            NewsfeedImportantButton.ToolTip = _newsfeedImportantOnly
                ? "Showing only important headlines - click again to show all"
                : "Show only important headlines";

            _newsfeedSettings.ImportantOnly = _newsfeedImportantOnly;
            try
            {
                NewsfeedSettingsService.Save(_newsfeedSettings);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                SetStatus($"Couldn't save newsfeed filter: {ex.Message}");
            }

            ApplyNewsfeedImportantFilter();

            if (_newsfeedOpen)
            {
                _ = Dispatcher.BeginInvoke(() =>
                {
                    GetListScrollViewer(NewsList)?.ScrollToTop();
                    ScrollCalendarToCurrentTime();
                }, DispatcherPriority.Loaded);
            }
        }

        /// <summary>
        /// Applies the Important toggle to the news collection view. The calendar view
        /// always filters to important G20-country events. The views filter the master
        /// <see cref="_news"/>/<see cref="_calendar"/> collections in place, so periodic
        /// refreshes keep respecting the filters; use the lists' live <c>Items</c>
        /// collections for anything that needs view indices (scrolling, first-visible row).
        /// </summary>
        private void ApplyNewsfeedImportantFilter()
        {
            var newsView = CollectionViewSource.GetDefaultView(_news);
            newsView.Filter = item => !_newsfeedImportantOnly
                || item is NewsItem newsItem && newsItem.IsImportant;
            newsView.Refresh();

            var calendarView = CollectionViewSource.GetDefaultView(_calendar);
            calendarView.Filter = item => item is CalendarItem calendarItem
                && calendarItem.IsImportantG20;
            calendarView.Refresh();

            UpdateNewsfeedCounts();
        }

        // The previous GetDisplayedNews()/GetDisplayedCalendar() helpers returned
        // Cast<...>().ToList() copies of the (already filtered) view items; the
        // scroll-restore paths now walk NewsList.Items/CalendarList.Items directly
        // (indexing or lazy Cast) so a refresh no longer allocates two full list
        // copies just to find an anchor row.

        // ---- Newsfeed settings (now in the main Settings menu; changes apply immediately) ----

        private void LoadSettingsIntoPanel()
        {
            _loadingSettings = true;
            try
            {
                var settings = _settings;
                AutoStartCheckBox.IsChecked = settings.RunAtStartup;
                StartMinimizedCheckBox.IsChecked = settings.StartMinimizedToTray;
                MinimizeToTrayCheckBox.IsChecked = settings.MinimizeToTrayOnMinimize;
                CloseToTrayCheckBox.IsChecked = settings.MinimizeToTrayOnClose;
                AlwaysOnTopCheck.IsChecked = settings.AlwaysOnTop;
                Topmost = settings.AlwaysOnTop;

                var normalized = ThemeCatalog.Normalize(settings.Theme);
                var index = 0;
                for (var i = 0; i < ThemeCatalog.ThemeNames.Count; i++)
                {
                    if (string.Equals(ThemeCatalog.ThemeNames[i], normalized, StringComparison.OrdinalIgnoreCase))
                    {
                        index = i;
                        break;
                    }
                }
                ThemeCombo.SelectedIndex = index;
            }
            finally
            {
                _loadingSettings = false;
            }
        }

        private void ApplyNewsfeedSettingsToUi()
        {
            _loadingSettings = true;
            try
            {
                AutoStartCheckBox.IsChecked = _settings.RunAtStartup;
                StartMinimizedCheckBox.IsChecked = _settings.StartMinimizedToTray;
                MinimizeToTrayCheckBox.IsChecked = _settings.MinimizeToTrayOnMinimize;
                CloseToTrayCheckBox.IsChecked = _settings.MinimizeToTrayOnClose;
                AlwaysOnTopCheck.IsChecked = _settings.AlwaysOnTop;
                RefreshIntervalTextBox.Text = _newsfeedSettings.RefreshIntervalSeconds.ToString();
            }
            finally
            {
                _loadingSettings = false;
            }
        }

        private void BehaviorCheck_Changed(object sender, RoutedEventArgs e)
        {
            if (_loadingSettings) return;

            _settings.RunAtStartup = AutoStartCheckBox.IsChecked == true;
            _settings.StartMinimizedToTray = StartMinimizedCheckBox.IsChecked == true;
            _settings.MinimizeToTrayOnMinimize = MinimizeToTrayCheckBox.IsChecked == true;
            _settings.MinimizeToTrayOnClose = CloseToTrayCheckBox.IsChecked == true;
            _settings.AlwaysOnTop = AlwaysOnTopCheck.IsChecked == true;
            Topmost = _settings.AlwaysOnTop;

            _newsfeedSettings.MinimizeToTray = _settings.MinimizeToTrayOnMinimize;
            _newsfeedSettings.CloseToTray = _settings.MinimizeToTrayOnClose;
            _newsfeedSettings.AutoStartOnWindowsStartup = _settings.RunAtStartup;

            try
            {
                _settingsService.Save();
            }
            catch (Exception ex)
            {
                SetStatus($"Couldn't save settings: {ex.Message}", true);
            }

            StartupManager.Apply(_settings.RunAtStartup);
        }

        private void RestoreSettingsDefaults_Click(object sender, RoutedEventArgs e)
        {
            if (!ConfirmDialog.Show(
                    this,
                    "Restore general defaults?",
                    "This will reset startup, tray, window and theme settings to their defaults."))
            {
                return;
            }

            _settings.RunAtStartup = false;
            _settings.StartMinimizedToTray = false;
            _settings.MinimizeToTrayOnMinimize = false;
            _settings.MinimizeToTrayOnClose = false;
            _settings.AlwaysOnTop = false;
            _settings.Theme = ThemeCatalog.DefaultName;
            Topmost = false;

            _newsfeedSettings.MinimizeToTray = false;
            _newsfeedSettings.CloseToTray = false;
            _newsfeedSettings.AutoStartOnWindowsStartup = false;

            try
            {
                _settingsService.Save();
            }
            catch (Exception ex)
            {
                SetStatus($"Couldn't save settings: {ex.Message}", true);
            }

            StartupManager.Apply(false);
            ThemeManager.Apply(ThemeCatalog.DefaultName);
            var options = new ChartRenderOptions(_settings.ChartShowMovingAverages, _settings.ChartShowRsi, _settings.ChartShowMacd);
            SetSharedChartOptions(options, persist: false);
            LoadSettingsIntoPanel();
            SetStatus("General settings restored to defaults.");
        }

        private bool _syncingChartOptions;
        private bool _syncingCommonPrice;

        private void InitializeChartPreferences()
        {
            // Wire the selected market before any chart view loads a symbol.
            ChartView.SetMarket(_selectedIndex);
            ChartViewHourly.SetMarket(_selectedIndex);
            ChartViewFiveMin.SetMarket(_selectedIndex);

            // The chart section always shows the same instrument in three fixed timeframes.
            ChartView.ConfigureFixedTimeframe(ChartTimeframe.ThreeMonths, "Daily");
            ChartViewHourly.ConfigureFixedTimeframe(ChartTimeframe.OneMonth, "Hourly");
            ChartViewFiveMin.ConfigureFixedTimeframe(ChartTimeframe.OneDay, "5min");
            ChartView.SetPaneMode("Daily");
            ChartViewHourly.SetPaneMode("Hourly");
            ChartViewFiveMin.SetPaneMode("5min");

            var options = new ChartRenderOptions(
                _settings.ChartShowMovingAverages,
                _settings.ChartShowRsi,
                _settings.ChartShowMacd);
            SetSharedChartOptions(options, persist: false);

            ChartView.HeaderChanged += (_, _) => UpdateCommonChartHeader();
            ChartViewHourly.HeaderChanged += (_, _) => UpdateCommonChartHeader();
            ChartViewFiveMin.HeaderChanged += (_, _) => UpdateCommonChartHeader();
            ChartView.StatusChanged += ChartView_StatusChanged;
            ChartViewHourly.StatusChanged += ChartView_StatusChanged;
            ChartViewFiveMin.StatusChanged += ChartView_StatusChanged;
            ChartView.ViewportChanged += (_, _) => UpdateResetViewState();
            ChartViewHourly.ViewportChanged += (_, _) => UpdateResetViewState();
            ChartViewFiveMin.ViewportChanged += (_, _) => UpdateResetViewState();
            UpdateCommonChartHeader();
            UpdateResetViewState();
        }

        private void UpdateResetViewState()
        {
            ChartResetViewButton.IsEnabled = ChartView.IsViewModified || ChartViewHourly.IsViewModified || ChartViewFiveMin.IsViewModified;
        }

        private void ChartResetViewButton_Click(object sender, RoutedEventArgs e)
        {
            ChartView.ResetChartView();
            ChartViewHourly.ResetChartView();
            ChartViewFiveMin.ResetChartView();
            UpdateResetViewState();
        }

        internal static string MarketStatusLabel(bool marketOpen) => marketOpen ? "OPEN" : "CLOSED";

        private void UpdateCommonChartHeader()
        {
            if (ChartSymbolTitleText is null) return;
            ChartSymbolTitleText.Text = ChartView.DisplayName;
            ChartLiveBadge.Visibility = ChartView.IsLive ? Visibility.Visible : Visibility.Collapsed;
            var marketOpen = MarketTimeService.IsRealtimeWindow(_selectedIndex, DateTime.UtcNow);
            MarketStatusText.Text = MarketStatusLabel(marketOpen);
            MarketStatusBadge.Visibility = Visibility.Visible;
            MarketStatusBadge.SetResourceReference(Border.BackgroundProperty, marketOpen ? "SuccessPillBrush" : "WarningPillBrush");
            MarketStatusText.SetResourceReference(TextBlock.ForegroundProperty, marketOpen ? "SuccessBrush" : "WarningBrush");

            if (_syncingCommonPrice) return;
            _syncingCommonPrice = true;
            try
            {
                var shared = ChartSharedPriceResolver.Resolve(
                    new ChartPricePoint?[] { ChartView.PricePoint, ChartViewHourly.PricePoint, ChartViewFiveMin.PricePoint },
                    ChartView.CurrentSymbol.Key);
                var references = new List<ChartReferenceSeries>();
                if (ChartViewFiveMin.ReferenceSeries is { } fiveMinSeries) references.Add(fiveMinSeries);
                if (ChartViewHourly.ReferenceSeries is { } hourlySeries) references.Add(hourlySeries);
                if (ChartView.ReferenceSeries is { } dailySeries) references.Add(dailySeries);
                ChartView.ApplySharedPrice(shared, references);
                ChartViewHourly.ApplySharedPrice(shared, references);
                ChartViewFiveMin.ApplySharedPrice(shared, references);
                ChartPriceText.Text = ChartView.LastPriceDisplay;
                ChartPriceChangeText.Text = ChartView.ChangeDisplay;
                ChartPriceChangeText.Foreground = ChartView.ChangeBrush;

                // The header's own change is "-" whenever the loaded series has no
                // usable previous close (for example a closed-market/cached series),
                // even though the heavyweight list already shows this symbol's Day
                // %. Reflect the list value for the displayed symbol so the header
                // and the list always agree.
                if (FindHeavyweightRow(_heavyweightItems, ChartView.CurrentSymbol.Key) is { } row
                    && row.ChangePercent is { } change
                    && double.IsFinite(change))
                {
                    ChartPriceChangeText.Text = row.ChangeText;
                    ChartPriceChangeText.SetResourceReference(
                        TextBlock.ForegroundProperty,
                        change >= 0 ? "SuccessBrush" : "DangerBrush");
                }
            }
            finally
            {
                _syncingCommonPrice = false;
            }
        }

        /// <summary>
        /// Finds the bound heavyweight row (including the ★ index row) for a
        /// chart-symbol key, matched against the row's quote-feed symbol
        /// case-insensitively. Returns null for a blank key or no matching row.
        /// </summary>
        internal static IndexConstituent? FindHeavyweightRow(
            IReadOnlyList<IndexConstituent> rows,
            string? quoteSymbol)
        {
            var key = (quoteSymbol ?? string.Empty).Trim();
            if (key.Length == 0 || rows is null) return null;

            foreach (var row in rows)
            {
                if (row is not null
                    && string.Equals(
                        (row.QuoteSymbol ?? string.Empty).Trim(),
                        key,
                        StringComparison.OrdinalIgnoreCase))
                {
                    return row;
                }
            }

            return null;
        }

        private void MarkChartUpdated()
        {
            if (ChartUpdatedStatusText is not null)
            {
                ChartUpdatedStatusText.Text = $"Updated {DateTime.Now:HH:mm:ss} local";
            }
        }

        private void MarkChartUpdating()
        {
            if (ChartUpdatedStatusText is not null)
            {
                ChartUpdatedStatusText.Text = "Updating…";
            }
        }

        private void SetSharedChartOptions(ChartRenderOptions options, bool persist)
        {
            if (persist)
            {
                _settings.ChartShowMovingAverages = options.ShowMovingAverages;
                _settings.ChartShowRsi = options.ShowRsi;
                _settings.ChartShowMacd = options.ShowMacd;
                PersistChartPreferences();
            }

            _syncingChartOptions = true;
            try
            {
                GlobalMaToggle.IsChecked = options.ShowMovingAverages;
                GlobalRsiToggle.IsChecked = options.ShowRsi;
                GlobalMacdToggle.IsChecked = options.ShowMacd;
            }
            finally
            {
                _syncingChartOptions = false;
            }

            ChartView.SetOptions(options);
            ChartViewHourly.SetOptions(options);
            ChartViewFiveMin.SetOptions(options);
        }

        private void SharedIndicatorToggle_Changed(object sender, RoutedEventArgs e)
        {
            if (_syncingChartOptions) return;
            if (GlobalMaToggle is null || GlobalRsiToggle is null || GlobalMacdToggle is null) return;

            var options = new ChartRenderOptions(
                GlobalMaToggle.IsChecked == true,
                GlobalRsiToggle.IsChecked == true,
                GlobalMacdToggle.IsChecked == true);
            SetSharedChartOptions(options, persist: true);
        }

        private void ChartView_StatusChanged(object? sender, string text)
        {
            if (text.StartsWith("Updating", StringComparison.Ordinal))
            {
                MarkChartUpdating();
            }
            else if (text.StartsWith("Updated", StringComparison.Ordinal)
                || text.StartsWith("Live", StringComparison.Ordinal)
                || text.StartsWith("Cached", StringComparison.Ordinal))
            {
                MarkChartUpdated();
            }
        }

        private void PersistChartPreferences()
        {
            _settingsService.Settings = _settings;
            try
            {
                _settingsService.Save();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                SetStatus("Couldn't save chart settings: " + ex.Message, true);
            }
        }

        private void RefreshIntervalTextBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key != System.Windows.Input.Key.Enter) return;
            e.Handled = true;
            TryApplyNewsfeedRefreshInterval(focusOnError: true);
        }

        private void RefreshIntervalTextBox_LostFocus(object sender, RoutedEventArgs e)
        {
            TryApplyNewsfeedRefreshInterval(focusOnError: false);
        }

        private bool TryApplyNewsfeedRefreshInterval(bool focusOnError)
        {
            if (int.TryParse(RefreshIntervalTextBox.Text?.Trim(), out var interval) &&
                NewsfeedSettings.IsValidRefreshInterval(interval))
            {
                _newsfeedSettings.RefreshIntervalSeconds = interval;
                NewsfeedSettingsErrorText.Visibility = Visibility.Collapsed;
                PersistNewsfeedSettingsFromUi();
                return true;
            }

            NewsfeedSettingsErrorText.Text =
                "Enter a refresh interval of 0 (no automatic updates) or between " +
                $"{NewsfeedSettings.MinRefreshIntervalSeconds} and {NewsfeedSettings.MaxRefreshIntervalSeconds} seconds.";
            NewsfeedSettingsErrorText.Visibility = Visibility.Visible;

            if (focusOnError)
            {
                RefreshIntervalTextBox.Focus();
                RefreshIntervalTextBox.SelectAll();
            }
            else
            {
                // Leaving the field with an invalid value reverts to the saved interval.
                RefreshIntervalTextBox.Text = _newsfeedSettings.RefreshIntervalSeconds.ToString();
            }
            return false;
        }

        private void PersistNewsfeedSettingsFromUi()
        {
            _newsfeedSettings.MinimizeToTray = _settings.MinimizeToTrayOnMinimize;
            _newsfeedSettings.CloseToTray = _settings.MinimizeToTrayOnClose;
            _newsfeedSettings.AutoStartOnWindowsStartup = _settings.RunAtStartup;

            var status = "Settings saved.";
            try
            {
                NewsfeedSettingsService.Save(_newsfeedSettings);
            }
            catch (Exception ex)
            {
                status = $"Couldn't save settings: {ex.Message}";
            }

            ApplyCommonRefreshInterval();
            StatusDetailText.Text = status;
            if (!_newsfeedOpen) SetStatus(status);
        }

        // ---- Tray / window behaviour (AppTemplate shell) ----

        private void MainWindow_StateChanged(object? sender, EventArgs e)
        {
            if (WindowState == WindowState.Minimized
                && !_forceClose
                && _settings.MinimizeToTrayOnMinimize)
            {
                HideToTray();
                ShowTrayHintOnce();
            }
        }

        private void ShowTrayHintOnce()
        {
            if (_trayHintShown) return;
            _trayHintShown = true;
            CurrentTray?.ShowBalloon(AppInfo.AppName, "Still running in the tray. Right-click the icon to exit.");
        }

        /// <summary>Restores the window from the tray and brings it to the front.</summary>
        public void ShowFromTrayOrActivate()
        {
            if (_closed) return;
            if (!IsVisible) Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;

            if (_promptViewerWasVisible)
            {
                _promptViewerWasVisible = false;
                if (_promptViewerWindow is { IsLoaded: true } viewer)
                {
                    viewer.Show();
                }
            }

            Activate();
            // Briefly force the window forward, then keep the user's Always on top preference.
            Topmost = true;
            Topmost = _settings.AlwaysOnTop;
            Focus();
        }

        /// <summary>Closes the window without the minimize-to-tray behaviour (used by tray Exit).</summary>
        public void ForceClose()
        {
            _forceClose = true;
            Close();
        }

        /// <summary>Runs the analysis path (the window is restored first).</summary>
        public void RequestAnalyzeFromTray()
        {
            if (_closed) return;
            if (!_autoTimer.IsEnabled)
            {
                AutoModeButton_Click(this, new RoutedEventArgs());
                return;
            }

            RequestAutoCaptureNow();
        }

        /// <summary>
        /// Runs on every Hide()/Show() (tray round-trips). The 1 Hz coming-up
        /// countdown only drives on-screen labels, so the timer is parked while
        /// the window is hidden and resumes when it becomes visible again; the
        /// labels are also refreshed once immediately so a long stay in the
        /// tray does not leave a stale countdown on screen for a second.
        /// </summary>
        private void MainWindow_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (IsVisible)
            {
                _newsfeedCountdownTimer.Start();
                UpdateNewsfeedComingUp();
            }
            else
            {
                _newsfeedCountdownTimer.Stop();
            }
        }

        private void HideToTray()
        {
            if (!IsVisible) return;


            // The non-modal request/response viewer belongs to this window's
            // session: hide it with the main window instead of leaving it
            // floating over the desktop while the app sits in the tray, and
            // remember whether it was showing so the restore path can bring
            // exactly that state back.
            if (_promptViewerWindow is { IsLoaded: true, IsVisible: true } viewer)
            {
                _promptViewerWasVisible = true;
                viewer.Hide();
            }
            else
            {
                _promptViewerWasVisible = false;
            }

            Hide();
            CurrentTray?.SetToolTip(
                $"{AppInfo.AppName} - {_news.Count} headlines · {_calendar.Count} events (double-click to open)");
        }

        /// <summary>
        /// A second launch asks the already-running instance to come forward: restore the
        /// window (from the tray or minimized) and put it in the foreground.
        /// </summary>
        internal void BringToFrontFromSecondLaunch()
        {
            ShowFromTrayOrActivate();

            var handle = new WindowInteropHelper(this).Handle;
            if (handle == IntPtr.Zero || NativeMethods.GetForegroundWindow() == handle) return;

            try
            {
                NativeMethods.SetForegroundWindow(handle);
            }
            catch
            {
                // Focusing must never take down the running instance.
            }

            if (NativeMethods.GetForegroundWindow() != handle)
            {
                AlertAppWindow();
            }
        }

        // ---- Mailbox-style expand/collapse (news + calendar rows) ----

        private void NewsList_MouseLeftButtonUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (sender is not System.Windows.Controls.ListView) return;
            // Finishing a drag-selection inside a headline must not open its article.
            if (FindTextBoxBase(e.OriginalSource) is TextBox { SelectionLength: > 0 }) return;
            if (FindListViewItem(e.OriginalSource) is { } container &&
                container.Content is NewsItem item &&
                !ClickedOnButton(e.OriginalSource) &&
                !IsInsideScrollBar(e.OriginalSource))
            {
                OpenNewsArticle(item);
            }
        }

        private void CalendarList_MouseLeftButtonUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (sender is not System.Windows.Controls.ListView) return;
            // Finishing a drag-selection inside a row value must not toggle its details.
            if (FindTextBoxBase(e.OriginalSource) is TextBox { SelectionLength: > 0 }) return;
            if (FindListViewItem(e.OriginalSource) is { } container &&
                container.Content is CalendarItem item)
            {
                ToggleCalendarExpanded(item);
            }
        }

        private void NewsList_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Enter && NewsList.SelectedItem is NewsItem item)
            {
                OpenNewsArticle(item);
            }
        }

        private void CalendarList_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Enter && CalendarList.SelectedItem is CalendarItem item)
            {
                ToggleCalendarExpanded(item);
            }
        }

        /// <summary>
        /// Opens <paramref name="item"/> in the article summary card: validates the link,
        /// shows a loading state and swaps in the summary/article/RSS-fallback result.
        /// A newer selection cancels and supersedes any in-flight read.
        /// </summary>
        private async void OpenNewsArticle(NewsItem item)
        {
            _articleReadCts?.Cancel();
            _articleReadCts?.Dispose();
            _articleReadCts = null;
            ShowArticleSummaryView();

            var version = ++_articleReadVersion;
            var cts = new CancellationTokenSource();
            _articleReadCts = cts;

            NewsList.SelectedItem = item;
            foreach (var other in _news)
            {
                other.IsExpanded = false;
            }

            ArticleReaderTitleText.Visibility = Visibility.Visible;
            ArticleReaderMetaText.Visibility = Visibility.Visible;
            ArticleReaderModeBadge.Visibility = Visibility.Visible;
            ArticleReaderStatusText.Visibility = Visibility.Visible;
            ArticleReaderBodyText.Visibility = Visibility.Visible;
            ArticleReaderTitleText.Text = item.Title;
            ArticleReaderTitleText.ToolTip = item.Title;
            var meta = string.IsNullOrWhiteSpace(item.Source)
                ? item.FullTimeText
                : $"{item.Source} · {item.FullTimeText}";
            ArticleReaderMetaText.Text = meta;
            ArticleReaderMetaText.ToolTip = meta;

            OpenArticleExternallyButton.Visibility = Visibility.Visible;

            if (!ArticleLinkPolicy.TryNormalize(item.Link, out var uri, out var error))
            {
                OpenArticleExternallyButton.IsEnabled = false;
                OpenArticleExternallyButton.Tag = null;
                ArticleBrowserButton.Visibility = Visibility.Collapsed;
                ArticleBrowserButton.Tag = null;
                ArticleReaderModeText.Text = "UNAVAILABLE";
                ArticleReaderStatusText.Text = error;
                ArticleReaderBodyText.Text = string.Empty;
                return;
            }

            OpenArticleExternallyButton.IsEnabled = true;
            OpenArticleExternallyButton.Tag = uri!.AbsoluteUri;
            ArticleBrowserButton.Tag = uri.AbsoluteUri;
            ArticleBrowserButton.Visibility = Visibility.Visible;
            ArticleReaderModeText.Text = "LOADING";
            ArticleReaderStatusText.Text = "Loading article…";
            ArticleReaderBodyText.Text = "Fetching the article content…";

            try
            {
                var result = await _articleSummaryService.ReadAsync(item, cts.Token);
                if (cts.IsCancellationRequested || version != _articleReadVersion) return;

                ArticleReaderModeText.Text = result.Mode == ArticleReadMode.Article ? "ARTICLE" : "UNAVAILABLE";
                ArticleReaderStatusText.Text = result.Status;
                ArticleReaderBodyText.Text = result.Body;
            }
            catch (OperationCanceledException)
            {
                // Superseded by a newer selection or the window closing: stay silent.
            }
            catch (Exception ex)
            {
                if (version != _articleReadVersion) return;
                ArticleReaderModeText.Text = "UNAVAILABLE";
                ArticleReaderStatusText.Text = $"Couldn't load this article: {ex.Message}";
                ArticleReaderBodyText.Text = string.Empty;
            }
        }

        private void ToggleCalendarExpanded(CalendarItem item)
        {
            var expand = !item.IsExpanded;
            foreach (var other in _calendar)
            {
                other.IsExpanded = false;
            }
            item.IsExpanded = expand;
            if (expand)
            {
                CalendarList.UpdateLayout();
                CalendarList.ScrollIntoView(item);
            }
        }

        private static System.Windows.Controls.ListViewItem? FindListViewItem(object? source)
        {
            var dependency = source as DependencyObject;
            while (dependency is not null)
            {
                if (dependency is System.Windows.Controls.ListViewItem item) return item;
                dependency = VisualTreeHelper.GetParent(dependency);
            }
            return null;
        }

        /// <summary>First ScrollViewer in the visual subtree (a ListView's inner scroller).</summary>
        private static ScrollViewer? FindDescendantScrollViewer(DependencyObject root)
        {
            var queue = new Queue<DependencyObject>();
            queue.Enqueue(root);
            while (queue.Count > 0)
            {
                var node = queue.Dequeue();
                var count = VisualTreeHelper.GetChildrenCount(node);
                for (var i = 0; i < count; i++)
                {
                    var child = VisualTreeHelper.GetChild(node, i);
                    if (child is ScrollViewer scrollViewer) return scrollViewer;
                    queue.Enqueue(child);
                }
            }
            return null;
        }

        /// <summary>
        /// Cached <see cref="FindDescendantScrollViewer"/> for the app's lists: the
        /// walk runs on every refresh and every expired countdown tick, so the found
        /// scroller is kept per list. A re-applied template builds a new ScrollViewer
        /// instance, and Loaded refires when the visual tree is rebuilt, so the
        /// entry is dropped there - never hand out a scroller from a dead tree.
        /// </summary>
        private ScrollViewer? GetListScrollViewer(ItemsControl list)
        {
            if (_listScrollViewerCache.TryGetValue(list, out var cached)) return cached;

            var found = FindDescendantScrollViewer(list);
            if (found is null) return null;

            list.Loaded += (_, _) => _listScrollViewerCache.Remove(list);
            _listScrollViewerCache[list] = found;
            return found;
        }

        /// <summary>Nearest selectable text box on the visual path from a click.</summary>
        private static System.Windows.Controls.Primitives.TextBoxBase? FindTextBoxBase(object? source)
        {
            var dependency = source as DependencyObject;
            while (dependency is not null)
            {
                if (dependency is System.Windows.Controls.Primitives.TextBoxBase textBox) return textBox;
                dependency = VisualTreeHelper.GetParent(dependency);
            }
            return null;
        }

        /// <summary>
        /// A recycled row reuses its text boxes for another item: drop any selection
        /// left on the old text so it cannot appear on (or stay attached to) the new row.
        /// </summary>
        private void SelectableText_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (sender is TextBox textBox
                && !textBox.IsKeyboardFocusWithin
                && textBox.SelectionLength > 0)
            {
                textBox.Select(0, 0);
            }
        }

        private static bool ClickedOnButton(object? source)
        {
            var dependency = source as DependencyObject;
            while (dependency is not null)
            {
                if (dependency is Button) return true;
                dependency = VisualTreeHelper.GetParent(dependency);
            }
            return false;
        }

        private static bool IsInsideScrollBar(object? source)
        {
            var dependency = source as DependencyObject;
            while (dependency is not null)
            {
                if (dependency is System.Windows.Controls.Primitives.ScrollBar) return true;
                dependency = VisualTreeHelper.GetParent(dependency);
            }
            return false;
        }

        // Drag-scroll state shared by the three newsfeed lists (one drag at a time).
        private const double DragScrollThreshold = 5;
        private bool _dragScrollCandidate;
        private bool _dragScrolling;
        private Point _dragScrollStartPoint;
        private double _dragScrollStartOffset;
        private ScrollViewer? _dragScrollViewer;
        private UIElement? _dragScrollOwner;

        /// <summary>
        /// Lets a left-button press-and-drag anywhere in a list scroll it vertically
        /// (mouse capture is taken only once the pointer moves past a small threshold,
        /// so ordinary clicks, item expansion and buttons keep working).
        /// </summary>
        private void AttachDragScroll(UIElement list)
        {
            list.PreviewMouseLeftButtonDown += List_PreviewMouseLeftButtonDown;
            list.PreviewMouseMove += List_PreviewMouseMove;
            list.PreviewMouseLeftButtonUp += List_PreviewMouseLeftButtonUp;
            list.LostMouseCapture += List_LostMouseCapture;
        }

        private void List_PreviewMouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            _dragScrollCandidate = false;
            _dragScrolling = false;
            _dragScrollOwner = null;
            _dragScrollViewer = null;

            if (sender is not UIElement list) return;
            // Presses inside selectable text drag out a text selection, not a list scroll.
            if (FindTextBoxBase(e.OriginalSource) is not null) return;
            if (ClickedOnButton(e.OriginalSource) || IsInsideScrollBar(e.OriginalSource)) return;
            if (list is not ItemsControl itemsControl) return;

            var viewer = GetListScrollViewer(itemsControl);
            if (viewer is null || viewer.ScrollableHeight <= 0) return;

            _dragScrollCandidate = true;
            _dragScrollOwner = list;
            _dragScrollViewer = viewer;
            _dragScrollStartPoint = e.GetPosition(list);
            _dragScrollStartOffset = viewer.VerticalOffset;
        }

        private void List_PreviewMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
        {
            if (!_dragScrollCandidate && !_dragScrolling) return;
            if (sender is not UIElement list || !ReferenceEquals(list, _dragScrollOwner)) return;
            if (e.LeftButton != System.Windows.Input.MouseButtonState.Pressed)
            {
                EndDragScroll();
                return;
            }

            var current = e.GetPosition(list);
            var deltaY = current.Y - _dragScrollStartPoint.Y;

            if (!_dragScrolling)
            {
                if (Math.Abs(deltaY) < DragScrollThreshold) return;
                _dragScrolling = true;
                _dragScrollCandidate = false;
                list.CaptureMouse();
            }

            var viewer = _dragScrollViewer;
            if (viewer is null || viewer.ScrollableHeight <= 0) return;

            // Virtualized lists scroll in item units (CanContentScroll=True), so scale
            // the pixel delta by the ratio of scrollable units to the viewport's pixels.
            var unitsPerPixel = viewer.ScrollableHeight / Math.Max(1, viewer.ActualHeight);
            viewer.ScrollToVerticalOffset(_dragScrollStartOffset - deltaY * unitsPerPixel);
            e.Handled = true;
        }

        private void List_PreviewMouseLeftButtonUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (!_dragScrolling) return;
            EndDragScroll();
            e.Handled = true;
        }

        private void List_LostMouseCapture(object sender, System.Windows.Input.MouseEventArgs e)
        {
            if (_dragScrolling) EndDragScroll();
        }

        private void EndDragScroll()
        {
            var owner = _dragScrollOwner;
            _dragScrollCandidate = false;
            _dragScrolling = false;
            _dragScrollViewer = null;
            _dragScrollOwner = null;
            if (owner is not null && owner.IsMouseCaptured)
            {
                owner.ReleaseMouseCapture();
            }
        }

        private void OpenArticleButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button button) return;

            // The article-card fallback button: only validated http(s) links reach the browser.
            if (!ArticleLinkPolicy.TryNormalize(button.Tag as string, out var uri, out var error))
            {
                ArticleReaderModeBadge.Visibility = Visibility.Visible;
                ArticleReaderStatusText.Visibility = Visibility.Visible;
                ArticleReaderModeText.Text = "UNAVAILABLE";
                ArticleReaderStatusText.Text = error;
                ArticleReaderBodyText.Text = string.Empty;
                return;
            }

            try
            {
                Process.Start(new ProcessStartInfo(uri!.AbsoluteUri) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                StatusDetailText.Text = $"Couldn't open article: {ex.Message}";
            }
        }

        // ---- Common refresh interval (General settings): one value drives every
        // ---- periodic refresh in the app (newsfeed, heavyweight quotes, auto mode) ----

        /// <summary>The single refresh interval from General settings; zero means no automatic refresh.</summary>
        private TimeSpan CommonRefreshInterval => _newsfeedSettings.RefreshIntervalSeconds > 0
            ? TimeSpan.FromSeconds(_newsfeedSettings.RefreshIntervalSeconds)
            : TimeSpan.Zero;

        private string AutoRefreshStatusText() =>
            _newsfeedSettings.RefreshIntervalSeconds == 0
                ? "Automatic updates are off."
                : $"Updates automatically every {LiveMarketRefreshInterval.TotalSeconds:0}s while the selected market is open.";

        /// <summary>
        /// Cadence for live market data: every 10 seconds while automatic refresh is on
        /// (and zero when it is off). Always checked against market hours by the timers.
        /// </summary>
        private TimeSpan LiveRefreshInterval =>
            CommonRefreshInterval > TimeSpan.Zero ? LiveMarketRefreshInterval : TimeSpan.Zero;

        /// <summary>
        /// Interval used to (re)arm the auto-mode timer itself. With automatic refresh
        /// off there is no repeat interval, so fall back to one minute as a scheduling
        /// poll; <see cref="ScheduleNextAutoRun"/> still stops repeats in that case.
        /// </summary>
        private TimeSpan GetAutoRepeatInterval() =>
            CommonRefreshInterval == TimeSpan.Zero ? TimeSpan.FromMinutes(1) : CommonRefreshInterval;

        private void ApplyCommonRefreshInterval()
        {
            var common = CommonRefreshInterval;

            // News feed + economic calendar.
            _newsfeedRefreshTimer.Stop();
            if (common > TimeSpan.Zero)
            {
                _newsfeedRefreshTimer.Interval = common;
                _newsfeedRefreshTimer.Start();
            }
            var intervalText = common > TimeSpan.Zero
                ? $"Refresh every {_newsfeedSettings.RefreshIntervalDisplay}"
                : "Refresh off";
            NewsfeedIntervalText.Text = intervalText;

            // The interval line lives in the newsfeed status cluster, which is
            // only visible while the newsfeed view is open; mirror it in the
            // main status bar when the drawer is closed so the change is
            // acknowledged wherever the user can actually read it.
            if (!_newsfeedOpen) SetStatus(intervalText);

            // Heavyweight quote changes (the tick itself still checks market hours).
            var live = LiveRefreshInterval;
            _quoteTimer.Stop();
            if (live > TimeSpan.Zero)
            {
                _quoteTimer.Interval = live;
                _quoteTimer.Start();
            }

            // Auto mode reads CommonRefreshInterval/GetAutoRepeatInterval when it
            // (re)schedules; re-arm it now so a changed interval takes effect at once.
            if (_autoTimer.IsEnabled)
            {
                if (ScheduleNextAutoRun())
                {
                    if (!_autoTimer.IsEnabled) _autoTimer.Start();
                    if (!_countdownTimer.IsEnabled) _countdownTimer.Start();
                }
                else
                {
                    SetBusy(_isBusy);
                    UpdateAutoModeButton();
                }
                UpdateScheduleUi();
            }

            // Chart auto-update (live quotes + periodic series refresh) runs at the
            // 10-second live cadence while the market is open.
            // Shortest timeframe first: the 5min pane takes the scheduler's first slot.
            ChartViewFiveMin.SetRefreshInterval(live);
            ChartViewHourly.SetRefreshInterval(live);
            ChartView.SetRefreshInterval(live);

            if (IndexDrawerQuoteStatusText is not null
                && (IndexDrawerQuoteStatusText.Text.StartsWith("Updates automatically", StringComparison.Ordinal)
                    || IndexDrawerQuoteStatusText.Text.StartsWith("Automatic updates", StringComparison.Ordinal)))
            {
                IndexDrawerQuoteStatusText.Text = AutoRefreshStatusText();
            }
        }

        private async Task RefreshNewsfeedAsync(bool resetScroll = false)
        {
            // No new fetches once the window has really exited; a periodic tick
            // can still fire this during the close sequence.
            if (_closed || _newsfeedRefreshing) return;
            _newsfeedRefreshing = true;
            StatusDetailText.Text = "Updating headlines and calendar...";

            try
            {
                var newsTask = NewsService.FetchAsync(_news.ToArray());
                var calendarTask = CalendarService.FetchAsync(_calendar.ToArray());
                await Task.WhenAll(newsTask, calendarTask).ConfigureAwait(true);
                var newsResult = await newsTask;
                var calendarResult = await calendarTask;

                // Real exit while the feeds loaded: leave the collections (and
                // every dependent label) exactly as the closing path left them.
                if (_closed) return;

                // Capture scroll anchors before the collections change.
                var newsAnchorKey = resetScroll ? null : FirstVisibleNewsKey();
                var calendarAnchor = resetScroll ? null : FirstVisibleCalendarKey();

                // Incremental merge: rows that still exist keep their instance (and
                // expansion state) with values updated in place; only new, removed
                // or reordered rows change the collections. The previous
                // clear-and-rebuild regenerated every ListView container on each
                // periodic refresh, losing scroll/selection/focus along the way.
                NewsfeedMerge.MergeNews(_news, newsResult.Items);
                NewsfeedMerge.MergeCalendar(_calendar, calendarResult.Items);

                // The next-event banner/status follow the displayed (important G20)
                // list, so they never name an event the calendar does not show.
                _nextCalendarEvent = CalendarList.Items.Cast<CalendarItem>().FirstOrDefault(item => item.IsNext)
                                     ?? CalendarList.Items.Cast<CalendarItem>().FirstOrDefault(item => item.Scheduled > DateTimeOffset.Now);

                UpdateNewsfeedCounts();
                UpdateNewsfeedComingUp();

                // Manual refresh (button/tray/startup) resets both lists to the
                // current position: news to the very top, calendar to the next
                // upcoming event (or the most recent past one when nothing is left
                // today). Periodic refreshes instead restore the previously
                // first-visible row so the reading position is not lost.
                // Scrolling only makes sense while the newsfeed view is open.
                // The Cast enumerables are lazy - no list copies here either.
                object? newsScrollTarget = !_newsfeedOpen ? null : resetScroll
                    ? NewsList.Items.Cast<NewsItem>().FirstOrDefault()
                    : newsAnchorKey is null ? null : _news.FirstOrDefault(item => NewsKey(item) == newsAnchorKey);
                object? calendarScrollTarget = !_newsfeedOpen ? null : resetScroll
                    ? (CalendarList.Items.Cast<CalendarItem>().LastOrDefault(item => item.Scheduled <= DateTimeOffset.Now)
                       ?? CalendarList.Items.Cast<CalendarItem>().FirstOrDefault())
                    : calendarAnchor is { } anchor
                      ? _calendar.FirstOrDefault(item => item.Scheduled == anchor.Scheduled && item.Title == anchor.Title)
                      : null;
                if (newsScrollTarget is not null || calendarScrollTarget is not null)
                {
                    _ = Dispatcher.BeginInvoke(() =>
                    {
                        // The window may really exit before this deferred pass
                        // runs; scrolling a closed window's lists is pointless
                        // and unsafe.
                        if (_closed) return;

                        // ScrollIntoView realizes the target container itself; forcing
                        // a full layout pass first just stalled the deferred scroll.
                        if (newsScrollTarget is not null)
                        {
                            NewsList.ScrollIntoView(newsScrollTarget);
                            if (resetScroll)
                            {
                                GetListScrollViewer(NewsList)?.ScrollToTop();
                            }
                        }
                        if (resetScroll)
                        {
                            ScrollCalendarToCurrentTime();
                        }
                        else if (calendarScrollTarget is not null)
                        {
                            CalendarList.ScrollIntoView(calendarScrollTarget);
                        }
                    }, DispatcherPriority.Loaded);
                }
                CurrentTray?.SetToolTip($"{AppInfo.AppName} - {_news.Count} headlines · {_calendar.Count} events");

                var updatedAt = DateTime.Now;
                var status = $"Updated {updatedAt:HH:mm:ss} · {_news.Count} headlines · {_calendar.Count} events";
                if (newsResult.Errors.Count > 0)
                {
                    status += newsResult.SuccessfulFeeds == 0
                        ? $" - couldn't fetch news ({newsResult.Errors[0]})"
                        : $" ({newsResult.Errors.Count} feed(s) failed)";
                }
                if (calendarResult.Error is not null)
                {
                    status += " - calendar unavailable";
                }
                StatusDetailText.Text = status;
            }
            catch (Exception ex)
            {
                if (!_closed)
                {
                    StatusDetailText.Text = $"Update failed: {ex.Message}";
                }
            }
            finally
            {
                // Always release the refresh lock, even after a real exit -
                // otherwise every later call would early-return forever.
                _newsfeedRefreshing = false;

                // UI work (prewarming the hidden panel) is skipped once the
                // window has really exited.
                if (!_closed)
                {
                    // First completed background load pre-realizes the hidden panel.
                    PrewarmNewsfeedPanel();
                }
            }
        }

        // ---- Coming-up countdown (1s tick, labels only) ----

        private void NewsfeedCountdownTimer_Tick(object? sender, EventArgs e)
        {
            UpdateNewsfeedComingUp();
            if (_nextCalendarEvent is not null && _nextCalendarEvent.Scheduled <= DateTimeOffset.Now)
            {
                _nextCalendarEvent = null;
                _ = RefreshNewsfeedAsync();

                // The next event just expired: jump the calendar to the new
                // just-before-now item (no-op while the newsfeed view is closed).
                _ = Dispatcher.BeginInvoke(() => ScrollCalendarToCurrentTime(), DispatcherPriority.Loaded);
            }
        }

        private void UpdateNewsfeedComingUp()
        {
            if (_nextCalendarEvent is null)
            {
                // Render the idle state once - including the very first call,
                // when no coming-up state (not even an event) has ever been
                // painted - then skip the repeat work at 1 Hz.
                if (_lastComingUpEvent is not null || !_comingUpRendered)
                {
                    _lastComingUpEvent = null;
                    _lastComingUpDisplayValue = 0;
                    _comingUpRendered = true;
                    ComingUpPanel.Visibility = Visibility.Collapsed;
                    NextEventText.Text = "Next: -";
                    NextEventText.Foreground = NewsfeedGrayBrush;
                }
                return;
            }

            var remaining = _nextCalendarEvent.Scheduled - DateTimeOffset.Now;
            if (remaining < TimeSpan.Zero) remaining = TimeSpan.Zero;

            // The over-an-hour format ("Xh YYm") only changes when the minute
            // flips; the under-hour format changes each second. Cache the event
            // plus the displayed granularity so the 1 Hz tick skips the string
            // allocation and UI churn while nothing visible changes (e.g. an
            // event hours away sitting on the banner).
            var displayValue = remaining.TotalHours >= 1
                ? (int)remaining.TotalMinutes
                : (int)remaining.TotalSeconds;

            if (ReferenceEquals(_nextCalendarEvent, _lastComingUpEvent)
                && displayValue == _lastComingUpDisplayValue)
            {
                return;
            }

            _lastComingUpEvent = _nextCalendarEvent;
            _lastComingUpDisplayValue = displayValue;
            _comingUpRendered = true;

            ComingUpPanel.Visibility = Visibility.Visible;
            ComingUpTitle.Text =
                $"{_nextCalendarEvent.Scheduled.ToString("HH:mm", CultureInfo.InvariantCulture)} · {_nextCalendarEvent.Title}";
            ComingUpCountdown.Text = FormatNewsfeedCountdown(remaining);
            NextEventText.Text = $"Next: {_nextCalendarEvent.Title} in {FormatNewsfeedCountdown(remaining)}";
            NextEventText.Foreground = remaining < TimeSpan.FromHours(1)
                ? NewsfeedRedBrush
                : remaining < TimeSpan.FromHours(3) ? NewsfeedAmberBrush : NewsfeedGrayBrush;
        }

        private static string FormatNewsfeedCountdown(TimeSpan remaining) =>
            remaining.TotalHours >= 1
                ? $"{(int)remaining.TotalHours}h {remaining.Minutes:00}m"
                : $"{(int)remaining.TotalMinutes:00}:{remaining.Seconds:00}";

        private static string NewsKey(NewsItem item) => NewsfeedMerge.NewsKey(item);

        /// <summary>Key of the first (partially) visible news row, for restoring scroll position.</summary>
        private string? FirstVisibleNewsKey()
        {
            // Index the live Items collection directly - no copy needed, the
            // containers are looked up by the same index.
            var items = NewsList.Items;
            for (var i = 0; i < items.Count; i++)
            {
                if (NewsList.ItemContainerGenerator.ContainerFromIndex(i) is System.Windows.Controls.ListViewItem container &&
                    container.IsVisible &&
                    container.TransformToAncestor(NewsList).Transform(new System.Windows.Point(0, 0)).Y +
                        container.ActualHeight > 0 &&
                    items[i] is NewsItem item)
                {
                    return NewsKey(item);
                }
            }
            return null;
        }

        /// <summary>Key of the first (partially) visible calendar row, for restoring scroll position.</summary>
        private (DateTimeOffset Scheduled, string Title)? FirstVisibleCalendarKey()
        {
            var items = CalendarList.Items;
            for (var i = 0; i < items.Count; i++)
            {
                if (CalendarList.ItemContainerGenerator.ContainerFromIndex(i) is System.Windows.Controls.ListViewItem container &&
                    container.IsVisible &&
                    container.TransformToAncestor(CalendarList).Transform(new System.Windows.Point(0, 0)).Y +
                        container.ActualHeight > 0 &&
                    items[i] is CalendarItem item)
                {
                    return (item.Scheduled, item.Title);
                }
            }
            return null;
        }

        private void UpdateNewsfeedCounts()
        {
            var displayedNewsCount = NewsList.Items.Count;
            var displayedCalendarCount = CalendarList.Items.Count;

            NewsCountPillText.Text = _newsfeedImportantOnly
                ? $"{displayedNewsCount} of {_news.Count} headlines"
                : $"{_news.Count} headlines";
            CalendarCountPillText.Text = $"{displayedCalendarCount} events";
        }

        private void StockCodeButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: IndexConstituent stock })
            {
                IndexConstituentsList.SelectedItem = stock;
            }
        }

        private void SelectChartSymbol(IndexConstituent row)
        {
            if (string.IsNullOrWhiteSpace(row.QuoteSymbol)) return;
            if (_chartSymbolKey == row.QuoteSymbol) return;
            _chartSymbolKey = row.QuoteSymbol;
            var symbol = ChartSymbolResolver.Resolve(row.QuoteSymbol) with { DisplayName = row.Name };
            // Shortest timeframe first: the 5min pane takes the scheduler's first slot.
            ChartViewFiveMin.SetSymbol(symbol);
            ChartViewHourly.SetSymbol(symbol);
            ChartView.SetSymbol(symbol);
            UpdateCommonChartHeader();
        }

        private void SelectDefaultChartSymbol(MarketIndex index)
        {
            _chartSymbolKey = string.Empty;
            IndexConstituent? row = null;
            foreach (var item in _heavyweightItems)
            {
                if (item.IsIndex)
                {
                    row = item;
                    break;
                }
            }

            if (row is not null)
            {
                IndexConstituentsList.SelectedItem = row;
                SelectChartSymbol(row);
                return;
            }

            SelectChartSymbol(IndexCatalog.CreateIndexRow(index));
        }

        private void IndexConstituentsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (IndexConstituentsList.SelectedItem is IndexConstituent row) SelectChartSymbol(row);
        }

        private async Task RefreshIndexQuotesAsync()
        {
            // No new quote requests once the window has really exited; a
            // periodic tick can still fire this during the close sequence.
            if (_closed) return;

            var index = _selectedIndex;

            // Quotes are never fetched for a closed market, whatever triggered the
            // refresh (startup, quote timer, chart tab or an index switch).
            if (!MarketTimeService.IsMarketOpen(index)) return;

            // Some markets have no live quote source: fill Day/Week/Month from the
            // daily-history route instead of attempting (and failing) quote requests.
            if (!index.SupportsLiveQuotes)
            {
                SetTextBrush(IndexDrawerQuoteStatusText, "MutedBrush");
                IndexDrawerQuoteStatusText.Text =
                    "Live quotes unavailable for this market. Showing changes from daily history.";
                _ = RefreshRealizedHeavyweightPerformanceAsync();
                return;
            }

            var quoteSymbols = IndexCatalog.WithIndexRow(index, index.Heavyweights)
                .Select(constituent => constituent.QuoteSymbol)
                .Where(symbol => !string.IsNullOrWhiteSpace(symbol))
                .ToList();

            if (quoteSymbols.Count == 0)
            {
                _hasIndexQuotes = false;
                _lastQuotesUpdatedAt = null;
                _marketContext = string.Empty;

                var statusText =
                    $"Live change data is unavailable for the {index.Name}. Constituents are listed by index weight.";
                _liveIndexSnapshot = CreateIndexSnapshot(
                    $"{index.ShortName} heavyweights",
                    $"Change distribution of {index.Heavyweights.Count} constituents",
                    index.Heavyweights,
                    statusText,
                    statusIsError: false,
                    hasQuotes: false,
                    marketContext: string.Empty);

                ClearChangeDistribution();
                SetTextBrush(IndexDrawerQuoteStatusText, "MutedBrush");
                IndexDrawerQuoteStatusText.Text = statusText;

                return;
            }

            _quoteCts?.Cancel();
            var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            _quoteCts = cts;

            SetTextBrush(IndexDrawerQuoteStatusText, "MutedBrush");
            IndexDrawerQuoteStatusText.Text = "Loading latest changes…";

            try
            {
                var snapshot = await _quoteService.GetChangePercentsAsync(quoteSymbols, cts.Token);

                // The window may really be exiting (not just hiding to the
                // tray): _closed means the UI and heavyweight column must not
                // be touched again.
                if (_closed || !ReferenceEquals(_selectedIndex, index) || cts.IsCancellationRequested) return;

                if (snapshot.ChangePercents.Count == 0)
                {
                    throw new InvalidOperationException("No quotes returned.");
                }

                ApplyQuotes(snapshot, index);
                _ = RefreshRealizedHeavyweightPerformanceAsync();
            }
            catch (OperationCanceledException)
            {
                // Closing cancels _quoteCts while keeping the request identity
                // intact, which makes this catch reachable after a real exit:
                // _closed keeps the error line (and the snapshot status) off
                // the heavyweight column of a closed window.
                if (_closed || !ReferenceEquals(_selectedIndex, index) || !ReferenceEquals(_quoteCts, cts)) return;

                // The quote batch timed out, but the daily-history route (with its
                // own source backups) can still fill Day/Week/Month % for the rows.
                _ = RefreshRealizedHeavyweightPerformanceAsync();
                SetLiveIndexStatus(
                    "Latest changes timed out. Changes will retry automatically.",
                    statusIsError: true);
            }
            catch (Exception ex)
            {
                if (_closed || !ReferenceEquals(_selectedIndex, index) || !ReferenceEquals(_quoteCts, cts)) return;

                // The quote batch failed, but the daily-history route (with its
                // own source backups) can still fill Day/Week/Month % for the rows.
                _ = RefreshRealizedHeavyweightPerformanceAsync();
                SetLiveIndexStatus(
                    "Latest changes unavailable: " + ex.Message,
                    statusIsError: true);
            }
            finally
            {
                if (ReferenceEquals(_quoteCts, cts))
                {
                    _quoteCts = null;
                }

                cts.Dispose();
            }
        }

        private void ApplyQuotes(QuoteSnapshot snapshot, MarketIndex index)
        {
            var items = index.Heavyweights
                .Select(constituent => new IndexConstituent
                {
                    Rank = constituent.Rank,
                    Code = constituent.Code,
                    Name = constituent.Name,
                    Weight = constituent.Weight,
                    QuoteSymbol = constituent.QuoteSymbol,
                    ChangePercent = !string.IsNullOrWhiteSpace(constituent.QuoteSymbol)
                        && snapshot.ChangePercents.TryGetValue(
                            constituent.QuoteSymbol,
                            out var changePercent)
                        ? changePercent
                        : null
                })
                .ToList();

            var indexRow = IndexCatalog.CreateIndexRow(index);
            if (!string.IsNullOrWhiteSpace(index.ChartQuoteSymbol)
                && snapshot.ChangePercents.TryGetValue(index.ChartQuoteSymbol, out var indexChangePercent))
            {
                indexRow.ChangePercent = indexChangePercent;
            }

            var updatedAt = DateTime.Now;
            _hasIndexQuotes = true;
            _lastQuotesUpdatedAt = DateTime.UtcNow;
            _marketContext = BuildMarketContext(items, updatedAt, index);

            var timeText = FormatLocalTime(updatedAt);
            var missing = items.Count(item => !item.ChangePercent.HasValue);
            var statusText = missing == 0
                ? $"Updated {timeText}."
                : $"Updated {timeText}. {missing} unavailable.";

            // The heavyweight column always shows these live quotes, even while an
            // older analysis is on the main screen (history navigation does not
            // touch it); the snapshot is also recorded with each new analysis.
            _liveIndexSnapshot = CreateIndexSnapshot(
                $"{index.ShortName} heavyweights",
                $"Change distribution of {index.Heavyweights.Count} constituents",
                items,
                statusText,
                statusIsError: false,
                hasQuotes: true,
                _marketContext,
                indexRow.ChangePercent);

            var rows = new List<IndexConstituent>(items.Count + 1) { indexRow };
            rows.AddRange(items);
            HeavyweightSync.Sync(_heavyweightItems, rows);
            UpdateChangeDistribution(items);
            // Reflect the fresh list Day % in the chart header for the displayed symbol.
            UpdateCommonChartHeader();
            SetTextBrush(IndexDrawerQuoteStatusText, "MutedBrush");
            IndexDrawerQuoteStatusText.Text = statusText;
            MarkChartUpdated();
        }

        /// <summary>
        /// Lazily fills a realized heavyweight row's weekly and monthly performance,
        /// including the ★ index row, from recent daily closes. While the selected
        /// market is open, rows with populated performance are also refreshed on load
        /// (keeping the existing values on failure); when the market is closed, rows
        /// with populated performance are left alone so layout passes do not refetch.
        /// Failures and empty payloads keep the existing values without any modal error.
        /// </summary>
        private async void HeavyweightRow_Loaded(object sender, RoutedEventArgs e)
        {
            if (_closed) return;
            if (sender is not FrameworkElement element || element.DataContext is not IndexConstituent row)
            {
                return;
            }

            var quoteSymbol = (row.QuoteSymbol ?? string.Empty).Trim();
            if (quoteSymbol.Length == 0) return;
            var hasPerformance = row.WeeklyChangePercent.HasValue || row.MonthlyChangePercent.HasValue;
            if (hasPerformance && !MarketTimeService.IsMarketOpen(_selectedIndex)) return;
            await LoadHeavyweightPerformanceAsync(row, quoteSymbol, keepExistingOnFailure: hasPerformance);
        }

        private async Task LoadHeavyweightPerformanceAsync(
            IndexConstituent row,
            string quoteSymbol,
            bool keepExistingOnFailure)
        {
            try
            {
                IReadOnlyList<double> closes = Array.Empty<double>();
                for (var attempt = 0; attempt < 2; attempt++)
                {
                    if (_closed) return;
                    closes = await _trendCache.GetClosesAsync(quoteSymbol);
                    if (closes.Count > 0) break;
                    if (attempt == 0)
                    {
                        await Task.Delay(750);
                    }
                }

                if (_closed) return;
                if (!string.Equals(
                        (row.QuoteSymbol ?? string.Empty).Trim(),
                        quoteSymbol,
                        StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                if (closes.Count == 0 && keepExistingOnFailure) return;
                var (weekly, monthly) = ConstituentPerformance.Compute(closes);
                if (!keepExistingOnFailure || weekly.HasValue) row.WeeklyChangePercent = weekly;
                if (!keepExistingOnFailure || monthly.HasValue) row.MonthlyChangePercent = monthly;

                // Day % normally comes from the live quote, which is only fetched
                // while the market is open. When no live value is present (market
                // closed, or its quote has not arrived yet), fall back to the
                // change between the last two daily closes from this same load:
                // the last trading day's change while closed, today's intraday
                // change while open. A live quote value is never overwritten, so
                // the next quote refresh still replaces this fallback.
                if (!row.ChangePercent.HasValue
                    && ConstituentPerformance.ComputeDailyChange(closes) is { } dailyChange)
                {
                    row.ChangePercent = dailyChange;
                    UpdateChangeDistributionFromRows();

                    // Keep the chart header in step with the list when this row is
                    // the displayed symbol (the header value may still be "-"
                    // until this row's Day % lands).
                    if (ReferenceEquals(
                            FindHeavyweightRow(_heavyweightItems, ChartView.CurrentSymbol.Key),
                            row))
                    {
                        UpdateCommonChartHeader();
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Shutdown (CancelAll) or cancellation: leave the existing values as-is.
            }
            catch (Exception)
            {
                // Per-row feed/history failures must not surface as modal errors or
                // unobserved async-void exceptions; the next load may retry.
            }
        }

        /// <summary>
        /// Refreshes the weekly and monthly performance of the currently realized
        /// heavyweight rows on each quote refresh, keeping existing values on empty or
        /// failed loads.
        /// </summary>
        private async Task RefreshRealizedHeavyweightPerformanceAsync()
        {
            if (_closed) return;
            var updates = new List<Task>();
            for (var i = 0; i < _heavyweightItems.Count; i++)
            {
                var row = _heavyweightItems[i];
                var quoteSymbol = (row.QuoteSymbol ?? string.Empty).Trim();
                if (quoteSymbol.Length == 0) continue;
                if (IndexConstituentsList.ItemContainerGenerator.ContainerFromIndex(i) is null) continue;
                updates.Add(LoadHeavyweightPerformanceAsync(row, quoteSymbol, keepExistingOnFailure: true));
            }

            if (updates.Count > 0)
            {
                await Task.WhenAll(updates);
            }
        }

        private static IndexSnapshot CreateIndexSnapshot(
            string title,
            string subtitle,
            IReadOnlyList<IndexConstituent> constituents,
            string statusText,
            bool statusIsError,
            bool hasQuotes,
            string marketContext,
            double? indexChangePercent = null)
        {
            return new IndexSnapshot
            {
                Title = title,
                Subtitle = subtitle,
                Constituents = HeavyweightSync.SnapshotCopies(constituents),
                StatusText = statusText,
                StatusIsError = statusIsError,
                HasQuotes = hasQuotes,
                MarketContext = marketContext,
                IndexChangePercent = indexChangePercent
            };
        }

        /// <summary>
        /// Replaces the heavyweight column with a stored analysis-time snapshot. Used
        /// when a fresh analysis completes, so the list matches the chart and verdict
        /// just displayed. History navigation deliberately does not use this - stepping
        /// through older analyses only changes the main screen.
        /// </summary>
        private void ApplyIndexSnapshot(IndexSnapshot snapshot)
        {
            IndexDrawerTitleText.Text = snapshot.Title;
            IndexDrawerSubtitle.Text = snapshot.Subtitle;
            var indexRow = IndexCatalog.CreateIndexRow(_selectedIndex);
            indexRow.ChangePercent = snapshot.IndexChangePercent;
            var rows = new List<IndexConstituent>(snapshot.Constituents.Count + 1) { indexRow };
            rows.AddRange(snapshot.Constituents);
            HeavyweightSync.Sync(_heavyweightItems, rows);

            if (snapshot.HasQuotes)
            {
                UpdateChangeDistribution(snapshot.Constituents);
            }
            else
            {
                ClearChangeDistribution();
            }

            SetTextBrush(IndexDrawerQuoteStatusText, snapshot.StatusIsError ? "DangerBrush" : "MutedBrush");
            IndexDrawerQuoteStatusText.Text = snapshot.StatusText;
        }

        /// <summary>Updates the live snapshot's status and the visible heavyweight column.</summary>
        private void SetLiveIndexStatus(string statusText, bool statusIsError)
        {
            if (_liveIndexSnapshot is { } snapshot)
            {
                _liveIndexSnapshot = CreateIndexSnapshot(
                    snapshot.Title,
                    snapshot.Subtitle,
                    snapshot.Constituents,
                    statusText,
                    statusIsError,
                    snapshot.HasQuotes,
                    snapshot.MarketContext,
                    snapshot.IndexChangePercent);
            }

            SetTextBrush(IndexDrawerQuoteStatusText, statusIsError ? "DangerBrush" : "MutedBrush");
            IndexDrawerQuoteStatusText.Text = statusText;
        }

        /// <summary>
        /// Rebuilds the change distribution bar from the bound rows (excluding the
        /// synthetic ★ index row), used as rows acquire a Day % fallback while
        /// their performance loads one by one.
        /// </summary>
        private void UpdateChangeDistributionFromRows()
        {
            UpdateChangeDistribution(_heavyweightItems.Where(item => !item.IsIndex).ToList());
        }

        private void UpdateChangeDistribution(IReadOnlyList<IndexConstituent> items)
        {
            var breadth = HeavyweightBreadth.From(items);

            if (breadth.Total == 0)
            {
                ClearChangeDistribution();
                return;
            }

            SetDistributionSegment(ChangeDown2Column, ChangeDown2Bar, ChangeDown2CountText, breadth.Down2);
            SetDistributionSegment(ChangeDownColumn, ChangeDownBar, ChangeDownCountText, breadth.Down);
            SetDistributionSegment(ChangeUpColumn, ChangeUpBar, ChangeUpCountText, breadth.Up);
            SetDistributionSegment(ChangeUp2Column, ChangeUp2Bar, ChangeUp2CountText, breadth.Up2);

            HeavyweightDownCountText.Text = breadth.DownCount.ToString(CultureInfo.InvariantCulture);
            HeavyweightUpCountText.Text = breadth.UpCount.ToString(CultureInfo.InvariantCulture);
            HeavyweightBreadthPanel.Visibility = Visibility.Visible;
            ChangeDistributionPanel.Visibility = Visibility.Visible;
        }

        private static void SetDistributionSegment(
            ColumnDefinition column,
            Border bar,
            TextBlock countText,
            int count)
        {
            // Star widths keep the bar proportional to the counts. A zero-count
            // bucket collapses completely instead of leaving an empty gap.
            column.Width = new GridLength(count, GridUnitType.Star);
            bar.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
            countText.Text = count.ToString(CultureInfo.InvariantCulture);
        }

        private void ClearChangeDistribution()
        {
            HeavyweightBreadthPanel.Visibility = Visibility.Collapsed;
            ChangeDistributionPanel.Visibility = Visibility.Collapsed;
            HeavyweightDownCountText.Text = "0";
            HeavyweightUpCountText.Text = "0";

            foreach (var (column, bar, countText) in new[]
            {
                (ChangeDown2Column, ChangeDown2Bar, ChangeDown2CountText),
                (ChangeDownColumn, ChangeDownBar, ChangeDownCountText),
                (ChangeUpColumn, ChangeUpBar, ChangeUpCountText),
                (ChangeUp2Column, ChangeUp2Bar, ChangeUp2CountText)
            })
            {
                column.Width = new GridLength(0, GridUnitType.Star);
                bar.Visibility = Visibility.Collapsed;
                countText.Text = "0";
            }
        }

        /// <summary>
        /// Builds the background text sent to the AI with each analysis: the heavyweight
        /// quote context captured in <paramref name="indexSnapshot"/>, the latest news
        /// headlines acquired by the periodic newsfeed refresh (time and headline only),
        /// and the economic-calendar events that already have an actual value (upcoming
        /// events are not sent). Replaces the former external news-window screenshot.
        /// </summary>
        private string BuildBackgroundContext(IndexSnapshot indexSnapshot)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"Background data acquired {DateTime.Now:yyyy-MM-dd HH:mm} ({GetLocalTimeZoneAbbreviation()} time) by the app's periodic refresh:");

            if (!string.IsNullOrWhiteSpace(indexSnapshot.MarketContext))
            {
                sb.AppendLine();
                sb.AppendLine(indexSnapshot.MarketContext.Trim());
            }
            else
            {
                sb.AppendLine();
                sb.AppendLine("Heavyweight quote data is unavailable for the selected index.");
            }

            sb.AppendLine();
            if (_news.Count > 0)
            {
                sb.AppendLine("Latest news headlines (newest first):");
                foreach (var item in _news.Take(25))
                {
                    sb.AppendLine($"- [{item.Published.LocalDateTime:HH:mm}] {item.Title}");
                }
            }
            else
            {
                sb.AppendLine("News feed: not yet loaded.");
            }

            sb.AppendLine();
            if (_calendar.Count > 0)
            {
                // Only events that already have an actual (released) value are fed to
                // the AI; upcoming events have no actual yet and are ignored.
                var released = _calendar
                    .Where(entry => !string.IsNullOrWhiteSpace(entry.Actual))
                    .TakeLast(12)
                    .ToList();

                if (released.Count > 0)
                {
                    sb.AppendLine("Economic calendar (most recent events with an actual value; times local):");
                    foreach (var item in released)
                    {
                        AppendCalendarContextLine(sb, item);
                    }
                }
                else
                {
                    sb.AppendLine("Economic calendar: no events with an actual value yet.");
                }
            }
            else
            {
                sb.AppendLine("Economic calendar: not yet loaded.");
            }

            return sb.ToString().Trim();
        }

        private static void AppendCalendarContextLine(StringBuilder sb, CalendarItem item)
        {
            sb.AppendLine(
                $"- {item.Scheduled:ddd d MMM HH:mm} {item.CountryDisplay} {item.Title}: "
                + $"actual {item.ActualDisplay}, expected {item.ExpectedDisplay}, prior {item.PriorDisplay}"
                + (item.IsImportant ? " [IMPORTANT]" : string.Empty)
                + (item.IsNext ? " [NEXT]" : string.Empty));
        }

        private static string BuildMarketContext(
            IReadOnlyList<IndexConstituent> items,
            DateTime updatedAt,
            MarketIndex index)
        {
            var heading = $"{index.Name} largest constituents (highest index weight first, updated "
                + updatedAt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
                + " " + GetLocalTimeZoneAbbreviation() + " time):";

            var changes = items
                .Where(item => item.ChangePercent is { } value && double.IsFinite(value))
                .Select(item => item.ChangePercent!.Value)
                .ToList();

            var distribution = changes.Count == 0
                ? string.Empty
                : $"Change distribution ({changes.Count} quoted): "
                    + $"<-2% {changes.Count(value => value <= -2)}, "
                    + $"-2% to 0 {changes.Count(value => value > -2 && value < 0)}, "
                    + $"0 to 2% {changes.Count(value => value >= 0 && value < 2)}, "
                    + $">2% {changes.Count(value => value >= 2)}.\n";

            return heading + "\n"
                + distribution
                + string.Join("\n", items.Select(item => $"{item.Code} {item.Name}: {item.ChangeText}"));
        }

        private static string FormatLocalTime(DateTime time)
        {
            return $"{time.ToString("dd MMM HH:mm", CultureInfo.InvariantCulture)} "
                + $"({GetLocalTimeZoneAbbreviation()} time)";
        }

        private static string GetLocalTimeZoneAbbreviation()
        {
            var zone = TimeZoneInfo.Local;
            var name = zone.IsDaylightSavingTime(DateTime.Now)
                ? zone.DaylightName
                : zone.StandardName;

            var initials = string.Concat(name
                .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select(word => char.ToUpperInvariant(word[0])));

            return string.IsNullOrWhiteSpace(initials) ? "local" : initials;
        }


        private async void ProviderComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressProviderChange) return;
            if (e.AddedItems.Count == 0 || e.AddedItems[0] is not ComboBoxItem item) return;

            // Use the selected item's tag directly: an editable ComboBox can still hold the
            // previous provider's text when SelectionChanged fires, which would resolve the
            // wrong provider if we read ProviderComboBox.Text here.
            var provider = AiProviderCatalog.Get(item.Tag as string);

            // Don't carry the previous provider's model over: fall back to the newly
            // selected provider's stored model.
            await ApplyProviderAsync(provider, forceRefresh: false, preserveModel: string.Empty);

            // Remember this selection so the next start re-selects it.
            PersistActiveProvider();
        }

        /// <summary>
        /// Typing a name that matches a provider (or "Rename: old") and pressing Enter selects it.
        /// Free-form names are left in the box so they can be saved as a new custom provider.
        /// </summary>
        private void ProviderComboBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key != System.Windows.Input.Key.Enter) return;

            var text = ProviderComboBox.Text.Trim();
            var match = ProviderComboBox.Items.OfType<ComboBoxItem>()
                .FirstOrDefault(item =>
                    string.Equals(item.Content as string, text, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(item.Tag as string, text, StringComparison.OrdinalIgnoreCase));

            e.Handled = true;

            if (match is null) return;
            if (ReferenceEquals(ProviderComboBox.SelectedItem, match)) return;

            ProviderComboBox.SelectedItem = match;
        }

        /// <summary>
        /// When the dropdown closes on the Custom entry, keep its text highlighted so the next
        /// keystroke replaces it with the name of a new provider.
        /// </summary>
        private void ProviderComboBox_DropDownClosed(object? sender, EventArgs e)
        {
            if (GetSelectedProviderId() != "custom") return;
            HighlightProviderText();
        }

        private void ProviderComboBox_PreviewMouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            // Keep the full text highlight on the Custom entry so the next keystroke
            // replaces it with a new provider name. Don't handle the event so the
            // dropdown toggle still works.
            if (GetSelectedProviderId() == "custom"
                && ProviderComboBox.Template.FindName("PART_EditableTextBox", ProviderComboBox) is TextBox textBox
                && textBox.SelectionLength > 0)
            {
                textBox.SelectAll();
            }
        }

        private void HighlightProviderText()
        {
            if (ProviderComboBox.Template.FindName("PART_EditableTextBox", ProviderComboBox) is not TextBox textBox)
            {
                return;
            }

            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                textBox.Focus();
                textBox.SelectAll();
            }));
        }

        /// <summary>
        /// Reads ChartAnalysis.json (when present) into the provider catalog and refreshes the dropdown.
        /// A missing file leaves only the blank Custom entry, and nothing is written here.
        /// </summary>
        private void LoadProviderSettingsFile()
        {
            var definitions = new List<AiProviderDefinition>();
            var usedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var entry in ProviderSettingsFile.Order(ProviderSettingsFile.Load()))
            {
                if (string.IsNullOrWhiteSpace(entry.ApiBaseUrl)) continue;

                var name = entry.Name.Trim();

                // The [custom] section keeps the literal "custom" id; every other name gets a
                // unique saved id so the model catalogue cache never collides.
                string id;
                if (name.Equals("custom", StringComparison.OrdinalIgnoreCase))
                {
                    id = "custom";
                }
                else
                {
                    id = "saved:" + name.ToLowerInvariant();
                    if (!usedIds.Add(id)) id = "saved:" + Guid.NewGuid().ToString("N");
                }

                definitions.Add(new AiProviderDefinition(
                    id,
                    name,
                    entry.ApiBaseUrl.Trim(),
                    entry.ApiKey,
                    string.Empty,
                    Array.Empty<string>(),
                    requestJsonMode: true,
                    preferredModel: entry.Model ?? string.Empty));
            }

            AiProviderCatalog.SetSavedProviders(definitions);
            RebuildProviderItems();

            // With no file the dropdown is just "Custom", so show its blank fields too.
            if (definitions.Count == 0) ApplyProviderToUi(AiProviderCatalog.Custom);
        }

        /// <summary>Copies a provider and its stored key into the AI settings fields.</summary>
        private void ApplyProviderToUi(AiProviderDefinition provider)
        {
            _loadingAiFields = true;
            try
            {
                ApiBaseUrlTextBox.Text = provider.ApiBaseUrl;
                ApiKeyBox.Password = provider.ApiKey;
                ApiKeyTextBox.Text = provider.ApiKey;
                ShowApiKeyCheck.IsChecked = false;
                ApiKeyTextBox.Visibility = Visibility.Collapsed;
                ApiKeyBox.Visibility = Visibility.Visible;
                ModelComboBox.ItemsSource = Array.Empty<string>();
                ModelComboBox.Text = provider.PreferredModel;

                _settings.ProviderId = provider.Id;
                _settings.ApiBaseUrl = provider.ApiBaseUrl;
                _settings.ApiKey = provider.ApiKey;
                _settings.RequestJsonMode = provider.RequestJsonMode;
                _settings.Model = provider.PreferredModel;
            }
            finally
            {
                _loadingAiFields = false;
            }

            CaptureAiSettingsSnapshot();
            ShowModelStatus(DefaultModelHint(provider));
        }

        private void SetApiKeyDisplay(bool showPlainText)
        {
            _loadingAiFields = true;
            try
            {
                if (showPlainText)
                {
                    ApiKeyTextBox.Text = ApiKeyBox.Password;
                    ApiKeyTextBox.Visibility = Visibility.Visible;
                    ApiKeyBox.Visibility = Visibility.Collapsed;
                }
                else
                {
                    ApiKeyBox.Password = ApiKeyTextBox.Text;
                    ApiKeyBox.Visibility = Visibility.Visible;
                    ApiKeyTextBox.Visibility = Visibility.Collapsed;
                }
            }
            finally
            {
                _loadingAiFields = false;
            }
        }

        private void ShowApiKeyCheck_Changed(object sender, RoutedEventArgs e)
        {
            if (_loadingAiFields) return;
            SetApiKeyDisplay(ShowApiKeyCheck.IsChecked == true);
        }

        private void AiField_LostFocus(object sender, RoutedEventArgs e)
        {
            if (_loadingAiFields || _closed) return;
            AutoSaveProviderFromFields(showFeedback: false);
        }

        private void RebuildProviderItems()
        {
            var currentTag = (ProviderComboBox.SelectedItem as ComboBoxItem)?.Tag as string;

            _suppressProviderChange = true;
            try
            {
                ProviderComboBox.Items.Clear();
                foreach (var provider in AiProviderCatalog.All)
                {
                    ProviderComboBox.Items.Add(new ComboBoxItem
                    {
                        Content = provider.DisplayName,
                        Tag = provider.Id
                    });
                }

                var match = ProviderComboBox.Items.OfType<ComboBoxItem>()
                    .FirstOrDefault(item => string.Equals(item.Tag as string, currentTag,
                        StringComparison.OrdinalIgnoreCase));

                // All always ends with Custom, but keep the count guard so there is
                // never an item-0 fallback when the list is somehow empty.
                if (match is not null)
                {
                    ProviderComboBox.SelectedItem = match;
                }
                else if (ProviderComboBox.Items.Count > 0)
                {
                    ProviderComboBox.SelectedItem = ProviderComboBox.Items[0];
                }
            }
            finally
            {
                _suppressProviderChange = false;
            }
        }

        /// <summary>
        /// Any edit in the AI settings section re-evaluates the Save/Delete buttons:
        /// Save is enabled only while the fields differ from the last-saved snapshot,
        /// and Delete is enabled only for a provider saved in ChartAnalysis.json.
        /// </summary>
        private void AiSettingsField_Changed(object sender, RoutedEventArgs e)
        {
            UpdateAiSettingsButtonsState();
        }

        /// <summary>
        /// ComboBox has no TextChanged event in WPF, so hook the editable text box
        /// inside the provider/model combos to dirty-track typed (not just selected)
        /// values. The ComboBox template can be re-applied (theme change, template
        /// swap), which hands the editor a NEW TextBox instance and silently drops
        /// the hook - so re-run the lookup every time the combos load and attach
        /// only when the instance actually changed (single-subscription guard).
        /// </summary>
        private void HookAiComboBoxEditors()
        {
            if (_aiComboEditorsHooked) return;
            _aiComboEditorsHooked = true;

            foreach (var comboBox in new[] { ProviderComboBox, ModelComboBox })
            {
                HookComboBoxEditor(comboBox);
                comboBox.Loaded += (_, _) => HookComboBoxEditor(comboBox);
            }
        }

        /// <summary>Attaches the dirty-track hook to the combo's current editor, if it changed.</summary>
        private void HookComboBoxEditor(ComboBox comboBox)
        {
            comboBox.ApplyTemplate();
            if (comboBox.Template.FindName("PART_EditableTextBox", comboBox) is not TextBox editor) return;

            if (_aiComboEditors.TryGetValue(comboBox, out var hooked))
            {
                // Same template instance: already subscribed, nothing to do.
                if (ReferenceEquals(hooked, editor)) return;

                // New template: let go of the old editor so it cannot double-fire
                // if the old tree is ever resurrected.
                hooked.TextChanged -= AiSettingsField_Changed;
            }

            editor.TextChanged += AiSettingsField_Changed;
            _aiComboEditors[comboBox] = editor;
        }

        /// <summary>Records the current AI fields as the last-saved state (Save becomes disabled).</summary>
        private void CaptureAiSettingsSnapshot()
        {
            _savedAiProviderName = ProviderComboBox.Text.Trim();
            _savedAiApiBaseUrl = ApiBaseUrlTextBox.Text.Trim();
            _savedAiApiKey = ApiKeyBox.Password.Trim();
            _savedAiModel = ModelComboBox.Text.Trim();

            UpdateAiSettingsButtonsState();
        }

        private void UpdateAiSettingsButtonsState()
        {
            if (TestConnectionButton is null) return;
            var locked = _isBusy || _autoTimer.IsEnabled;
            TestConnectionButton.IsEnabled = !locked;
        }

        private bool IsAiFieldsDirty()
        {
            return !string.Equals(ProviderComboBox.Text.Trim(), _savedAiProviderName, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(ApiBaseUrlTextBox.Text.Trim(), _savedAiApiBaseUrl, StringComparison.Ordinal)
                || !string.Equals(ApiKeyBox.Password.Trim(), _savedAiApiKey, StringComparison.Ordinal)
                || !string.Equals(ModelComboBox.Text.Trim(), _savedAiModel, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Persists edited provider fields to ChartAnalysis.json when they changed.</summary>
        private bool AutoSaveProviderFromFields(bool showFeedback)
        {
            if (!IsAiFieldsDirty()) return false;

            var name = ProviderComboBox.Text.Trim();
            if (name.Length == 0)
            {
                if (showFeedback) ShowProviderFileStatus("Type a provider name first.", true);
                return false;
            }

            var baseUrl = ApiBaseUrlTextBox.Text.Trim();
            if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                if (showFeedback) ShowProviderFileStatus("Enter a valid HTTP(S) API base URL.", true);
                return false;
            }

            var provider = AiProviderCatalog.Resolve(name);
            var sectionName = name.Equals("custom", StringComparison.OrdinalIgnoreCase)
                ? ProviderSettingsFile.CustomSectionName
                : provider.Id == "custom" ? name : provider.DisplayName;

            var apiKey = ApiKeyBox.Password.Trim();
            var model = ModelComboBox.Text.Trim();
            var entries = ProviderSettingsFile.Load()
                .Where(entry => !entry.Name.Equals(sectionName, StringComparison.OrdinalIgnoreCase))
                .ToList();
            entries.Add(new SavedProviderEntry
            {
                Name = sectionName,
                ApiBaseUrl = baseUrl,
                ApiKey = apiKey,
                Model = model
            });

            _settings.Model = model;
            var activeId = sectionName.Equals(ProviderSettingsFile.CustomSectionName, StringComparison.OrdinalIgnoreCase)
                ? "custom"
                : "saved:" + sectionName.ToLowerInvariant();

            try
            {
                ProviderSettingsFile.Save(entries, activeId);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (showFeedback) ShowProviderFileStatus("Could not save ChartAnalysis.json: " + ex.Message, true);
                return false;
            }

            CaptureAiSettingsSnapshot();
            if (showFeedback) ShowProviderFileStatus("Saved " + sectionName + " to ChartAnalysis.json.", false);
            return true;
        }

        private void ShowProviderFileStatus(string message, bool isError)
        {
            if (ModelStatusText is null) return;
            ModelStatusText.Text = message;
            SetTextBrush(ModelStatusText, isError ? "DangerBrush" : "MutedBrush");
        }

        private async void TestConnectionButton_Click(object sender, RoutedEventArgs e)
        {
            if (_loadingAiFields) return;
            AutoSaveProviderFromFields(showFeedback: false);

            var baseUrl = ApiBaseUrlTextBox.Text.Trim();
            if (baseUrl.Length == 0)
            {
                ShowProviderFileStatus("Enter an API base URL first.", true);
                return;
            }

            ShowModelStatus("Testing connection…", forceShow: true);
            TestConnectionButton.IsEnabled = false;
            try
            {
                var catalog = await _providerService.GetCustomVisionModelsAsync(
                    baseUrl, ApiKeyBox.Password.Trim(), forceRefresh: true);
                if (_closed) return;
                ShowModelStatus(
                    catalog.IsLive
                        ? $"Connection OK — {catalog.Models.Count} model(s) available."
                        : "Connection failed: " + catalog.Message,
                    forceShow: true);
            }
            catch (Exception ex)
            {
                if (!_closed) ShowModelStatus("Connection failed: " + ex.Message, forceShow: true);
            }
            finally
            {
                if (!_closed)
                {
                    TestConnectionButton.IsEnabled = !(_isBusy || _autoTimer.IsEnabled);
                }
            }
        }

        /// <summary>
        /// Writes the currently selected provider id to ChartAnalysis.json so the next start re-selects
        /// it. Does nothing until at least one provider has been saved, so the app never creates
        /// the file on its own.
        /// </summary>
        private void PersistActiveProvider()
        {
            try
            {
                var entries = ProviderSettingsFile.Load();

                // Never create ChartAnalysis.json just because a provider was selected. Once the file
                // exists (for example after deleting the last saved provider) keep its
                // activeProvider key in sync, even when no sections remain.
                if (entries.Count == 0 && !File.Exists(ProviderSettingsFile.FilePath)) return;

                var activeId = (ProviderComboBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "custom";
                ProviderSettingsFile.Save(entries, activeId);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Persistence is best-effort; a write failure must not block closing or selection.
            }
        }

        private async void RefreshModelsButton_Click(object sender, RoutedEventArgs e)
        {
            AutoSaveProviderFromFields(showFeedback: false);
            var baseUrl = ApiBaseUrlTextBox.Text.Trim();
            var apiKey = ApiKeyBox.Password.Trim();
            var preserveModel = ModelComboBox.Text.Trim();

            if (baseUrl.Length == 0)
            {
                ShowModelStatus("Enter an API base URL first, then click Refresh.");
                return;
            }

            var catalog = await _providerService.GetCustomVisionModelsAsync(baseUrl, apiKey, forceRefresh: true);

            // Real exit while the models loaded: the fields (and the settings
            // snapshot) belong to a closed window now.
            if (_closed) return;

            var preferred = preserveModel;
            var models = catalog.Models.ToList();
            if (preferred.Length > 0
                && !models.Any(m => m.Equals(preferred, StringComparison.OrdinalIgnoreCase)))
            {
                models.Insert(0, preferred);
            }

            ModelComboBox.ItemsSource = models;
            ModelComboBox.Text = preferred.Length > 0 ? preferred : models.FirstOrDefault() ?? string.Empty;
            _settings.Model = ModelComboBox.Text;
            ShowModelStatus(catalog.Message);
        }

        private void CancelCurrentRun()
        {
            var cts = _analysisCts;
            if (cts is null || cts.IsCancellationRequested) return;

            cts.Cancel();
            SetStatus("Analysis stopped.");
        }

        private void RequestAutoCaptureNow()
        {
            if (!_autoTimer.IsEnabled) return;

            if (_isBusy)
            {
                // The current run owns the UI; fire the next one as soon as it finishes.
                _autoRunNowRequested = true;
                SetStatus("Auto mode - analysis queued for the moment the current analysis finishes.");
                return;
            }

            // Re-arm the existing timer at "now" so the normal auto-mode path runs the analysis.
            _forceAutoCapture = true;
            _autoTimer.Interval = TimeSpan.FromMilliseconds(1);
            _nextRunAt = DateTime.Now;
            UpdateScheduleUi();
            SetStatus("Auto mode - analyzing the chart now…");
        }

        private void StopCurrentRun()
        {
            _autoStoppedOnCancel = _autoTimer.IsEnabled;
            if (_autoStoppedOnCancel) StopAuto();

            var cts = _analysisCts;
            if (cts is null || cts.IsCancellationRequested) return;

            cts.Cancel();
            SetStatus(_autoStoppedOnCancel ? "Stopping auto mode and analysis…" : "Stopping analysis…");
        }

        private async void AutoModeButton_Click(object sender, RoutedEventArgs e)
        {
            if (_autoTimer.IsEnabled)
            {
                // The auto-mode icon is also the stop control while auto mode is active.
                StopCurrentRun();
                return;
            }

            try
            {
                _settings = ReadSettingsFromUi();
                ValidateSettings(_settings);

                _autoRunNowRequested = false;
                _forceAutoCapture = false;
                var scheduled = ScheduleNextAutoRun();
                if (scheduled)
                {
                    _autoTimer.Start();
                    _countdownTimer.Start();
                }
                SetBusy(_isBusy);
                UpdateScheduleUi();

                if (!scheduled)
                {
                    // Automatic refresh is off with the market open, so there is
                    // no next run: ScheduleNextAutoRun already stopped the timer,
                    // put any parked windows back and cleared the next-run marker
                    // (UpdateScheduleUi above leaves the icon unpressed). Say what
                    // is missing instead of counting down to a run that will
                    // never happen - no first analysis either, since auto mode
                    // itself never started.
                    SetStatus("Auto mode needs a refresh interval - set one in General settings.", true);
                    return;
                }

                // Every off -> on transition runs one analysis immediately, then
                // ScheduleNextAutoRun (after the run) decides the next slot: the
                // repeat interval while the market is open, or the next market open.
                SetStatus(MarketTimeService.IsMarketOpen(_selectedIndex)
                    ? "Auto mode started - running the first analysis…"
                    : $"Auto mode started - running a first analysis, then waiting for the {_selectedIndex.MarketName} market to open…");
                await RunAnalysisAsync();
            }
            catch (Exception ex)
            {
                StopAuto();
                SetStatus("Auto mode could not start: " + ex.Message, true);
            }
        }

        private void AutoTimer_Tick(object? sender, EventArgs e)
        {
            // Leave "analyze now" mode after a single tick, even if the timer was shortened by
            // the Analyze button. ScheduleNextAutoRun will set the real interval when the run ends.
            var forceCapture = _forceAutoCapture;
            _forceAutoCapture = false;
            _autoTimer.Interval = GetAutoRepeatInterval();

            if (_isBusy)
            {
                if (forceCapture) _forceAutoCapture = true;
                return;
            }

            if (!forceCapture && !MarketTimeService.IsMarketOpen(_selectedIndex))
            {
                // Keep auto mode armed, but do not analyze outside market hours. The next tick
                // is moved to the next market open so the countdown matches it.
                ScheduleNextAutoRun();
                SetStatus(
                    $"Auto mode is waiting for the {_selectedIndex.MarketName} market to open "
                    + $"({_selectedIndex.SessionDescription}).");
                return;
            }

            _ = RunAnalysisAsync();
        }

        /// <summary>
        /// Points the auto timer at the next allowed analysis: the common refresh
        /// interval (General settings) while the market is open, or the next market
        /// open while it is closed. Returns false when automatic refresh is off and
        /// the market is open - then there is no next run and the timer (and its
        /// countdown) is stopped. Reaching that from the end of a run keeps the run
        /// that just finished on screen; reaching it from the auto-mode button means
        /// the mode never started (see AutoModeButton_Click's status message).
        /// </summary>
        private bool ScheduleNextAutoRun()
        {
            if (!MarketTimeService.IsMarketOpen(_selectedIndex))
            {
                var wait = GetAutoRepeatInterval();
                var nextOpenUtc = MarketTimeService.GetNextMarketOpenUtc(_selectedIndex, DateTime.UtcNow);
                if (nextOpenUtc.HasValue)
                {
                    wait = nextOpenUtc.Value - DateTime.UtcNow;
                }

                if (wait < TimeSpan.FromSeconds(1))
                {
                    wait = TimeSpan.FromSeconds(1);
                }

                _autoTimer.Interval = wait;
                _nextRunAt = DateTime.Now.Add(wait);
                return true;
            }

            var common = CommonRefreshInterval;
            if (common == TimeSpan.Zero)
            {
                _nextRunAt = null;

                // Auto mode effectively ends here without StopAuto being called, so
                // stop the countdown timer too, otherwise it keeps ticking against a
                // "pending" run that will never come.
                _autoTimer.Stop();
                _countdownTimer.Stop();
                return false;
            }

            _autoTimer.Interval = common;
            _nextRunAt = DateTime.Now.Add(common);
            return true;
        }

        private void CountdownTimer_Tick(object? sender, EventArgs e)
        {
            UpdateCountdownText();
        }

        private void AnalysisTimeoutTimer_Tick(object? sender, EventArgs e)
        {
            UpdateAnalysisTimeoutText();
        }

        private void QuoteTimer_Tick(object? sender, EventArgs e)
        {
            // No new quote loads once the window has really exited (the timer
            // is stopped on close, but a tick already in flight is guarded).
            if (_closed) return;

            if (!_selectedIndex.HasQuoteData) return;

            // Quotes refresh only while the selected index's cash market is open.
            if (!MarketTimeService.IsMarketOpen(_selectedIndex)) return;

            _ = RefreshIndexQuotesAsync();
        }

        private void UpdateAnalysisTimeoutText()
        {
            if (!_analysisDeadline.HasValue)
            {
                AnalysisTimeoutText.Visibility = Visibility.Collapsed;
                return;
            }

            var seconds = Math.Ceiling((_analysisDeadline.Value - DateTime.Now).TotalSeconds);
            AnalysisTimeoutText.Visibility = Visibility.Visible;
            SetTextBrush(AnalysisTimeoutText, "TextBrush");
            AnalysisTimeoutText.Text = seconds <= 0
                ? "AI timeout - stopping…"
                : $"AI timeout in {seconds:0}s";
        }

        /// <summary>
        /// Reports an automatic retry from the AI service and restarts the visible countdown for
        /// the next attempt.
        /// </summary>
        private void OnAiRetryStatus(string message)
        {
            // The service reports retries through this callback while the run's
            // await is still in flight; the window may really be exiting at
            // that moment, in which case neither the status bar nor the
            // countdown may be touched.
            if (_closed) return;

            SetStatus(message);
            _analysisDeadline = DateTime.Now.AddSeconds(AiAnalysisService.RequestTimeoutSeconds);
            UpdateAnalysisTimeoutText();
        }

        private void ClearResults(bool showStatus)
        {
            CloseImageViewer();
            _lastImageBytes = null;
            _lastImageSource = string.Empty;
            _analysisCount = 0;
            PreviewImage.Source = null;
            PreviewPlaceholder.Text = "No chart analyzed yet - toggle Auto.";
            PreviewPlaceholder.Visibility = Visibility.Visible;
            ResetVerdict();

            if (showStatus)
            {
                SetStatus("Results cleared.");
            }
        }

        private async Task RunAnalysisAsync()
        {
            // Real exit while a run was being queued (an auto tick during
            // close): start nothing and touch nothing.
            if (_closed) return;

            if (_isBusy)
            {
                SetStatus("An analysis is already running - skipping this run.");
                return;
            }

            _autoStoppedOnCancel = false;
            using var cts = new CancellationTokenSource();
            _analysisCts = cts;
            var token = cts.Token;
            var runStarted = false;
            var resultDisplayed = false;

            try
            {
                _settings = ReadSettingsFromUi();
                ValidateSettings(_settings);
                SetBusy(true);
                ShowAnalysisStarted();
                UpdateCountdownText();
                runStarted = true;

                var snapshotResults = await Task.WhenAll(
                    ChartView.GetPaneSnapshotAsync(token),
                    ChartViewHourly.GetPaneSnapshotAsync(token),
                    ChartViewFiveMin.GetPaneSnapshotAsync(token));

                // The window may really have exited while the chart rendered; do not
                // touch the UI (or the history being cleared) from here on.
                if (_closed) return;

                var chartLabels = new[] { "Daily", "Hourly", "5min" };
                var snapshots = new List<Controls.ChartPaneSnapshot>();
                var labels = new List<string>();
                for (var i = 0; i < snapshotResults.Length; i++)
                {
                    if (snapshotResults[i] is { Data.Bars.Count: > 1 } snapshot)
                    {
                        snapshots.Add(snapshot);
                        labels.Add(chartLabels[i]);
                    }
                }

                if (snapshots.Count == 0)
                {
                    throw new InvalidOperationException("Chart data is not ready yet - wait for the chart to load and try again.");
                }

                // Render the PNG on the UI thread; this flow has no ConfigureAwait(false).
                // The panes are rendered from their live snapshots so the image matches
                // the visible pan offset, zoom and shared price range.
                var png = snapshots.Count == 1
                    ? ChartImageService.RenderSnapshotPng(snapshots[0])
                    : ChartImageService.RenderCombinedSnapshotPng(snapshots, labels);
                var source = $"{snapshots[0].Data.Series.DisplayName} · {string.Join(", ", labels)} charts";

                // The run stays in the background: the previously displayed analysis (and its
                // screenshots) stays on screen until the new result is ready.
                SetStatus($"Analyzing {source} with {_settings.Model}…");

                // The service enforces the same limit on the HTTP request; mirror it as a visible countdown.
                _analysisDeadline = DateTime.Now.AddSeconds(AiAnalysisService.RequestTimeoutSeconds);
                UpdateAnalysisTimeoutText();
                _analysisTimeoutTimer.Start();

                // Snapshot the sidebar exactly as it is sent to the AI, so stepping back to this
                // analysis restores the matching heavyweights and quote timestamp.
                var indexSnapshot = _liveIndexSnapshot ?? CreateIndexSnapshot(
                    IndexDrawerTitleText.Text,
                    IndexDrawerSubtitle.Text,
                    _indexHeavyweights,
                    IndexDrawerQuoteStatusText.Text,
                    statusIsError: false,
                    _hasIndexQuotes,
                    _marketContext);

                // Background context (heavyweights + news feed + economic calendar)
                // acquired by the periodic refresh, snapshotted at send time.
                var backgroundContext = BuildBackgroundContext(indexSnapshot);

                var result = await _aiService.AnalyzeAsync(
                    png, _settings, token, backgroundContext, OnAiRetryStatus);

                // Real exit while the AI was thinking: the history is already
                // cleared and the window gone - dropping the result here is the
                // only safe move.
                if (_closed) return;

                // The new analysis lands at the newest history position and replaces what is
                // displayed straight away, even if the user was browsing an older entry.
                AddAnalysisHistoryEntry(result, png, source, indexSnapshot);
                _lastImageSource = source;
                DisplayResult(result);
                ApplyIndexSnapshot(indexSnapshot);
                UpdatePreview(png);
                UpdateCapturedBadge(_analysisHistory[_historyPosition]);
                UpdateHistoryNavButtons();
                resultDisplayed = true;

                CheckEntryAlert(result);

                _analysisCount++;
                SetStatus($"Analysis {_analysisCount} complete - {result.TrendNormalized}, {result.ReversalNormalized}.");
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested)
            {
                // The closing path cancels in-flight runs, so this catch is
                // reachable after a real exit: report the stop only while the
                // window is still alive.
                if (!_closed)
                {
                    SetStatus(_autoStoppedOnCancel ? "Analysis stopped - auto mode off." : "Analysis stopped.");
                }
            }
            catch (OperationCanceledException)
            {
                if (!_closed)
                {
                    SetStatus("Analysis failed: the request timed out.", true);
                }
            }
            catch (AiQuotaExceededException)
            {
                // Quota exhaustion is permanent, not a server-busy condition: stop auto mode so
                // it does not try again on its next interval. The full provider body stays in
                // the raw response viewer; the status bar keeps only an actionable summary.
                // (After a real exit there is nothing to do: the closing path already
                // stopped auto mode and owns every remaining UI update.)
                if (!_closed)
                {
                    var wasAuto = _autoTimer.IsEnabled;
                    if (wasAuto) StopAuto();

                    SetStatus(
                        "AI quota exceeded - "
                        + (wasAuto ? "auto mode stopped. " : string.Empty)
                        + "Check the provider's plan, credits or billing details.",
                        true);
                }
            }
            catch (Exception ex)
            {
                if (!_closed)
                {
                    SetStatus("Analysis failed: " + ex.Message, true);
                }
            }
            finally
            {
                // Non-UI cleanup always runs, closed or not: stop the timeout
                // countdown, drop the deadline and release the run's CTS slot
                // (the using statement disposes the CTS itself on the way out).
                _analysisTimeoutTimer.Stop();
                _analysisDeadline = null;
                _analysisCts = null;

                // Real exit: no UI work from here - no timeout label, no busy
                // reset, no verdict placeholders, no auto-rescheduling, no
                // schedule text. The closing path owns all of that now, and
                // the _closed early returns above land here too.
                if (!_closed)
                {
                    AnalysisTimeoutText.Visibility = Visibility.Collapsed;
                    SetBusy(false);

                    // With an existing analysis the previous result was never cleared, so a failed
                    // or cancelled run simply leaves it on screen. Only the first-ever run has
                    // progress placeholders that need resetting.
                    if (runStarted && !resultDisplayed && _analysisHistory.Count == 0)
                    {
                        ResetVerdict();
                        PreviewImage.Source = null;
                        PreviewPlaceholder.Text = "No chart analyzed yet - toggle Auto.";
                        PreviewPlaceholder.Visibility = Visibility.Visible;
                    }
                    if (_autoTimer.IsEnabled)
                    {
                        if (_autoRunNowRequested)
                        {
                            // The user asked for an immediate analysis while this run was in progress.
                            _autoRunNowRequested = false;
                            _forceAutoCapture = true;
                            _autoTimer.Interval = TimeSpan.FromMilliseconds(1);
                            _nextRunAt = DateTime.Now;
                        }
                        else
                        {
                            ScheduleNextAutoRun();
                        }
                    }
                    else
                    {
                        _autoRunNowRequested = false;
                    }
                    UpdateScheduleUi();
                }
            }
        }


        private AppSettings ReadSettingsFromUi()
        {
            var providerId = GetSelectedProviderId();
            var enteredKey = ApiKeyBox.Password.Trim();

            // A typed name that is not part of the dropdown (e.g. a newly typed provider) is kept
            // as "name:<text>" so the saved selection survives restarts without a rebuild.
            var typedProvider = ProviderComboBox.Text.Trim();
            var isListItem = ProviderComboBox.Items.OfType<ComboBoxItem>().Any(item =>
                string.Equals(item.Content as string, typedProvider, StringComparison.OrdinalIgnoreCase)
                || string.Equals(item.Tag as string, typedProvider, StringComparison.OrdinalIgnoreCase));
            if (typedProvider.Length > 0 && !isListItem)
            {
                providerId = AiProviderCatalog.NamedSelection(typedProvider);
            }

            var updated = new AppSettings
            {
                // Preserve shell behaviour settings owned by the AppTemplate settings page.
                RunAtStartup = _settings.RunAtStartup,
                StartMinimizedToTray = _settings.StartMinimizedToTray,
                MinimizeToTrayOnMinimize = _settings.MinimizeToTrayOnMinimize,
                MinimizeToTrayOnClose = _settings.MinimizeToTrayOnClose,
                AlwaysOnTop = _settings.AlwaysOnTop,
                Theme = _settings.Theme,
                ProviderId = providerId,
                ApiBaseUrl = ApiBaseUrlTextBox.Text.Trim(),
                Model = ModelComboBox.Text.Trim(),
                ApiKey = enteredKey.Length > 0
                    ? enteredKey
                    : (providerId.Equals("custom", StringComparison.OrdinalIgnoreCase)
                        ? string.Empty
                        : _settings.ApiKey),
                Strategy = GetSelectedStrategy(),
                EntryAlertPercent = GetSelectedEntryAlertPercent(),
                RequestJsonMode = _settings.RequestJsonMode,
                IndexId = _selectedIndex.Id,
                ChartTimeframe = _settings.ChartTimeframe,
                ChartShowMovingAverages = _settings.ChartShowMovingAverages,
                ChartShowRsi = _settings.ChartShowRsi,
                ChartShowMacd = _settings.ChartShowMacd
            };
            _settingsService.Settings = updated;
            return updated;
        }

        private static void ValidateSettings(AppSettings settings)
        {
            if (!Uri.TryCreate(settings.ApiBaseUrl, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                throw new InvalidOperationException("Enter a valid HTTP(S) API base URL.");
            }

            if (string.IsNullOrWhiteSpace(settings.Model))
            {
                throw new InvalidOperationException("Enter an AI model name.");
            }

            if (AiAnalysisService.RequiresApiKey(settings.ApiBaseUrl) && string.IsNullOrWhiteSpace(settings.ApiKey))
            {
                throw new InvalidOperationException("Enter an API key, or point the base URL at a local OpenAI-compatible server.");
            }
        }

        private void ApplySettingsToUi()
        {
            LoadSettingsIntoPanel();
            // The provider fields are filled by LoadProviderSettingsFile from ChartAnalysis.json.
            SelectProviderInUi(_settings.ProviderId);

            // Restore the model last saved by the user.
            ModelComboBox.Text = _settings.Model;

            SelectStrategyInUi(_settings.Strategy);
            SelectEntryAlertPercent(_settings.EntryAlertPercent);
            SelectIndexInUi(_settings.IndexId);
        }

        private void MainWindow_PreviewMouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            // A new mouse gesture never inherits the previous gesture's suppression.
            _marketIndexContextMenuSuppression.OnMouseDown();

            // Menu items live in the popup's own visual tree, which never tunnels through
            // the window, so any press reaching this handler is outside the open menu.
            if (!MarketIndexMenu.IsOpen) return;

            // Outside press: close without selecting, without moving focus back to the
            // heading, and without swallowing the press so the clicked control still works.
            MarketIndexMenu.IsOpen = false;

            // The press was on the heading itself: consume it so the button does not raise
            // Click and immediately reopen the menu. A second click toggles the picker closed.
            if (ReferenceEquals(FindButtonBase(e.OriginalSource as DependencyObject), MarketIndexPickerButton))
            {
                e.Handled = true;
            }
        }

        private void MainWindow_PreviewMouseNonLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            // A new mouse gesture never inherits the previous gesture's suppression.
            _marketIndexContextMenuSuppression.OnMouseDown();

            // StaysOpen="True" disables WPF's automatic outside-press close, so
            // right/middle presses outside the popup also dismiss the picker here.
            if (e.ChangedButton != System.Windows.Input.MouseButton.Right
                && e.ChangedButton != System.Windows.Input.MouseButton.Middle) return;
            if (!MarketIndexMenu.IsOpen) return;

            // Close without selecting and without moving focus back to the heading.
            MarketIndexMenu.IsOpen = false;

            // Press on the heading itself: consume it so the button does not act, and for
            // a right press suppress the attached ContextMenu that WPF would otherwise
            // open on right-button up. Outside presses pass through unchanged.
            if (ReferenceEquals(FindButtonBase(e.OriginalSource as DependencyObject), MarketIndexPickerButton))
            {
                e.Handled = true;
                if (e.ChangedButton == System.Windows.Input.MouseButton.Right)
                {
                    _marketIndexContextMenuSuppression.OnDismissingRightPress();
                }
            }
        }

        private void MainWindow_PreviewMouseUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            // The suppressed context menu belongs to the release of the dismissing right
            // press, so the suppression ends here even when that release lands off the
            // heading or never reaches the window.
            if (_marketIndexContextMenuSuppression.OnMouseUp(e.ChangedButton))
            {
                e.Handled = true;
            }
        }

        private void MarketIndexPickerButton_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            // Safety net for an opening raised without a routed right-button release.
            if (!_marketIndexContextMenuSuppression.OnContextMenuOpening()) return;

            e.Handled = true;
        }

        private void MainWindow_Deactivated(object? sender, EventArgs e)
        {
            // StaysOpen="True" turns off WPF's own outside-application dismissal.
            if (MarketIndexMenu.IsOpen) MarketIndexMenu.IsOpen = false;

            // No mouse gesture survives deactivation, so neither does its suppression.
            _marketIndexContextMenuSuppression.OnDeactivated();
        }

        private void MarketIndexMenu_Opened(object? sender, RoutedEventArgs e)
        {
            MarketIndexMenu.PlacementTarget = MarketIndexPickerButton;
            RefreshMarketIndexMenuSelection();
        }

        private void MarketIndexMenu_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key != System.Windows.Input.Key.Escape) return;

            MarketIndexMenu.IsOpen = false;
            MarketIndexPickerButton.Focus();
            e.Handled = true;
        }

        private void RefreshMarketIndexMenuSelection()
        {
            foreach (var item in MarketIndexMenu.Items.OfType<MenuItem>())
            {
                item.FontWeight = ReferenceEquals(item.Tag, _selectedIndex)
                    ? FontWeights.SemiBold
                    : FontWeights.Normal;
            }
        }

        private void MarketIndexPickerButton_Click(object sender, RoutedEventArgs e)
        {
            if (!MarketIndexPickerButton.IsEnabled) return;

            // Keyboard activation (Space/Enter) while open, or any residual open state.
            if (MarketIndexMenu.IsOpen)
            {
                MarketIndexMenu.IsOpen = false;
                return;
            }

            RefreshMarketIndexMenuSelection();
            MarketIndexMenu.PlacementTarget = MarketIndexPickerButton;
            MarketIndexMenu.IsOpen = true;
        }

        private void MarketIndexMenuItem_Click(object sender, RoutedEventArgs e)
        {
            var index = (sender as MenuItem)?.Tag as MarketIndex;
            MarketIndexMenu.IsOpen = false;

            if (index is null
                || ReferenceEquals(index, _selectedIndex)
                || !MarketIndexPickerButton.IsEnabled)
            {
                return;
            }

            SelectMarketIndexFromPicker(index);
        }

        private void SelectMarketIndexFromPicker(MarketIndex index)
        {
            ApplySelectedIndex(index, loadQuotes: true);
            PersistChartPreferences();
        }

        private void SelectIndexInUi(string indexId)
        {
            var index = IndexCatalog.FindById(indexId)
                ?? IndexCatalog.DefaultIndex;

            ApplySelectedIndex(index, loadQuotes: false);
        }

        private void ApplySelectedIndex(MarketIndex index, bool loadQuotes)
        {
            _selectedIndex = index;
            _settings.IndexId = index.Id;
            _indexHeavyweights = index.Heavyweights;

            // Drop the previous market's request and state before anything for the
            // new market is loaded, so a slow response for the old index can never
            // apply (ReferenceEquals(_selectedIndex, index) rejects it) and the old
            // market's breadth/distribution cannot linger on screen.
            _quoteCts?.Cancel();
            _quoteCts = null;
            _hasIndexQuotes = false;
            _lastQuotesUpdatedAt = null;
            _marketContext = string.Empty;
            ClearChangeDistribution();

            var marketOpen = MarketTimeService.IsMarketOpen(index);
            var title = $"{index.ShortName} heavyweights";
            var subtitle = $"Change distribution of {index.Heavyweights.Count} constituents";
            var statusText = !index.HasQuoteData
                ? $"Live change data is unavailable for the {index.Name}. Constituents are listed by index weight."
                : !marketOpen
                    ? "Market closed. Showing the last trading day's changes."
                    : !index.SupportsLiveQuotes
                        ? "Live quotes unavailable for this market. Showing changes from daily history."
                        : loadQuotes
                            ? "Loading latest changes…"
                            : AutoRefreshStatusText();

            SetTextBrush(IndexDrawerQuoteStatusText, "MutedBrush");
            IndexDrawerQuoteStatusText.Text = statusText;

            // Bound rows reused by HeavyweightSync (same shape) would keep the prior
            // market's quote/change values and sparkline; clear them before syncing so
            // shared symbols cannot briefly show stale changes.
            foreach (var item in _heavyweightItems)
            {
                item.ChangePercent = null;
                item.WeeklyChangePercent = null;
                item.MonthlyChangePercent = null;
                item.TrendCloses = Array.Empty<double>();
                item.TrendSlots = 0;
            }

            HeavyweightSync.Sync(_heavyweightItems, IndexCatalog.WithIndexRow(index, _indexHeavyweights));
            ChartView.SetMarket(index);
            ChartViewHourly.SetMarket(index);
            ChartViewFiveMin.SetMarket(index);
            SelectDefaultChartSymbol(index);
            UpdateCommonChartHeader();
            IndexDrawerTitleText.Text = title;
            IndexDrawerSubtitle.Text = subtitle;
            MarketIndexPickerButton.ToolTip = $"{index.Name}: {index.SessionDescription}";

            _liveIndexSnapshot = CreateIndexSnapshot(
                title,
                subtitle,
                _indexHeavyweights,
                statusText,
                statusIsError: false,
                hasQuotes: false,
                marketContext: string.Empty);

            if (_autoTimer.IsEnabled)
            {
                ScheduleNextAutoRun();
            }

            if (index.HasQuoteData && loadQuotes && marketOpen)
            {
                _ = RefreshIndexQuotesAsync();
            }

            // The cleared weekly/monthly/trend values of rows that survived the sync
            // are reloaded for the new market even when no quote fetch runs or one
            // fails; only realized rows are touched and the trend cache coalesces
            // with any row-load fetches and serves cached results for ten minutes.
            _ = RefreshRealizedHeavyweightPerformanceAsync();
        }

        private void SelectProviderInUi(string providerId)
        {
            // The value may be a provider id or a "name:"-prefixed display name from ChartAnalysis.json.
            var wanted = providerId.StartsWith("name:", StringComparison.OrdinalIgnoreCase)
                ? providerId["name:".Length..]
                : providerId;

            _suppressProviderChange = true;
            var matched = false;
            for (var i = 0; i < ProviderComboBox.Items.Count; i++)
            {
                if (ProviderComboBox.Items[i] is ComboBoxItem item
                    && (string.Equals(item.Tag as string, providerId, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(item.Content as string, wanted, StringComparison.OrdinalIgnoreCase)))
                {
                    ProviderComboBox.SelectedIndex = i;
                    matched = true;
                    break;
                }
            }

            if (!matched && ProviderComboBox.Items.Count > 0)
            {
                ProviderComboBox.SelectedIndex = 0;
            }

            _suppressProviderChange = false;
        }


        private int GetSelectedEntryAlertPercent()
        {
            return SnapEntryAlertPercent(EntryAlertPercentSlider.Value);
        }

        private void SelectEntryAlertPercent(int percent)
        {
            EntryAlertPercentSlider.Value = SliderValueForEntryAlertPercent(percent);
            UpdateEntryAlertPercentText();
        }

        /// <summary>
        /// The alert scale is Off followed by 60-95 in 5-point steps. The slider moves over scale
        /// positions (0 = Off, 1 = 60%, ..., 8 = 95%) so a drag or one keyboard step always lands on
        /// a selectable choice instead of an unusable 5-55% threshold.
        /// </summary>
        private static int SnapEntryAlertPercent(double sliderValue)
        {
            var position = (int)Math.Round(sliderValue, MidpointRounding.AwayFromZero);
            return position <= 0 ? 0 : Math.Clamp(55 + position * 5, 60, 95);
        }

        private static double SliderValueForEntryAlertPercent(int percent)
        {
            if (percent <= 0) return 0;

            var position = (int)Math.Round((percent - 55) / 5.0, MidpointRounding.AwayFromZero);
            return Math.Clamp(position, 1, 8);
        }

        private void EntryAlertPercentSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (EntryAlertPercentValueText is not null) UpdateEntryAlertPercentText();
        }

        private void UpdateEntryAlertPercentText()
        {
            var percent = SnapEntryAlertPercent(EntryAlertPercentSlider.Value);
            EntryAlertPercentValueText.Text = percent == 0 ? "Off" : $"{percent}%";
        }

        private AnalysisStrategy GetSelectedStrategy()
        {
            var tag = (StrategyComboBox.SelectedItem as ComboBoxItem)?.Tag as string;
            return tag switch
            {
                "scalping" => AnalysisStrategy.Scalping,
                "investing" => AnalysisStrategy.Investing,
                _ => AnalysisStrategy.Swing
            };
        }

        private void SelectStrategyInUi(AnalysisStrategy strategy)
        {
            var tag = strategy switch
            {
                AnalysisStrategy.Scalping => "scalping",
                AnalysisStrategy.Investing => "investing",
                _ => "swing"
            };

            for (var i = 0; i < StrategyComboBox.Items.Count; i++)
            {
                if (StrategyComboBox.Items[i] is ComboBoxItem item
                    && string.Equals(item.Tag as string, tag, StringComparison.OrdinalIgnoreCase))
                {
                    StrategyComboBox.SelectedIndex = i;
                    return;
                }
            }

            StrategyComboBox.SelectedIndex = 1;
        }

        private string GetSelectedProviderId()
        {
            // Text typed into the dropdown wins over the previous selection. A name that matches
            // a saved provider or a "Rename: old" entry resolves to that provider's id.
            var typed = ProviderComboBox.Text.Trim();
            if (typed.Length > 0)
            {
                return AiProviderCatalog.Resolve(typed).Id;
            }

            return (ProviderComboBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "custom";
        }

        /// <summary>
        /// Loads a provider's stored endpoint, key, and model into the AI settings fields.
        /// Custom (and any provider without an endpoint) clears the fields; a saved provider
        /// restores all four values. When <paramref name="forceRefresh"/> is set the model list
        /// is fetched live from the endpoint.
        /// </summary>
        private async Task ApplyProviderAsync(
            AiProviderDefinition provider,
            bool forceRefresh,
            string preserveModel)
        {
            _loadingAiFields = true;
            try
            {
                ApiBaseUrlTextBox.Text = provider.ApiBaseUrl;
                ApiKeyBox.Password = provider.ApiKey;
                ApiKeyTextBox.Text = provider.ApiKey;
                ShowApiKeyCheck.IsChecked = false;
                ApiKeyTextBox.Visibility = Visibility.Collapsed;
                ApiKeyBox.Visibility = Visibility.Visible;

                _settings.ProviderId = provider.Id;
                _settings.ApiBaseUrl = provider.ApiBaseUrl;
                _settings.ApiKey = provider.ApiKey;
                _settings.RequestJsonMode = provider.RequestJsonMode;
            }
            finally
            {
                _loadingAiFields = false;
            }

            var model = preserveModel.Trim().Length > 0 ? preserveModel.Trim() : provider.PreferredModel;

            if (forceRefresh && !string.IsNullOrWhiteSpace(provider.ApiBaseUrl))
            {
                ShowModelStatus("Loading models…");
                var catalog = await _providerService.GetCustomVisionModelsAsync(
                    provider.ApiBaseUrl, provider.ApiKey, forceRefresh: true);

                // Real exit while the models loaded: leave the closing window
                // (and its fields) untouched.
                if (_closed) return;

                var models = catalog.Models.ToList();
                if (model.Length > 0
                    && !models.Any(m => m.Equals(model, StringComparison.OrdinalIgnoreCase)))
                {
                    models.Insert(0, model);
                }

                ModelComboBox.ItemsSource = models;
                ModelComboBox.Text = model.Length > 0 ? model : models.FirstOrDefault() ?? string.Empty;
                ShowModelStatus(catalog.Message);
            }
            else
            {
                ModelComboBox.ItemsSource = model.Length > 0 ? new[] { model } : Array.Empty<string>();
                ModelComboBox.Text = model;
                ShowModelStatus(DefaultModelHint(provider));
            }

            _settings.Model = ModelComboBox.Text.Trim();

            CaptureAiSettingsSnapshot();
        }



        private void LoadAiIntoPanel()
        {
            if (!_aiComboEditorsHooked) HookAiComboBoxEditors();
        }

        /// <summary>
        /// Shows the provider's default model hint (for example "Gemini preset. Paste key,
        /// press Refresh.") by default; actionable model-load messages replace it.
        /// </summary>
        private void ShowModelStatus(string? message, bool forceShow = false)
        {
            var text = message?.Trim() ?? string.Empty;
            SetTextBrush(ModelStatusText, "MutedBrush");

            if (!forceShow && (text.Length == 0 || text.StartsWith("Loaded ", StringComparison.OrdinalIgnoreCase)))
            {
                ModelStatusText.Text = DefaultModelHint();
                return;
            }

            ModelStatusText.Text = text.Length == 0 ? DefaultModelHint() : text;
        }

        // Display names of the prefilled presets in AiProviderCatalog (the catalog keeps its
        // BuiltIn list private, so the panel mirrors the names here to tell a preset apart
        // from Custom and from saved/typed custom providers).
        private static readonly HashSet<string> BuiltInProviderNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "Anthropic", "Baseten", "Cerebras", "Cloudflare", "DeepSeek", "Fireworks AI",
            "Gemini", "Groq", "Mistral AI", "Modal", "Nvidia", "OpenAI", "OpenCode",
            "OpenRouter", "SiliconFlow", "Together AI", "Tokenharbor", "Z.ai"
        };

        /// <summary>
        /// The hint shown under the Model field whenever no live status replaces it.
        /// Built-in presets name themselves; Custom and typed/custom names share one hint.
        /// </summary>
        private string DefaultModelHint() => DefaultModelHint(GetDisplayedProvider());

        private string DefaultModelHint(AiProviderDefinition provider)
        {
            if (provider.Id.Equals("custom", StringComparison.OrdinalIgnoreCase)
                || !BuiltInProviderNames.Contains(provider.DisplayName))
            {
                return "Press Refresh for models, or type one.";
            }

            return $"{provider.DisplayName} preset. Paste key, press Refresh.";
        }

        private AiProviderDefinition GetDisplayedProvider()
        {
            var typed = ProviderComboBox.Text.Trim();
            return typed.Length > 0
                ? AiProviderCatalog.Resolve(typed)
                : AiProviderCatalog.Get((ProviderComboBox.SelectedItem as ComboBoxItem)?.Tag as string);
        }

        private void SetBusy(bool busy)
        {
            _isBusy = busy;
            // A run happens in the background, so keep the normal pointer and leave history
            // browsing usable instead of showing a wait cursor over the whole window.
            Cursor = System.Windows.Input.Cursors.Arrow;

            // Auto mode locks inputs for its whole lifetime, not just while an analysis is running.
            var autoOn = _autoTimer.IsEnabled;
            var lockInputs = busy || autoOn;

            MarketIndexPickerButton.IsEnabled = !lockInputs;
            if (lockInputs)
            {
                MarketIndexMenu.IsOpen = false;
            }
            StrategyComboBox.IsEnabled = !lockInputs;
            UpdateAutoModeButton();
            EntryAlertPercentSlider.IsEnabled = !lockInputs;
            AutoStartCheckBox.IsEnabled = !lockInputs;
            StartMinimizedCheckBox.IsEnabled = !lockInputs;
            MinimizeToTrayCheckBox.IsEnabled = !lockInputs;
            CloseToTrayCheckBox.IsEnabled = !lockInputs;
            AlwaysOnTopCheck.IsEnabled = !lockInputs;
            RefreshIntervalTextBox.IsEnabled = !lockInputs;
            ProviderComboBox.IsEnabled = !lockInputs;
            ModelComboBox.IsEnabled = !lockInputs;
            RefreshModelsButton.IsEnabled = !lockInputs;
            ApiBaseUrlTextBox.IsEnabled = !lockInputs;
            ApiKeyBox.IsEnabled = !lockInputs;
            ApiKeyTextBox.IsEnabled = !lockInputs;
            ShowApiKeyCheck.IsEnabled = !lockInputs;
            UpdateAiSettingsButtonsState();
            // Scrolling stays available so locked content can still be viewed.
            AnalysisContentGrid.IsEnabled = true;
        }

        /// <summary>
        /// Active look for toggle icon buttons (auto mode, newsfeed, menu, important):
        /// the glyph never changes - an active button's whole face is highlighted
        /// (bright gray fill, white border, nudged down 1px), clearly lighter than the
        /// hover and pressed shades in BaseButtonStyle. The state travels on the
        /// attached ToggleButtonState.IsActive property so the style trigger can still
        /// show the disabled appearance when a toggled button is unavailable.
        /// </summary>
        private static void SetToggleButtonPressed(Button button, bool pressed)
        {
            ToggleButtonState.SetIsActive(button, pressed);

            if (button.RenderTransform is not TranslateTransform transform)
            {
                transform = new TranslateTransform();
                button.RenderTransform = transform;
            }
            transform.Y = pressed ? 1 : 0;
        }

        private void StartAutoUi()
        {
            // Auto mode is active: the toggle highlight, label, green dot and
            // stop tooltip all show it (pressing the button again stops it).
            UpdateAutoModeButton();
        }

        private void StopAuto()
        {
            _autoTimer.Stop();
            _countdownTimer.Stop();
            _nextRunAt = null;
            _autoRunNowRequested = false;
            _forceAutoCapture = false;


            SetBusy(_isBusy);
            UpdateScheduleUi();
            UpdateAutoModeButton();
            SetStatus("Auto mode stopped.");
        }

        private void UpdateScheduleUi()
        {
            UpdateAutoModeButton();
            UpdateCountdownText();
        }

        /// <summary>
        /// Keeps the Auto button's label, active dot, toggle highlight, enabled
        /// state and tooltip in sync with the auto timer and the busy flag.
        /// </summary>
        private void UpdateAutoModeButton()
        {
            var autoOn = _autoTimer.IsEnabled;
            AutoModeText.Text = autoOn ? "Auto: On" : "Auto: Off";
            AutoModeDot.Visibility = Visibility.Visible;
            AutoModeDot.SetResourceReference(
                System.Windows.Shapes.Shape.FillProperty, autoOn ? "SuccessBrush" : "DangerBrush");
            SetToggleButtonPressed(AutoModeButton, pressed: autoOn);
            AutoModeButton.IsEnabled = autoOn || !_isBusy;
            AutoModeButton.ToolTip = autoOn
                ? "Stop auto mode"
                : _isBusy
                    ? "Auto mode is unavailable while an analysis is running"
                    : "Start auto mode";
        }

        private void UpdateCountdownText()
        {
            // While an analysis is running only the AI timeout countdown is shown;
            // the next-analysis countdown resumes once the run finishes.
            if (_isBusy)
            {
                NextRunText.Visibility = Visibility.Collapsed;
                return;
            }

            NextRunText.Visibility = Visibility.Visible;

            if (!_autoTimer.IsEnabled)
            {
                NextRunText.Text = "Next run: -";
                SetTextBrush(NextRunText, "MutedBrush");
                return;
            }

            SetTextBrush(NextRunText, "TextBrush");

            // Outside market hours the next analysis waits for the next open, so show that
            // countdown instead of the interval that is currently armed.
            if (!MarketTimeService.IsMarketOpen(_selectedIndex))
            {
                var nextOpenUtc = MarketTimeService.GetNextMarketOpenUtc(_selectedIndex, DateTime.UtcNow);
                if (!nextOpenUtc.HasValue)
                {
                    NextRunText.Text = "Next analysis: market hours unavailable";
                    return;
                }

                var openLocal = MarketTimeService.ToMarketLocalTime(_selectedIndex, nextOpenUtc.Value);
                var wait = nextOpenUtc.Value - DateTime.UtcNow;
                NextRunText.Text =
                    $"Next analysis when market opens in {FormatCountdown(wait)} "
                    + $"({openLocal:HH:mm} {_selectedIndex.TimeZoneAbbreviation})";
                return;
            }

            if (!_nextRunAt.HasValue)
            {
                NextRunText.Text = "Next analysis: pending";
                return;
            }

            var seconds = Math.Ceiling((_nextRunAt.Value - DateTime.Now).TotalSeconds);
            NextRunText.Text = seconds <= 0
                ? "Next analysis: now"
                : $"Next analysis in {seconds:0}s";
        }

        private static string FormatCountdown(TimeSpan remaining)
        {
            if (remaining < TimeSpan.Zero) remaining = TimeSpan.Zero;

            var hours = (int)remaining.TotalHours;
            if (hours > 0)
            {
                return $"{hours}h {remaining.Minutes:00}m {remaining.Seconds:00}s";
            }

            return remaining.Minutes > 0
                ? $"{remaining.Minutes}m {remaining.Seconds:00}s"
                : $"{remaining.Seconds}s";
        }

        private static void SetTextBrush(TextBlock target, string resourceKey) =>
            target.SetResourceReference(TextBlock.ForegroundProperty, resourceKey);

        private void SetStatus(string message, bool isError = false)
        {
            StatusText.Text = message;
            SetTextBrush(StatusText, isError ? "DangerBrush" : "MutedBrush");
        }

        private void UpdatePreview(byte[] png)
        {
            _lastImageBytes = png;
            PreviewImage.Source = CreateBitmapImage(png, PreviewDecodePixelWidth);
            PreviewPlaceholder.Visibility = Visibility.Collapsed;
            ResetChartZoom();
        }

        private void UpdateCapturedBadge(AnalysisHistoryEntry entry)
        {
            CapturedBadgeText.Text = BuildCapturedBadgeText(entry.Source, entry.Timestamp, DateTime.Now);
            CapturedBadgePanel.Visibility = Visibility.Visible;
        }

        internal static string BuildCapturedBadgeText(string? source, DateTime timestamp, DateTime now)
        {
            var label = string.IsNullOrWhiteSpace(source) ? "unknown source" : source.Trim();
            return $"Analyzed: {label} \u00B7 {FormatRelativeTime(timestamp, now)}";
        }

        internal static string FormatRelativeTime(DateTime timestamp, DateTime now)
        {
            var elapsed = now - timestamp;
            if (elapsed < TimeSpan.Zero) elapsed = TimeSpan.Zero;

            if (elapsed.TotalSeconds < 10) return "just now";
            if (elapsed.TotalMinutes < 1) return $"{(int)elapsed.TotalSeconds}s ago";
            if (elapsed.TotalHours < 1) return $"{(int)elapsed.TotalMinutes}m ago";
            if (elapsed.TotalDays < 1) return $"{(int)elapsed.TotalHours}h ago";
            return $"{(int)elapsed.TotalDays}d ago";
        }

        private static BitmapImage CreateBitmapImage(byte[] png, int? decodePixelWidth)
        {
            using var stream = new MemoryStream(png);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            if (decodePixelWidth.HasValue) image.DecodePixelWidth = decodePixelWidth.Value;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }

        /// <summary>
        /// Called when a run starts. A completed analysis stays on screen (and history browsing
        /// stays available) until the new result arrives, so nothing is cleared here. Only the
        /// first-ever run, when there is nothing to preserve, shows progress placeholders.
        /// </summary>
        private void ShowAnalysisStarted()
        {
            if (_analysisHistory.Count > 0) return;

            PreviewImage.Source = null;
            PreviewPlaceholder.Text = "Rendering chart…";
            PreviewPlaceholder.Visibility = Visibility.Visible;

            RenderSignals(new[] { "Scanning…" }, null);
            ConfidenceText.Text = "confidence n/a";
            TrendText.Text = "Analyzing…";
            SetTextBrush(TrendText, "MutedBrush");
            RenderBullBearSplit(null);
            ReversalText.Text = "Working…";
            SwingTimeframeText.Text = "Reversal TF: -";
            TimeframeText.Text = "Working…";
            SwingHorizonText.Text = "Horizon…";
            PriceText.Text = "Price: -";
            DataQualityText.Text = "Data quality: -";
            SummaryText.Text = "Rendering the chart and waiting for the AI analysis…";
            VerdictRecommendationText.Text = "Waiting for the analysis…";

            RenderPriceLadder(null, "Analyzing…");
            RenderEvidenceAndIndicators(null, "Analyzing…");
            RenderNewsContext(null, "…");

            ReversalBadge.SetResourceReference(Border.BackgroundProperty, "NeutralPillBrush");
        }

        private void ResetVerdict()
        {
            RenderSignals(Array.Empty<string>(), null);
            ConfidenceText.Text = "confidence n/a";
            TrendText.Text = "No analysis yet";
            SetTextBrush(TrendText, "TextBrush");
            RenderBullBearSplit(null);
            ReversalText.Text = "-";
            SwingTimeframeText.Text = "Reversal TF: -";
            TimeframeText.Text = "Chart TF: -";
            SwingHorizonText.Text = "Horizon: -";
            PriceText.Text = "Price: -";
            DataQualityText.Text = "Data quality: -";
            SummaryText.Text = "Toggle Auto to begin.";
            VerdictRecommendationText.Text = "-";
            CapturedTimeframesText.Text = string.Empty;
            CapturedBadgeText.Text = string.Empty;
            CapturedBadgePanel.Visibility = Visibility.Collapsed;

            RenderPriceLadder(null);
            RenderEvidenceAndIndicators(null);
            RenderNewsContext(null);
            ResetChartZoom();

            ReversalBadge.SetResourceReference(Border.BackgroundProperty, "NeutralPillBrush");
        }

        private void DisplayResult(AnalysisResult result)
        {
            RenderSignals(result.PossibleSignals, result.SignalBias);

            ConfidenceText.Text = string.IsNullOrWhiteSpace(result.TrendConfidence)
                ? "confidence n/a"
                : $"confidence {result.TrendConfidence.Trim()}";

            TrendText.Text = result.TrendNormalized;
            SetTextBrush(TrendText, result.TrendNormalized switch
            {
                "Bullish" => "SuccessBrush",
                "Bearish" => "DangerBrush",
                "Sideways" => "MutedBrush",
                _ => "TextBrush"
            });
            RenderBullBearSplit(result);

            var reversalTf = new[] { result.DecisionTimeframe, result.ReversalTimeframe }
                .FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim() ?? "-";
            SwingTimeframeText.Text = $"Reversal TF: {reversalTf}";

            ReversalText.Text = result.ReversalNormalized;
            TimeframeText.Text = string.IsNullOrWhiteSpace(result.Timeframe)
                ? "Chart TF: -"
                : $"Chart TF: {result.Timeframe}";
            SwingHorizonText.Text = string.IsNullOrWhiteSpace(result.SwingHorizon)
                ? "Horizon: -"
                : $"Horizon: {result.SwingHorizon}";
            PriceText.Text = result.CurrentPrice.HasValue
                ? $"Price: {result.CurrentPrice.Value:0.##}"
                : "Price: -";
            DataQualityText.Text = string.IsNullOrWhiteSpace(result.DataQuality)
                ? "Data quality: -"
                : $"Data quality: {result.DataQuality.Trim()}";

            if (!string.IsNullOrWhiteSpace(result.ReversalProbability))
            {
                ReversalText.Text += $" ({result.ReversalProbability})";
            }

            ReversalBadge.SetResourceReference(Border.BackgroundProperty, result.ReversalNormalized switch
            {
                "Bullish reversal" => "SuccessPillBrush",
                "Bearish reversal" => "ErrorPillBrush",
                _ => "NeutralPillBrush"
            });

            SummaryText.Text = string.IsNullOrWhiteSpace(result.Rationale)
                ? "No AI executive insight returned."
                : result.Rationale.Trim();
            VerdictRecommendationText.Text = string.IsNullOrWhiteSpace(result.Recommendation)
                ? "No recommendation returned."
                : result.Recommendation.Trim();

            RenderPriceLadder(result);
            RenderEvidenceAndIndicators(result);
            RenderNewsContext(result);

            CapturedTimeframesText.Text = string.Join(
                " / ",
                result.VisibleTimeframes
                    .Where(timeframe => !string.IsNullOrWhiteSpace(timeframe))
                    .Select(timeframe => timeframe.Trim()));
            ResetChartZoom();
        }

        /// <summary>
        /// Renders the verdict bull/bear labels and the two-segment bar from the shared
        /// dashboard factory. Without usable evidence the labels show "-" and the bar falls
        /// back to two equal neutral-grey segments instead of inventing percentages.
        /// </summary>
        private void RenderBullBearSplit(AnalysisResult? result)
        {
            var split = result is null ? null : AnalysisDashboardFactory.GetBullBearSplit(result);
            if (split is null)
            {
                BullPercentText.Text = "Bull -";
                BearPercentText.Text = "Bear -";
                BullBarColumn.Width = new GridLength(1, GridUnitType.Star);
                BearBarColumn.Width = new GridLength(1, GridUnitType.Star);
                BullBarSegment.SetResourceReference(Border.BackgroundProperty, "LabelBrush");
                BearBarSegment.SetResourceReference(Border.BackgroundProperty, "LabelBrush");
                return;
            }

            var (bull, bear) = split.Value;
            BullPercentText.Text = $"Bull {bull.ToString("0.#", CultureInfo.InvariantCulture)}%";
            BearPercentText.Text = $"Bear {bear.ToString("0.#", CultureInfo.InvariantCulture)}%";
            BullBarColumn.Width = new GridLength((double)Math.Max(bull, 0m), GridUnitType.Star);
            BearBarColumn.Width = new GridLength((double)Math.Max(bear, 0m), GridUnitType.Star);
            BullBarSegment.SetResourceReference(Border.BackgroundProperty, "SuccessBrush");
            BearBarSegment.SetResourceReference(Border.BackgroundProperty, "DangerBrush");
        }

        /// <summary>
        /// Renders the price-ladder card from the shared dashboard factory: the current-price
        /// row centered between the nearest levels above and below, already sorted descending.
        /// Without any rows the card shows one neutral placeholder line instead of inventing
        /// levels.
        /// </summary>
        private void RenderPriceLadder(AnalysisResult? result, string? emptyText = null)
        {
            IReadOnlyList<PriceLadderDisplayItem> items = result is null
                ? Array.Empty<PriceLadderDisplayItem>()
                : AnalysisDashboardFactory.BuildPriceLadder(result);
            PriceLadderList.ItemsSource = items;
            PriceLadderEmptyText.Text = emptyText ?? "None returned.";
            PriceLadderEmptyText.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>
        /// Renders the evidence bullets and indicator chips from the result's string lists.
        /// Each empty list gets one neutral "None returned." row.
        /// </summary>
        private void RenderEvidenceAndIndicators(AnalysisResult? result, string? emptyText = null)
        {
            var evidence = CleanList(result?.Evidence);

            EvidenceList.ItemsSource = evidence;

            var placeholder = emptyText ?? "None returned.";
            EvidenceEmptyText.Text = placeholder;
            EvidenceEmptyText.Visibility = evidence.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private static List<string> CleanList(List<string>? values)
        {
            return (values ?? new List<string>())
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Select(value => value.Trim())
                .ToList();
        }

        /// <summary>
        /// Renders the News Context card. A structured headline is shown in bold with its
        /// summary (or the legacy NewsContext text when the summary is blank) and a
        /// "Source · Age" metadata line only from supplied values. Without a structured
        /// headline the legacy NewsContext is shown alone; when both are empty the card says
        /// so instead of fabricating a story.
        /// </summary>
        private void RenderNewsContext(AnalysisResult? result, string? emptyText = null)
        {
            var highlight = result?.NewsHighlight;
            var headline = highlight?.Headline?.Trim() ?? string.Empty;
            var legacy = result?.NewsContext?.Trim() ?? string.Empty;

            if (headline.Length > 0)
            {
                NewsHeadlineText.Text = headline;
                NewsHeadlineText.Visibility = Visibility.Visible;

                var summary = highlight?.Summary?.Trim() ?? string.Empty;
                var body = summary.Length > 0 ? summary : legacy;
                NewsSummaryText.Text = body;
                NewsSummaryText.Visibility = body.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

                var meta = BuildNewsMetadata(highlight?.Source, highlight?.Age);
                NewsMetaText.Text = meta;
                NewsMetaText.Visibility = meta.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

                NewsLegacyText.Text = string.Empty;
                NewsLegacyText.Visibility = Visibility.Collapsed;
                NewsContextEmptyText.Text = "No news context returned.";
                NewsContextEmptyText.Visibility = Visibility.Collapsed;
                return;
            }

            NewsHeadlineText.Text = string.Empty;
            NewsHeadlineText.Visibility = Visibility.Collapsed;
            NewsSummaryText.Text = string.Empty;
            NewsSummaryText.Visibility = Visibility.Collapsed;
            NewsMetaText.Text = string.Empty;
            NewsMetaText.Visibility = Visibility.Collapsed;

            if (legacy.Length > 0)
            {
                NewsLegacyText.Text = legacy;
                NewsLegacyText.Visibility = Visibility.Visible;
                NewsContextEmptyText.Text = "No news context returned.";
                NewsContextEmptyText.Visibility = Visibility.Collapsed;
                return;
            }

            NewsLegacyText.Text = string.Empty;
            NewsLegacyText.Visibility = Visibility.Collapsed;
            NewsContextEmptyText.Text = emptyText ?? "No news context returned.";
            NewsContextEmptyText.Visibility = Visibility.Visible;
        }

        /// <summary>Joins the supplied source and age with the display separator; never invents either.</summary>
        private static string BuildNewsMetadata(string? source, string? age)
        {
            var parts = new[] { source?.Trim(), age?.Trim() }
                .Where(part => !string.IsNullOrWhiteSpace(part))
                .ToArray();
            return parts.Length == 0 ? string.Empty : string.Join(" · ", parts);
        }

        /// <summary>
        /// The legacy prediction scenarios used by the report and entry alert: taken from the
        /// AI's predictions list, fraction probabilities (0.55) are scaled to percent, and
        /// scenarios at or below the 10% visibility floor are dropped so anything built from
        /// this list matches what the legacy prediction section showed. The scenarios are
        /// projected into local copies: scaling the stored scenario in place used to mutate
        /// the AnalysisResult kept in history, so the stored probabilities no longer matched
        /// what the AI actually returned.
        /// </summary>
        private static List<PredictionScenario> GetDisplayablePredictionScenarios(AnalysisResult result)
        {
            var scenarios = (result.Predictions ?? new List<PredictionScenario>())
                .Where(scenario => scenario.Probability is > 0m)
                .Select(scenario => new PredictionScenario
                {
                    Label = scenario.Label,
                    Probability = scenario.Probability,
                    Target1 = scenario.Target1,
                    Target1Probability = scenario.Target1Probability,
                    Target1Reason = scenario.Target1Reason,
                    Target2 = scenario.Target2,
                    Target2Probability = scenario.Target2Probability,
                    Target2Reason = scenario.Target2Reason
                })
                .ToList();

            // Some models return fractions (0.55) instead of percent (55); the
            // copies above make it safe to scale in place.
            if (scenarios.Count > 0 && scenarios.All(scenario => scenario.Probability is <= 1m))
            {
                foreach (var scenario in scenarios) scenario.Probability *= 100m;
            }

            return scenarios
                .Where(scenario => scenario.Probability is > 10m)
                .ToList();
        }

        /// <summary>
        /// Column side for a scenario label: bulls belong on the left, bears on the right, and
        /// anything unrecognised sits in between.
        /// </summary>
        private static int ScenarioSide(string label)
        {
            var lower = label.ToLowerInvariant();
            if (lower.Contains("bull")) return 0;
            if (lower.Contains("bear")) return 2;
            return 1;
        }

        private static string CleanTargetReason(string? reason)
        {
            var value = reason?.Trim() ?? string.Empty;
            if (value.Length == 0 || !IsReadableTarget(value)) return string.Empty;
            return value.TrimEnd('.', ' ', ',');
        }

        private static string NormalizePredictionLabel(string? label)
        {
            var value = label?.Trim() ?? string.Empty;
            var lower = value.ToLowerInvariant();

            var isBull = lower.Contains("bull") || lower.Contains("long");
            var isBear = lower.Contains("bear") || lower.Contains("short");
            var isReversal = lower.Contains("revers");
            var isContinuation = lower.Contains("continu");

            if (isBull)
            {
                return isReversal ? "REVERSAL BULL"
                    : isContinuation ? "CONTINUATION BULL"
                    : "BULL";
            }

            if (isBear)
            {
                return isReversal ? "REVERSAL BEAR"
                    : isContinuation ? "CONTINUATION BEAR"
                    : "BEAR";
            }

            return value.Length > 0 ? value.ToUpperInvariant() : "PREDICTION";
        }

        /// <summary>
        /// Returns the bare target price, stripping any percentage the model appended in the
        /// target text itself, or an empty string when the target is unreadable.
        /// </summary>
        private static string FormatTargetPrice(string? target)
        {
            if (!IsReadableTarget(target)) return string.Empty;

            return Regex.Replace(
                target!.Trim(),
                @"\s*\(?\s*[-+]?\d+(?:\.\d+)?\s*%\s*\)?\s*$",
                string.Empty).Trim();
        }

        private static bool IsReadableTarget(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;

            var trimmed = value.Trim();
            return !trimmed.Equals("not readable", StringComparison.OrdinalIgnoreCase)
                   && !trimmed.Equals("-", StringComparison.Ordinal);
        }

        private void CheckEntryAlert(AnalysisResult result)
        {
            var threshold = GetSelectedEntryAlertPercent();
            if (threshold <= 0) return;

            var hits = GetPredictionTargetProbabilities(result)
                .Where(hit => hit.Probability >= threshold)
                .OrderByDescending(hit => hit.Probability)
                .ToList();
            if (hits.Count == 0) return;
            if ((DateTime.Now - _lastEntryAlertAt).TotalSeconds < 60) return;

            _lastEntryAlertAt = DateTime.Now;

            var best = hits[0];
            var extra = hits.Count > 1 ? $" (+{hits.Count - 1} more)" : string.Empty;
            var alertText =
                $"{best.Side} target at {best.Probability:0.#}% probability (alert {threshold}%+){extra}";
            var hiddenOrMinimized = !IsVisible || WindowState == WindowState.Minimized;

            // When the window is minimized or hidden in the tray the taskbar flash alone
            // cannot be seen (a tray-hidden window has no taskbar button), so surface a
            // tray toast instead. While minimized to the taskbar, do both.
            if (hiddenOrMinimized)
            {
                CurrentTray?.ShowBalloon($"{AppInfo.AppName} - Entry alert", alertText);
            }
            if (IsVisible)
            {
                AlertAppWindow();
            }

            SetStatus(
                alertText
                + (hiddenOrMinimized ? " - alert sent to the tray." : " - ChartAnalysis highlighted in the taskbar."));
        }

        /// <summary>
        /// Every target probability shown in the prediction panel, labelled Bull or Bear. Uses the
        /// same scenario list, fraction normalization and visibility floor as the panel so the
        /// alert fires only for targets the user actually sees.
        /// </summary>
        private static IEnumerable<(string Side, decimal Probability)> GetPredictionTargetProbabilities(
            AnalysisResult result)
        {
            foreach (var scenario in GetDisplayablePredictionScenarios(result))
            {
                var side = ScenarioSide(NormalizePredictionLabel(scenario.Label)) switch
                {
                    0 => "Bull",
                    2 => "Bear",
                    _ => "Prediction"
                };

                if (scenario.Target1Probability is { } target1)
                    yield return (side, Math.Clamp(target1, 0m, 100m));
                if (scenario.Target2Probability is { } target2)
                    yield return (side, Math.Clamp(target2, 0m, 100m));
            }
        }

        private void AlertAppWindow()
        {
            var handle = new WindowInteropHelper(this).Handle;
            if (handle == IntPtr.Zero) return;

            // Flash only the taskbar button: no restore, no maximize, no foreground switch.
            var info = new NativeMethods.FlashWindowInfo
            {
                cbSize = (uint)Marshal.SizeOf<NativeMethods.FlashWindowInfo>(),
                hwnd = handle,
                dwFlags = NativeMethods.FlashwTray | NativeMethods.FlashwTimer,
                uCount = 10,
                dwTimeout = 200
            };
            NativeMethods.FlashWindowEx(ref info);
        }

        private void RenderSignals(IEnumerable<string>? signals, string? bias)
        {
            SignalBadgesPanel.Children.Clear();

            var items = (signals ?? Array.Empty<string>())
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s.Trim())
                .ToList();

            if (!string.IsNullOrWhiteSpace(bias)
                && !bias.Trim().Equals("None", StringComparison.OrdinalIgnoreCase))
            {
                items.Insert(0, $"Bias: {bias.Trim()}");
            }

            SignalsLabel.Visibility = items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

            foreach (var item in items)
            {
                var colorKey = item.Contains("bear", StringComparison.OrdinalIgnoreCase) ? "DangerBrush"
                             : item.Contains("bull", StringComparison.OrdinalIgnoreCase) ? "SuccessBrush"
                             : "TextBrush";

                var label = new TextBlock
                {
                    Text = item,
                    FontWeight = FontWeights.SemiBold,
                    TextWrapping = TextWrapping.Wrap
                };
                label.SetResourceReference(TextBlock.ForegroundProperty, colorKey);

                var badge = new Border
                {
                    Style = (Style)FindResource("Badge"),
                    Child = label
                };
                badge.SetResourceReference(Border.BackgroundProperty, "BadgeBrush");

                SignalBadgesPanel.Children.Add(badge);
            }
        }

        private static string OrDash(string? value) => string.IsNullOrWhiteSpace(value) ? "-" : value.Trim();

        /// <summary>
        /// Renders one history entry as the plain-text report used by Copy analysis and the
        /// TXT save option: the same fields the verdict and lower cards show, laid out with
        /// section headers, ending on the standing not-financial-advice line. Static like the
        /// other render helpers so it cannot touch UI state - the caller picks the entry.
        /// </summary>
        private static string BuildAnalysisReportText(AnalysisHistoryEntry entry)
        {
            var result = entry.Result;
            var builder = new StringBuilder();

            builder.AppendLine("CHART ANALYSIS REPORT");
            builder.AppendLine($"Analyzed: {entry.Timestamp.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}");
            if (!string.IsNullOrWhiteSpace(entry.Model))
            {
                builder.AppendLine($"Model: {entry.Model}");
            }
            builder.AppendLine();

            // SwingHorizon is the strategy horizon the AI was asked for ("Swing (<1 day)");
            // the strategy itself is not stored per entry, and the horizon carries it.
            AppendReportSection(builder, "STRATEGY / HORIZON", OrDash(result.SwingHorizon));

            AppendReportSection(builder, "TREND",
                string.IsNullOrWhiteSpace(result.TrendConfidence)
                    ? result.TrendNormalized
                    : $"{result.TrendNormalized} (confidence: {result.TrendConfidence.Trim()})");

            var split = AnalysisDashboardFactory.GetBullBearSplit(result);
            AppendReportSection(builder, "BULL / BEAR SPLIT",
                split.HasValue
                    ? $"Bull {split.Value.Bull.ToString("0.#", CultureInfo.InvariantCulture)}% / "
                      + $"Bear {split.Value.Bear.ToString("0.#", CultureInfo.InvariantCulture)}%"
                    : "(not returned)");

            // Same fallback the verdict badge uses: the decision timeframe drives the call.
            var reversalTf = new[] { result.DecisionTimeframe, result.ReversalTimeframe }
                .FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim() ?? "-";
            var reversal = result.ReversalNormalized;
            if (!string.IsNullOrWhiteSpace(result.ReversalProbability))
            {
                reversal += $" ({result.ReversalProbability.Trim()})";
            }
            AppendReportSection(builder, "REVERSAL SIGNAL", $"{reversal} - assessed on {reversalTf}");

            AppendReportSection(builder, "SIGNAL BIAS", OrDash(result.SignalBias));
            AppendReportList(builder, "OTHER POSSIBLE SIGNALS", result.PossibleSignals, "(none returned)");

            var visibleTimeframes = result.VisibleTimeframes
                .Where(timeframe => !string.IsNullOrWhiteSpace(timeframe))
                .Select(timeframe => timeframe.Trim())
                .ToList();
            AppendReportSection(builder, "TIMEFRAMES",
                visibleTimeframes.Count == 0
                    ? $"Visible: - · Decision: {reversalTf}"
                    : $"Visible: {string.Join(", ", visibleTimeframes)} · Decision: {reversalTf}");

            AppendReportSection(builder, "CURRENT PRICE",
                result.CurrentPrice.HasValue
                    ? result.CurrentPrice.Value.ToString("0.##", CultureInfo.InvariantCulture)
                    : "-");

            AppendReportPriceLadder(builder, result);

            AppendReportList(builder, "INDICATORS", result.Indicators, "(none identified)");
            AppendReportList(builder, "SUPPORT", result.SupportLevels, "(not visible)");
            AppendReportList(builder, "RESISTANCE", result.ResistanceLevels, "(not visible)");

            builder.AppendLine("PREDICTION");
            // Reuse the card pipeline's filtering: >10% only, and fraction-style
            // probabilities scaled up to percent, so the numbers match the screen.
            var scenarios = GetDisplayablePredictionScenarios(result);
            if (scenarios.Count == 0)
            {
                builder.AppendLine("  No major prediction above 10%.");
            }
            else
            {
                foreach (var scenario in scenarios)
                {
                    var probability = Math.Clamp(scenario.Probability ?? 0m, 0m, 100m);
                    builder.AppendLine($"  {NormalizePredictionLabel(scenario.Label)} - {probability:0.#}%");
                    AppendReportTarget(builder, "Target 1", scenario.Target1, scenario.Target1Probability, scenario.Target1Reason);
                    AppendReportTarget(builder, "Target 2", scenario.Target2, scenario.Target2Probability, scenario.Target2Reason);
                }
            }
            builder.AppendLine();

            AppendReportList(builder, "EVIDENCE FROM THE IMAGE", result.Evidence, "(none returned)");
            AppendReportStructuredNews(builder, result);
            AppendReportSection(builder, "NEWS CONTEXT", OrDash(result.NewsContext));
            AppendReportSection(builder, "RATIONALE", OrDash(result.Rationale));
            AppendReportSection(builder, "RECOMMENDATION", OrDash(result.Recommendation));
            AppendReportSection(builder, "RISK NOTE", OrDash(result.RiskNote));

            // The same standing disclaimer the README carries: once a report leaves the
            // app it must not read as financial advice.
            builder.AppendLine();
            builder.AppendLine("This app provides automated chart interpretation, not financial advice. "
                + "Always verify levels and signals yourself.");

            return builder.ToString();
        }

        /// <summary>
        /// The ladder rows exactly as the card shows them: descending price, caption and reach
        /// probability (blank when none was supplied). Without rows the section says so.
        /// </summary>
        private static void AppendReportPriceLadder(StringBuilder builder, AnalysisResult result)
        {
            builder.AppendLine("PRICE LADDER");
            var rows = AnalysisDashboardFactory.BuildPriceLadder(result);
            if (rows.Count == 0)
            {
                builder.AppendLine("  (none returned)");
                builder.AppendLine();
                return;
            }

            foreach (var row in rows)
            {
                var line = $"  {row.PriceText}  {row.LabelText}";
                if (!string.IsNullOrWhiteSpace(row.ProbabilityText))
                {
                    line += $"  {row.ProbabilityText}";
                }
                builder.AppendLine(line);
            }
            builder.AppendLine();
        }

        /// <summary>
        /// The structured news highlight when a headline was supplied, with its summary or the
        /// legacy NewsContext fallback and the supplied "Source · Age" metadata. Missing
        /// headlines print a neutral placeholder; the legacy NEWS CONTEXT section still follows.
        /// </summary>
        private static void AppendReportStructuredNews(StringBuilder builder, AnalysisResult result)
        {
            builder.AppendLine("NEWS HIGHLIGHT");
            var highlight = result.NewsHighlight;
            var headline = highlight?.Headline?.Trim() ?? string.Empty;
            if (headline.Length == 0)
            {
                builder.AppendLine("  (none returned)");
                builder.AppendLine();
                return;
            }

            builder.AppendLine("  " + headline);
            var meta = BuildNewsMetadata(highlight!.Source, highlight.Age);
            if (meta.Length > 0)
            {
                builder.AppendLine("  " + meta);
            }

            var body = string.IsNullOrWhiteSpace(highlight.Summary)
                ? result.NewsContext?.Trim() ?? string.Empty
                : highlight.Summary.Trim();
            if (body.Length > 0)
            {
                builder.AppendLine("  " + body);
            }
            builder.AppendLine();
        }

        /// <summary>One titled single-value section of the text report.</summary>
        private static void AppendReportSection(StringBuilder builder, string header, string value)
        {
            builder.AppendLine(header);
            builder.AppendLine("  " + value);
            builder.AppendLine();
        }

        /// <summary>One titled bullet-list section of the text report; empty lists get a placeholder line.</summary>
        private static void AppendReportList(StringBuilder builder, string header, List<string> values, string emptyPlaceholder)
        {
            builder.AppendLine(header);
            var wroteAny = false;
            if (values is { Count: > 0 })
            {
                foreach (var value in values)
                {
                    if (string.IsNullOrWhiteSpace(value)) continue;
                    builder.AppendLine("  - " + value.Trim());
                    wroteAny = true;
                }
            }
            if (!wroteAny)
            {
                builder.AppendLine("  " + emptyPlaceholder);
            }
            builder.AppendLine();
        }

        /// <summary>One scenario target line: price, reach probability and the chart feature it is based on.</summary>
        private static void AppendReportTarget(
            StringBuilder builder, string name, string? target, decimal? probability, string? reason)
        {
            // Unreadable targets are skipped exactly like the prediction cards do.
            var price = FormatTargetPrice(target);
            if (price.Length == 0) return;

            var line = $"    {name}: {price}";
            if (probability.HasValue)
            {
                line += $" - {probability.Value:0.#}% probability";
            }

            var cleanReason = CleanTargetReason(reason);
            if (cleanReason.Length > 0)
            {
                line += $" - {cleanReason}";
            }

            builder.AppendLine(line);
        }

        /// <summary>One stored AI analysis: the parsed result shown on screen, its prompt, raw response body and screenshots.</summary>
        private sealed class AnalysisHistoryEntry
        {
            public AnalysisResult Result { get; init; } = null!;
            public string Prompt { get; init; } = string.Empty;
            public string RawResponse { get; init; } = string.Empty;
            /// <summary>Full-resolution PNG bytes, kept in RAM for the session only (never written to disk).</summary>
            public byte[]? ChartPng { get; init; }
            public long ChartPngLength { get; init; }
            /// <summary>Where the analyzed chart came from (loaded image label).</summary>
            public string Source { get; init; } = string.Empty;
            public DateTime Timestamp { get; init; }
            public string Model { get; init; } = string.Empty;
            public IndexSnapshot IndexSnapshot { get; init; } = null!;
        }

        /// <summary>The heavyweight sidebar as it looked when an analysis was sent.</summary>
        private sealed class IndexSnapshot
        {
            public string Title { get; init; } = string.Empty;
            public string Subtitle { get; init; } = string.Empty;
            public IReadOnlyList<IndexConstituent> Constituents { get; init; } = Array.Empty<IndexConstituent>();
            public string StatusText { get; init; } = string.Empty;
            public bool StatusIsError { get; init; }
            public bool HasQuotes { get; init; }
            public string MarketContext { get; init; } = string.Empty;
            public double? IndexChangePercent { get; init; }
        }

        private static SolidColorBrush BrushFromHex(string hex)
        {
            lock (BrushCache)
            {
                if (BrushCache.TryGetValue(hex, out var cached)) return cached;

                var color = (Color)ColorConverter.ConvertFromString(hex);
                var brush = new SolidColorBrush(color);
                brush.Freeze();
                BrushCache[hex] = brush;
                return brush;
            }
        }
    }
}
