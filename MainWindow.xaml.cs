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
        private readonly WindowCaptureService _captureService = new();
        private readonly AiAnalysisService _aiService = new();
        private readonly AiProviderService _providerService = new();
        private readonly StockQuoteService _quoteService = new();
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
        private static readonly SolidColorBrush CountdownActiveBrush = BrushFromHex("#E8E8E8");
        private static readonly SolidColorBrush CountdownIdleBrush = BrushFromHex("#888888");
        private static readonly SolidColorBrush MenuItemActiveBrush = BrushFromHex("#2E2E2E");
        private static readonly SolidColorBrush ErrorBrush = BrushFromHex("#FCA5A5");

        private const double MenuSettingsWidth = 760;
        private const double StackedResultsMinWidth = 860;
        private const string AutoModeGlyph = "\uE895";

        private AppSettings _settings;
        private CancellationTokenSource? _analysisCts;
        private CancellationTokenSource? _stockHistoryCts;
        private string? _stockHistoryCode;
        private bool _autoStoppedOnCancel;
        private byte[]? _lastImageBytes;
        private byte[]? _viewerImageBytes;
        private string _viewerImageLabel = "chart";
        private string _lastImageSource = string.Empty;
        private DateTime? _nextRunAt;
        private DateTime? _analysisDeadline;
        private DateTime _lastEntryAlertAt;
        private bool _isBusy;
        private bool _autoRunNowRequested;
        private bool _forceAutoCapture;
        private bool _menuOpen;
        private string? _pinnedMenuSection;
        private string? _visibleMenuSection;
        private bool _hasIndexQuotes;
        private CancellationTokenSource? _quoteCts;
        private CancellationTokenSource? _enumerateWindowsCts;
        private bool _isRefreshingWindows;
        private bool _suppressIndexChange;
        private bool _suppressProviderChange;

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
        private bool? _stackedLayout;

        // In-RAM history of AI prompt/response exchanges; the arrow buttons step through it.
        private const int MaxAnalysisHistory = 100;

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

        // Debounces UpdateNewsfeedLayout during resize drags (see MainWindow_SizeChanged).
        private readonly DispatcherTimer _newsfeedLayoutTimer = new();
        private NewsfeedTrayIconService? _newsfeedTrayIcon;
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
        private bool _newsfeedExitRequested;

        // Last non-minimized window state (the window starts Maximized per
        // MainWindow.xaml), so restoring from minimized/tray returns to it
        // instead of dropping to Normal.
        private WindowState _windowStateBeforeMinimize = WindowState.Maximized;
        private bool _newsfeedOpen;
        private bool _newsfeedImportantOnly;
        private bool _newsfeedPrewarmed;
        private int _newsfeedLayoutLevel = -1;

        // Intended X offsets for the drawer slide (see SetNewsfeedOpen).
        // Reading TranslateTransform.X mid-animation returns an in-between
        // frame - or, after an interrupt, the stale base value - so a
        // mid-flight toggle restarted the slide from the wrong place. The
        // fields hold where each panel is heading (or last came to rest);
        // _newsfeedSlideX is NaN while the drawer is fully collapsed, which
        // means the next open slides the panel in from offscreen.
        private double _resultsSlideX;
        private double _newsfeedSlideX = double.NaN;

        // Inner ScrollViewers of the virtualized lists, found once and reused:
        // the visual-tree walk runs on every refresh and every expired
        // countdown tick, which is not free. Entries are dropped whenever a
        // list's visual tree is rebuilt (Loaded refires on template
        // re-application), because a re-applied template builds a new
        // ScrollViewer instance.
        private readonly Dictionary<ItemsControl, ScrollViewer> _listScrollViewerCache = new();

        public MainWindow()
        {
            InitializeComponent();

            IndexComboBox.ItemsSource = IndexCatalog.All;
            IndexConstituentsList.ItemsSource = _heavyweightItems;

            // Everything else is session-only. The only file is ChartAnalysis.json, which is read when it
            // exists and is created only when the user presses Save in the AI settings section.
            _settings = new AppSettings();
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

            _autoTimer.Tick += AutoTimer_Tick;
            _countdownTimer.Interval = TimeSpan.FromSeconds(1);
            _countdownTimer.Tick += CountdownTimer_Tick;
            _analysisTimeoutTimer.Interval = TimeSpan.FromSeconds(1);
            _analysisTimeoutTimer.Tick += AnalysisTimeoutTimer_Tick;
            // Interval/start are set by ApplyCommonRefreshInterval (General settings).
            _quoteTimer.Tick += QuoteTimer_Tick;
            _newsfeedLayoutTimer.Interval = TimeSpan.FromMilliseconds(120);
            _newsfeedLayoutTimer.Tick += (_, _) => UpdateNewsfeedLayout();
            SizeChanged += MainWindow_SizeChanged;
            Loaded += MainWindow_Loaded;
            Closing += MainWindow_Closing;

            // The 1 Hz coming-up countdown only drives on-screen labels: while
            // the window sits in the tray there is nothing to count down, so
            // park the timer for the whole hidden period (HideToTray/Show both
            // flip IsVisible and run through here).
            IsVisibleChanged += MainWindow_IsVisibleChanged;

            ApplySettingsToUi();

            // Window enumeration walks UI Automation for every browser window/tab, which
            // can block on a busy browser. It runs in the background (see the
            // RefreshWindowsAsync call below) so the window shows immediately; the
            // combo is populated, and any stale parked window restored, once it finishes.

            ResetVerdict();
            UpdateScheduleUi();
            UpdateHistoryNavButtons();
            SetStatus("Ready - select a target window and capture or analyze.");

            // Load all background information right away (news feed, economic calendar
            // and heavyweight quotes) so opening the newsfeed view later is instant.
            _ = RefreshIndexQuotesAsync();
            _ = RefreshNewsfeedAsync(resetScroll: true);
            _ = RefreshWindowsAsync();
        }

        private void MainWindow_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            UpdateResponsiveLayout();
            UpdateDetailsColumns();
            UpdateMenuMaxHeight();

            // Debounced: a resize drag fires SizeChanged continuously, and re-laying
            // the newsfeed columns on every step churned containers while dragging.
            _newsfeedLayoutTimer.Stop();
            _newsfeedLayoutTimer.Start();
        }

        /// <summary>
        /// System Monitor-style title bar: immersive dark mode with a gray (#262626)
        /// caption colour and white caption text, instead of the default Windows chrome.
        /// </summary>
        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            var handle = new WindowInteropHelper(this).Handle;
            NativeMethods.TryApplyDarkGrayTitleBar(handle);
        }

        /// <summary>
        /// Captured images and the AI verdict share a row only when the results area is wide
        /// enough. A narrow results area or a portrait window stacks the verdict under the images.
        /// </summary>
        private void UpdateResponsiveLayout()
        {
            if (PreviewVerdictRow is null) return;

            // The results span the full window width now that the heavyweight sidebar
            // lives in the newsfeed drawer, so derive the width from the window itself.
            var resultsWidth = ActualWidth - 32;
            var stacked = ActualHeight > ActualWidth || resultsWidth < StackedResultsMinWidth;
            if (_stackedLayout == stacked) return;
            _stackedLayout = stacked;

            if (stacked)
            {
                PreviewColumn.Width = new GridLength(1, GridUnitType.Star);
                VerdictColumn.Width = new GridLength(0);

                Grid.SetRow(CapturedImagesPanel, 0);
                Grid.SetColumn(CapturedImagesPanel, 0);
                Grid.SetRow(VerdictPanel, 1);
                Grid.SetColumn(VerdictPanel, 0);

                CapturedImagesPanel.Margin = new Thickness(0, 0, 0, 12);
                VerdictPanel.Margin = new Thickness(0);
                return;
            }

            PreviewColumn.Width = new GridLength(1.2, GridUnitType.Star);
            VerdictColumn.Width = new GridLength(1, GridUnitType.Star);

            Grid.SetRow(CapturedImagesPanel, 0);
            Grid.SetColumn(CapturedImagesPanel, 0);
            Grid.SetRow(VerdictPanel, 0);
            Grid.SetColumn(VerdictPanel, 1);

            CapturedImagesPanel.Margin = new Thickness(0, 0, 6, 0);
            VerdictPanel.Margin = new Thickness(6, 0, 0, 0);
        }

        private void UpdateMenuMaxHeight()
        {
            if (MenuExpandFrame is null) return;

            // Keep the expanded panel inside the window with a little breathing room.
            MenuExpandFrame.MaxHeight = Math.Max(320, ActualHeight - 96);
        }

        private void UpdateDetailsColumns()
        {
            // Border + asymmetric padding use 18px, leaving the uniform grid width.
            var available = AnalysisDetailsPanel.ActualWidth - 18;
            if (available <= 0) return;

            // Each card keeps a 300px minimum plus a 12px trailing gap. Four cards
            // fit in one row on a 1080p screen; use fewer columns when narrow.
            var columns = Math.Clamp((int)Math.Floor(available / 312.0), 1, 4);

            // Four cards never divide evenly into three columns, which leaves a lone
            // card on a second row. Prefer a balanced 2x2 grid in that width band.
            if (columns == 3) columns = 2;

            DetailsGrid.Columns = columns;
        }

        private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            HookAiComboBoxEditors();

            // Background loads were kicked off in the constructor; if they already
            // finished, pre-realize the (hidden) newsfeed panel now that there is a
            // real layout size, so the first open does not hitch on layout.
            PrewarmNewsfeedPanel();

            UpdateResponsiveLayout();
            UpdateDetailsColumns();

            if (TargetWindowCombo.Items.Count > 0 && TargetWindowCombo.SelectedIndex < 0)
            {
                TargetWindowCombo.SelectedIndex = 0;
            }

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
            // Merged Newsfeed behaviour: closing hides to the tray instead of exiting
            // (unless Exit was chosen from the tray menu). The window - and any running
            // auto mode - stays alive behind the tray icon.
            if (!_newsfeedExitRequested && _newsfeedSettings.CloseToTray)
            {
                e.Cancel = true;
                HideToTray();
                return;
            }

            // Past this point the window is really exiting (not hiding to the
            // tray, which returned above and keeps the session): mark it so
            // in-flight async pipelines bail out at their next await instead of
            // touching a closing window or the history being cleared below.
            _closed = true;

            _newsfeedRefreshTimer.Stop();
            _newsfeedCountdownTimer.Stop();
            _newsfeedLayoutTimer.Stop();
            // The next-capture countdown and the AI-timeout countdown have no
            // run left to count down to either.
            _countdownTimer.Stop();
            _analysisTimeoutTimer.Stop();
            _newsfeedTrayIcon?.Dispose();
            _newsfeedTrayIcon = null;

            _quoteCts?.Cancel();
            _quoteTimer.Stop();

            // An in-flight stock-history fetch is cancelled on exit as well; its
            // continuation checks _closed before touching the chart again.
            _stockHistoryCts?.Cancel();

            _enumerateWindowsCts?.Cancel();

            // Never leave a window parked at the desktop edge if the app closes mid-capture or
            // while auto mode is still running.
            WindowCaptureService.EndAutoModeSession();
            WindowCaptureService.RestoreStagedWindows();

            if (_autoTimer.IsEnabled)
            {
                StopAuto();
            }

            // Remember the provider in use so the next start re-selects it.
            PersistActiveProvider();

            // Stop any in-flight analysis so its continuation cannot touch a closing window.
            _analysisCts?.Cancel();

            // Real exit (not close-to-tray, which returned above and keeps the session):
            // drop the in-RAM history with the session; nothing was written to disk.
            // The non-modal viewer must not outlive the history it displays.
            _promptViewerWindow?.Close();
            _analysisHistory.Clear();
            _historyPosition = -1;

            ClearResults(showStatus: false);
        }

        private void MainMenuButton_Click(object sender, RoutedEventArgs e)
        {
            SetMainMenuOpen(!_menuOpen);

            // Open the first menu entry automatically so the menu is usable without hovering.
            if (_menuOpen)
            {
                PinMenuSection("ai");
            }
        }

        private void MainMenuBackdrop_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            SetMainMenuOpen(false);
        }

        private void AiSettingsMenuItem_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
        {
            ShowHoveredMenuSection("ai");
        }

        /// <summary>
        /// Hovering previews a section only while nothing is locked. Once a section is clicked,
        /// moving over the other menu entries leaves the locked panel in place.
        /// </summary>
        private void ShowHoveredMenuSection(string section)
        {
            if (_pinnedMenuSection is not null) return;

            ShowMenuSection(section, animate: true);
        }

        private void AiSettingsMenuItem_Click(object sender, RoutedEventArgs e)
        {
            PinMenuSection("ai");
        }

        private void MainMenuContainer_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
        {
            // A clicked item keeps its panel open; otherwise the panel retracts.
            if (_pinnedMenuSection is not null) return;

            HideMenuSection();
        }

        private void MenuExpandFrame_PreviewMouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            // Interacting with the expanded content pins it open, so controls and popups
            // keep working even when the pointer leaves the menu container.
            if (_visibleMenuSection is not null)
            {
                _pinnedMenuSection = _visibleMenuSection;
            }
        }

        private void PreviewImage_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (sender is not Image image || image.Source is null) return;

            _viewerImageBytes = _lastImageBytes;
            _viewerImageLabel = "chart";

            FullScreenImage.Source = image.Source;
            ViewerStatusText.Text = string.Empty;

            var canExport = _viewerImageBytes is { Length: > 0 };
            CopySnapshotButton.IsEnabled = canExport;
            SaveSnapshotButton.IsEnabled = canExport;

            ImageViewerLayer.Visibility = Visibility.Visible;
            e.Handled = true;
        }

        private void ImageViewerLayer_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            CloseImageViewer();
            e.Handled = true;
        }

        private void CloseImageViewer()
        {
            if (ImageViewerLayer.Visibility != Visibility.Visible) return;
            ImageViewerLayer.Visibility = Visibility.Collapsed;
            FullScreenImage.Source = null;
            _viewerImageBytes = null;
        }

        private void SaveSnapshotButton_Click(object sender, RoutedEventArgs e)
        {
            if (_viewerImageBytes is not { Length: > 0 } bytes) return;

            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Save snapshot",
                Filter = "PNG image (*.png)|*.png",
                DefaultExt = ".png",
                AddExtension = true,
                FileName = $"ChartAnalysis-{_viewerImageLabel}-{DateTime.Now:yyyyMMdd-HHmmss}.png"
            };

            if (dialog.ShowDialog(this) == true)
            {
                try
                {
                    File.WriteAllBytes(dialog.FileName, bytes);
                    ViewerStatusText.Text = "Saved " + Path.GetFileName(dialog.FileName);
                    SetStatus("Snapshot saved to " + dialog.FileName);
                }
                catch (Exception ex)
                {
                    ViewerStatusText.Text = "Could not save the snapshot.";
                    SetStatus("Could not save snapshot: " + ex.Message, true);
                }
            }

            e.Handled = true;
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
        /// Shows the selected history entry on the main screen only: captured images,
        /// AI verdict and analysis details (plus its chart screenshot). The
        /// heavyweight column in the newsfeed view is deliberately not touched - it
        /// always shows the live quotes. An open request/response viewer follows along.
        /// </summary>
        private void ShowHistoryEntryAtPosition()
        {
            UpdateHistoryNavButtons();

            var entry = _analysisHistory[_historyPosition];
            DisplayResult(entry.Result);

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
            CopyAnalysisButton.IsEnabled = hasEntry;
            SaveReportButton.IsEnabled = hasEntry;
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

        private void MainWindow_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Escape && ImageViewerLayer.Visibility == Visibility.Visible)
            {
                CloseImageViewer();
                e.Handled = true;
                return;
            }

            if (e.Key == System.Windows.Input.Key.Escape && _newsfeedOpen)
            {
                SetNewsfeedOpen(false);
                e.Handled = true;
                return;
            }

            if (e.Key == System.Windows.Input.Key.Escape && _menuOpen)
            {
                SetMainMenuOpen(false);
                e.Handled = true;
                return;
            }

            // The stock-chart overlay closes the same way as the viewer and the
            // newsfeed/menu layers, so Escape always dismisses the topmost layer.
            if (e.Key == System.Windows.Input.Key.Escape && StockChartExpandFrame.Visibility == Visibility.Visible)
            {
                HideStockChart(animate: true);
                e.Handled = true;
            }
        }

        private void SetMainMenuOpen(bool open)
        {
            if (_menuOpen == open) return;
            _menuOpen = open;

            SetToggleButtonPressed(MainMenuButton, pressed: open);

            _pinnedMenuSection = null;
            _visibleMenuSection = null;
            UpdateMenuSectionHighlight(null);

            if (open)
            {
                // The menu opens on top of the newsfeed view if it is showing; the
                // newsfeed stays open underneath (no switch back to the main cards).

                UpdateMenuMaxHeight();
                HideStockChart(animate: false);

                MenuExpandFrame.BeginAnimation(FrameworkElement.WidthProperty, null);
                MenuExpandFrame.Width = 0;
                MenuExpandFrame.Visibility = Visibility.Collapsed;
                AiSettingsExpandPanel.Visibility = Visibility.Collapsed;

                MainMenuLayer.Visibility = Visibility.Visible;
                MainMenuBackdrop.Opacity = 0;
                MainMenuItemsPanel.Opacity = 0;

                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                MainMenuBackdrop.BeginAnimation(
                    UIElement.OpacityProperty,
                    new DoubleAnimation(0, 0.35, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease });
                MainMenuItemsPanel.BeginAnimation(
                    UIElement.OpacityProperty,
                    new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease });
                return;
            }

            MainMenuLayer.Visibility = Visibility.Collapsed;

            MainMenuBackdrop.BeginAnimation(UIElement.OpacityProperty, null);
            MainMenuBackdrop.Opacity = 0;
            MainMenuItemsPanel.BeginAnimation(UIElement.OpacityProperty, null);
            MainMenuItemsPanel.Opacity = 1;

            HideStockChart(animate: false);

            MenuExpandFrame.BeginAnimation(FrameworkElement.WidthProperty, null);
            MenuExpandFrame.Width = 0;
            MenuExpandFrame.Visibility = Visibility.Collapsed;
            AiSettingsExpandPanel.Visibility = Visibility.Collapsed;
        }

        private void PinMenuSection(string section)
        {
            if (!_menuOpen) return;

            // Clicking the locked item again releases the lock - and must also
            // clear the visible-section state, drop the highlight and retract
            // the panel, otherwise the menu stays consistent only on the next
            // hover/leave.
            if (string.Equals(_pinnedMenuSection, section, StringComparison.Ordinal))
            {
                _pinnedMenuSection = null;
                _visibleMenuSection = null;
                UpdateMenuSectionHighlight(null);
                HideMenuSection();
                return;
            }

            _pinnedMenuSection = section;
            ShowMenuSection(section, animate: true);
        }

        private double GetMenuExpandWidth()
        {
            // The Settings panel needs room for its two-column form layout.
            return MenuSettingsWidth;
        }

        private void ShowMenuSection(string section, bool animate)
        {
            if (!_menuOpen) return;

            _visibleMenuSection = section;

            AiSettingsExpandPanel.Visibility = section == "ai"
                ? Visibility.Visible
                : Visibility.Collapsed;

            UpdateMenuSectionHighlight(section);

            if (animate)
            {
                AnimateMenuExpansion(true);
            }
            else
            {
                MenuExpandFrame.BeginAnimation(FrameworkElement.WidthProperty, null);
                MenuExpandFrame.Visibility = Visibility.Visible;
                MenuExpandFrame.Width = GetMenuExpandWidth();
            }
        }

        private void HideMenuSection()
        {
            if (MenuExpandFrame.Visibility != Visibility.Visible) return;

            _visibleMenuSection = null;
            UpdateMenuSectionHighlight(null);
            AnimateMenuExpansion(false);
        }

        private void AnimateMenuExpansion(bool expand)
        {
            if (expand && MenuExpandFrame.Visibility != Visibility.Visible)
            {
                MenuExpandFrame.Visibility = Visibility.Visible;
                MenuExpandFrame.Width = 0;
            }

            var from = MenuExpandFrame.ActualWidth;
            var to = expand ? GetMenuExpandWidth() : 0;

            MenuExpandFrame.BeginAnimation(FrameworkElement.WidthProperty, null);
            MenuExpandFrame.Width = from;

            var animation = new DoubleAnimation(
                from,
                to,
                TimeSpan.FromMilliseconds(expand ? 200 : 150))
            {
                EasingFunction = new CubicEase
                {
                    EasingMode = expand ? EasingMode.EaseOut : EasingMode.EaseIn
                }
            };

            if (!expand)
            {
                animation.Completed += (_, _) =>
                {
                    if (_visibleMenuSection is not null) return;

                    MenuExpandFrame.BeginAnimation(FrameworkElement.WidthProperty, null);
                    MenuExpandFrame.Visibility = Visibility.Collapsed;
                    MenuExpandFrame.Width = 0;
                    AiSettingsExpandPanel.Visibility = Visibility.Collapsed;
                };
            }

            MenuExpandFrame.BeginAnimation(FrameworkElement.WidthProperty, animation);
        }

        private void UpdateMenuSectionHighlight(string? section)
        {
            AiSettingsMenuItem.Background = string.Equals(
                section, "ai", StringComparison.Ordinal)
                ? MenuItemActiveBrush
                : Brushes.Transparent;
        }

        // ===== Merged Newsfeed drawer (ported from the standalone Newsfeed app) =====

        private static readonly SolidColorBrush NewsfeedRedBrush = BrushFromHex("#FF5C5C");
        private static readonly SolidColorBrush NewsfeedAmberBrush = BrushFromHex("#F0A22E");
        private static readonly SolidColorBrush NewsfeedGrayBrush = BrushFromHex("#8E8E8E");

        private void InitializeNewsfeed()
        {
            _newsfeedSettings = NewsfeedSettingsService.Load();
            NewsList.ItemsSource = _news;
            CalendarList.ItemsSource = _calendar;
            ApplyNewsfeedImportantFilter();

            // ListViewItem marks MouseLeftButtonUp as handled (selection), so a
            // plain XAML handler on the ListView never sees clicks on items.
            NewsList.AddHandler(UIElement.MouseLeftButtonUpEvent,
                new System.Windows.Input.MouseButtonEventHandler(NewsList_MouseLeftButtonUp), handledEventsToo: true);
            CalendarList.AddHandler(UIElement.MouseLeftButtonUpEvent,
                new System.Windows.Input.MouseButtonEventHandler(CalendarList_MouseLeftButtonUp), handledEventsToo: true);

            _newsfeedTrayIcon = new NewsfeedTrayIconService();
            _newsfeedTrayIcon.OpenRequested += (_, _) => RestoreFromTray();
            _newsfeedTrayIcon.CaptureRequested += (_, _) =>
            {
                // Same path as the Capture & Analyze button; restore the window
                // first when it is sitting in the tray so the capture and its
                // result are visible.
                if (!IsVisible || WindowState == WindowState.Minimized)
                {
                    RestoreFromTray();
                }
                AnalyzeNowButton_Click(this, new RoutedEventArgs());
            };
            _newsfeedTrayIcon.ExitRequested += (_, _) => ExitFromTray();

            _newsfeedRefreshTimer.Tick += async (_, _) => await RefreshNewsfeedAsync();
            _newsfeedCountdownTimer.Interval = TimeSpan.FromSeconds(1);
            _newsfeedCountdownTimer.Tick += NewsfeedCountdownTimer_Tick;
            _newsfeedCountdownTimer.Start();

            StateChanged += MainWindow_StateChanged;

            // Sync the Windows-startup entry with the saved setting (also refreshes
            // the registered exe path if the app was moved/rebuilt).
            NewsfeedStartupService.Apply(_newsfeedSettings.AutoStartOnWindowsStartup);
            ApplyCommonRefreshInterval();
            ApplyNewsfeedSettingsToUi();
            UpdateNewsfeedCounts();
            UpdateNewsfeedComingUp();
        }

        private void NewsfeedButton_Click(object sender, RoutedEventArgs e)
        {
            SetNewsfeedOpen(!_newsfeedOpen);
        }

        /// <summary>
        /// Swaps the results area between the main cards (Captured images / AI verdict /
        /// Analysis details) and the newsfeed view. Opening slides the main cards out to
        /// the left (clipped by the results host) while the newsfeed panel slides in from
        /// the right; closing reverses it - the newsfeed slides back out to the right and
        /// the main cards slide back in from the left.
        /// </summary>
        private void SetNewsfeedOpen(bool open)
        {
            if (_newsfeedOpen == open) return;
            _newsfeedOpen = open;

            // The main status bar shows the newsfeed status while the newsfeed view is open.
            UpdateMainStatusBarVisibility();
            SetToggleButtonPressed(NewsfeedButton, pressed: open);
            if (open) _newsfeedPrewarmed = true;

            var width = ResultsHostGrid.ActualWidth;
            if (width <= 0) width = Math.Max(ActualWidth - 32, 880);

            var resultsTransform = (TranslateTransform)ResultsScrollViewer.RenderTransform;
            var newsTransform = (TranslateTransform)NewsfeedPanel.RenderTransform;
            var easeOut = new CubicEase { EasingMode = EasingMode.EaseOut };
            var easeIn = new CubicEase { EasingMode = EasingMode.EaseIn };

            if (open)
            {
                // Opening the newsfeed view closes the menu (the reverse is not
                // needed: the menu opens on top of the newsfeed view).
                if (_menuOpen) SetMainMenuOpen(false);
                HideStockChart(animate: false);

                NewsfeedLayer.Visibility = Visibility.Visible;
                ResultsScrollViewer.Visibility = Visibility.Visible;
                ResultsScrollViewer.IsHitTestVisible = false;

                // Restart from the intended offsets (the fields), not from
                // TranslateTransform.X: a mid-flight toggle would otherwise
                // read an in-between frame - or a stale base after an
                // interrupt - and jump. A collapsed newsfeed panel (NaN)
                // always enters from offscreen.
                var resultsFrom = _resultsSlideX;
                _resultsSlideX = -width;
                var newsFrom = double.IsNaN(_newsfeedSlideX) ? width : _newsfeedSlideX;
                _newsfeedSlideX = 0;

                // Main cards slide out to the left; newsfeed follows in from the right.
                AnimateSlideX(resultsTransform, resultsFrom, -width, 280, easeIn, () =>
                {
                    if (!_newsfeedOpen) return;
                    _resultsSlideX = -width;
                    ResultsScrollViewer.Visibility = Visibility.Collapsed;

                    // If this open interrupted a close, the close's completion
                    // handler - which restores hit-testing - never ran; heal it
                    // here. The panel is collapsed now, so the flag is inert
                    // until the next close reuses it.
                    ResultsScrollViewer.IsHitTestVisible = true;
                });
                AnimateSlideX(newsTransform, newsFrom, 0, 280, easeOut, () =>
                {
                    if (_newsfeedOpen) _newsfeedSlideX = 0;
                });

                // Opening the newsfeed jumps the calendar to the current time
                // (the next upcoming event), wherever it was left last time.
                _ = Dispatcher.BeginInvoke(() => ScrollCalendarToCurrentTime(), DispatcherPriority.Loaded);
                return;
            }

            // Newsfeed slides back out to the right; main cards return from the left.
            ResultsScrollViewer.Visibility = Visibility.Visible;
            ResultsScrollViewer.IsHitTestVisible = false;

            // Same intended-offset rule for the reverse direction.
            var newsOutFrom = _newsfeedSlideX;
            _newsfeedSlideX = width;
            var resultsHomeFrom = _resultsSlideX;
            _resultsSlideX = 0;

            AnimateSlideX(newsTransform, newsOutFrom, width, 240, easeIn, () =>
            {
                if (_newsfeedOpen) return;

                // Collapsed and resting at home: NaN marks "slide in from
                // offscreen next time".
                _newsfeedSlideX = double.NaN;
                NewsfeedLayer.Visibility = Visibility.Collapsed;
                newsTransform.BeginAnimation(TranslateTransform.XProperty, null);
                newsTransform.X = 0;
                ResultsScrollViewer.IsHitTestVisible = true;
            });
            AnimateSlideX(resultsTransform, resultsHomeFrom, 0, 240, easeOut, () =>
            {
                if (_newsfeedOpen) return;
                _resultsSlideX = 0;
                resultsTransform.BeginAnimation(TranslateTransform.XProperty, null);
                resultsTransform.X = 0;
                ResultsScrollViewer.IsHitTestVisible = true;
            });
        }

        /// <summary>
        /// Rearranges the newsfeed sections for the available width (by results-host width):
        /// full width - Calendar | News Feed | Heavyweights; medium - reordered to
        /// Heavyweights | Calendar | News Feed; narrow - Heavyweights stacked over
        /// Calendar in one column beside a full-height News Feed; smallest - one
        /// section per row (Heavyweights, Calendar, News Feed), no columns.
        /// The grid is the fixed 5x5 definition set declared in XAML: a level only
        /// reassigns column/row definitions and each section's row/column/span.
        /// Nothing is reparented, so ListView containers, scroll positions, selection
        /// and focus survive threshold crossings (the old clear-and-reparent rebuild
        /// destroyed all of those on every crossing).
        /// </summary>
        private void UpdateNewsfeedLayout()
        {
            if (NewsfeedColumnsGrid is null) return;

            var width = ResultsHostGrid.ActualWidth;
            if (width <= 0) return;

            var level = width >= 1380 ? 0 : width >= 1100 ? 1 : width >= 800 ? 2 : 3;
            if (level == _newsfeedLayoutLevel) return;
            _newsfeedLayoutLevel = level;

            var grid = NewsfeedColumnsGrid;

            void SetColumn(int index, double widthValue, double min = 0, double max = double.PositiveInfinity)
            {
                var column = grid.ColumnDefinitions[index];
                column.Width = double.IsInfinity(widthValue)
                    ? new GridLength(1, GridUnitType.Star)
                    : new GridLength(widthValue);
                column.MinWidth = min;
                column.MaxWidth = max;
            }

            void SetRow(int index, double heightValue)
            {
                grid.RowDefinitions[index].Height = double.IsInfinity(heightValue)
                    ? new GridLength(1, GridUnitType.Star)
                    : new GridLength(heightValue);
            }

            void Place(FrameworkElement element, int row, int column, int rowSpan = 1, int columnSpan = 1)
            {
                Grid.SetRow(element, row);
                Grid.SetColumn(element, column);
                Grid.SetRowSpan(element, rowSpan);
                Grid.SetColumnSpan(element, columnSpan);
                element.Visibility = Visibility.Visible;
            }

            void SingleRow()
            {
                SetRow(0, double.PositiveInfinity);
                SetRow(1, 0);
                SetRow(2, 0);
                SetRow(3, 0);
                SetRow(4, 0);
            }

            switch (level)
            {
                case 0:
                    SetColumn(0, 420, 300, 640);
                    SetColumn(1, 8);
                    SetColumn(2, double.PositiveInfinity, 300);
                    SetColumn(3, 8);
                    SetColumn(4, 400, 300, 560);
                    SingleRow();
                    ConfigureSplitter(NewsfeedSplitter1, horizontal: false);
                    ConfigureSplitter(NewsfeedSplitter2, horizontal: false);
                    Place(CalendarBorder, 0, 0);
                    Place(NewsfeedSplitter1, 0, 1);
                    Place(NewsBorder, 0, 2);
                    Place(NewsfeedSplitter2, 0, 3);
                    Place(HeavyweightsBorder, 0, 4);
                    break;

                case 1:
                    SetColumn(0, 360, 300, 520);
                    SetColumn(1, 8);
                    SetColumn(2, 400, 300, 600);
                    SetColumn(3, 8);
                    SetColumn(4, double.PositiveInfinity, 300);
                    SingleRow();
                    ConfigureSplitter(NewsfeedSplitter1, horizontal: false);
                    ConfigureSplitter(NewsfeedSplitter2, horizontal: false);
                    Place(HeavyweightsBorder, 0, 0);
                    Place(NewsfeedSplitter1, 0, 1);
                    Place(CalendarBorder, 0, 2);
                    Place(NewsfeedSplitter2, 0, 3);
                    Place(NewsBorder, 0, 4);
                    break;

                case 2:
                    SetColumn(0, 400, 320, 520);
                    SetColumn(1, 8);
                    SetColumn(2, double.PositiveInfinity, 320);
                    SetColumn(3, 0);
                    SetColumn(4, 0);
                    SetRow(0, double.PositiveInfinity);
                    SetRow(1, 8);
                    SetRow(2, double.PositiveInfinity);
                    SetRow(3, 0);
                    SetRow(4, 0);
                    ConfigureSplitter(NewsfeedSplitter1, horizontal: false);
                    ConfigureSplitter(NewsfeedSplitter2, horizontal: true);
                    Place(HeavyweightsBorder, 0, 0);
                    Place(NewsfeedSplitter2, 1, 0);
                    Place(CalendarBorder, 2, 0);
                    Place(NewsfeedSplitter1, 0, 1, rowSpan: 3);
                    Place(NewsBorder, 0, 2, rowSpan: 3);
                    break;

                default:
                    SetColumn(0, double.PositiveInfinity);
                    SetColumn(1, 0);
                    SetColumn(2, 0);
                    SetColumn(3, 0);
                    SetColumn(4, 0);
                    SetRow(0, double.PositiveInfinity);
                    SetRow(1, 8);
                    SetRow(2, double.PositiveInfinity);
                    SetRow(3, 8);
                    SetRow(4, double.PositiveInfinity);
                    ConfigureSplitter(NewsfeedSplitter1, horizontal: true);
                    ConfigureSplitter(NewsfeedSplitter2, horizontal: true);
                    Place(HeavyweightsBorder, 0, 0);
                    Place(NewsfeedSplitter1, 1, 0);
                    Place(CalendarBorder, 2, 0);
                    Place(NewsfeedSplitter2, 3, 0);
                    Place(NewsBorder, 4, 0);
                    break;
            }
        }

        private static void ConfigureSplitter(GridSplitter splitter, bool horizontal)
        {
            splitter.HorizontalAlignment = HorizontalAlignment.Stretch;
            splitter.VerticalAlignment = VerticalAlignment.Stretch;
            // ResizeDirection stays Auto, which follows the splitter's row/column placement.
            splitter.Cursor = horizontal ? System.Windows.Input.Cursors.SizeNS : System.Windows.Input.Cursors.SizeWE;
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
                if (_closed || _newsfeedOpen || !double.IsNaN(_newsfeedSlideX)) return;

                var panelWidth = ResultsHostGrid.ActualWidth;
                if (panelWidth <= 0) return;

                var transform = (TranslateTransform)NewsfeedPanel.RenderTransform;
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
            NewsfeedStatusText.Visibility = _newsfeedOpen ? Visibility.Visible : Visibility.Collapsed;
            NewsfeedStatusInfoPanel.Visibility = _newsfeedOpen ? Visibility.Visible : Visibility.Collapsed;
            StatusText.Visibility = _newsfeedOpen ? Visibility.Collapsed : Visibility.Visible;
        }

        // ---- Newsfeed toolbar / settings ----

        /// <summary>
        /// The newsfeed header Refresh button reloads all three columns: economic
        /// calendar and news feed (<see cref="RefreshNewsfeedAsync"/>) plus the
        /// heavyweight quote changes (<see cref="RefreshIndexQuotesAsync"/>).
        /// It also resets every column's scroll position: news feed to the top and
        /// the calendar to the next (or most recent past) event inside
        /// <see cref="RefreshNewsfeedAsync"/>, and heavyweights back to the top here
        /// once their refresh has been applied.
        /// </summary>
        private async void NewsfeedRefreshButton_Click(object sender, RoutedEventArgs e)
        {
            var quotesTask = RefreshIndexQuotesAsync();
            await RefreshNewsfeedAsync(resetScroll: true);
            await quotesTask;

            // Real exit while the columns were reloading: no scrolling a
            // closed window's lists.
            if (_closed) return;

            if (_newsfeedOpen)
            {
                GetListScrollViewer(IndexConstituentsList)?.ScrollToTop();
            }
        }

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

        private void ApplyNewsfeedSettingsToUi()
        {
            MinimizeToTrayCheckBox.IsChecked = _newsfeedSettings.MinimizeToTray;
            CloseToTrayCheckBox.IsChecked = _newsfeedSettings.CloseToTray;
            AutoStartCheckBox.IsChecked = _newsfeedSettings.AutoStartOnWindowsStartup;
            RefreshIntervalTextBox.Text = _newsfeedSettings.RefreshIntervalSeconds.ToString();
        }

        private void NewsfeedSettingCheckBox_Click(object sender, RoutedEventArgs e)
        {
            PersistNewsfeedSettingsFromUi();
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
            _newsfeedSettings.MinimizeToTray = MinimizeToTrayCheckBox.IsChecked == true;
            _newsfeedSettings.CloseToTray = CloseToTrayCheckBox.IsChecked == true;
            _newsfeedSettings.AutoStartOnWindowsStartup = AutoStartCheckBox.IsChecked == true;

            var status = "Newsfeed settings saved.";
            try
            {
                NewsfeedSettingsService.Save(_newsfeedSettings);
            }
            catch (Exception ex)
            {
                status = $"Couldn't save newsfeed settings: {ex.Message}";
            }

            if (!NewsfeedStartupService.Apply(_newsfeedSettings.AutoStartOnWindowsStartup))
            {
                status = "Newsfeed settings saved, but the Windows startup entry could not be updated.";
            }

            ApplyCommonRefreshInterval();
            NewsfeedStatusText.Text = status;

            // NewsfeedStatusText is only visible while the newsfeed view is
            // open; mirror the outcome in the main status bar so changing the
            // settings from the ☰ menu is acknowledged when the drawer is
            // closed. (ApplyCommonRefreshInterval above may have written the
            // interval line there first - this is the more specific message.)
            if (!_newsfeedOpen) SetStatus(status);
        }

        // ---- Tray behaviour (ported from the standalone Newsfeed app) ----

        private void MainWindow_StateChanged(object? sender, EventArgs e)
        {
            if (WindowState != WindowState.Minimized)
            {
                _windowStateBeforeMinimize = WindowState;
            }

            if (!_newsfeedExitRequested && _newsfeedSettings.MinimizeToTray && WindowState == WindowState.Minimized)
            {
                HideToTray();
            }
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

            // Put any auto-mode-parked windows back where they were before
            // disappearing to the tray (closing to tray takes the same path).
            // Auto mode itself keeps running and re-parks on its next silent
            // capture; without this the chart window would stay parked at the
            // desktop edge for as long as the app sits in the tray.
            WindowCaptureService.EndAutoModeSession();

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
            _newsfeedTrayIcon?.SetToolTip(
                $"ChartAnalysis - {_news.Count} headlines · {_calendar.Count} events (double-click to open)");
        }

        /// <summary>Show/activate the window (tray double-click, tray menu, second launch).</summary>
        private void RestoreFromTray()
        {
            if (_newsfeedExitRequested) return;
            if (!IsVisible) Show();
            if (WindowState == WindowState.Minimized) WindowState = _windowStateBeforeMinimize;

            // Bring the request/response viewer back only when it was visible
            // when the app went to the tray (it may also have been closed while
            // hidden - the IsLoaded check covers that).
            if (_promptViewerWasVisible)
            {
                _promptViewerWasVisible = false;
                if (_promptViewerWindow is { IsLoaded: true } viewer)
                {
                    viewer.Show();
                }
            }

            Activate();
        }

        /// <summary>
        /// A second launch of the app asked the already-running instance to
        /// come forward: restore the window (from the tray or minimized) and
        /// put it in the foreground. Activate() alone can be blocked by the
        /// foreground lock because the signal came from another process, so
        /// fall back to the capture service's foreground workaround and, if
        /// that still cannot take focus, flash the taskbar button.
        /// </summary>
        internal void BringToFrontFromSecondLaunch()
        {
            if (_newsfeedExitRequested) return;

            RestoreFromTray();

            var handle = new WindowInteropHelper(this).Handle;
            if (handle == IntPtr.Zero || NativeMethods.GetForegroundWindow() == handle) return;

            try
            {
                WindowCaptureService.FocusWindow(handle);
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

        private void ExitFromTray()
        {
            _newsfeedExitRequested = true;
            Close();
        }

        // ---- Mailbox-style expand/collapse (news + calendar rows) ----

        private void NewsList_MouseLeftButtonUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (sender is not System.Windows.Controls.ListView) return;
            if (FindListViewItem(e.OriginalSource) is { } container &&
                container.Content is NewsItem item && !ClickedOnButton(e.OriginalSource))
            {
                ToggleNewsExpanded(item);
            }
        }

        private void CalendarList_MouseLeftButtonUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (sender is not System.Windows.Controls.ListView) return;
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
                ToggleNewsExpanded(item);
            }
        }

        private void CalendarList_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Enter && CalendarList.SelectedItem is CalendarItem item)
            {
                ToggleCalendarExpanded(item);
            }
        }

        private void ToggleNewsExpanded(NewsItem item)
        {
            var expand = !item.IsExpanded;
            foreach (var other in _news)
            {
                other.IsExpanded = false;
            }
            item.IsExpanded = expand;
            if (expand)
            {
                NewsList.UpdateLayout();
                NewsList.ScrollIntoView(item);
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

        private void OpenArticleButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: string url } && !string.IsNullOrWhiteSpace(url))
            {
                try
                {
                    Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                }
                catch (Exception ex)
                {
                    NewsfeedStatusText.Text = $"Couldn't open article: {ex.Message}";
                }
            }
        }

        // ---- Common refresh interval (General settings): one value drives every
        // ---- periodic refresh in the app (newsfeed, heavyweight quotes, auto mode) ----

        /// <summary>The single refresh interval from General settings; zero means no automatic refresh.</summary>
        private TimeSpan CommonRefreshInterval => _newsfeedSettings.RefreshIntervalSeconds > 0
            ? TimeSpan.FromSeconds(_newsfeedSettings.RefreshIntervalSeconds)
            : TimeSpan.Zero;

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
            _quoteTimer.Stop();
            if (common > TimeSpan.Zero)
            {
                _quoteTimer.Interval = common;
                _quoteTimer.Start();
            }

            // Auto mode reads CommonRefreshInterval/GetAutoRepeatInterval when it
            // (re)schedules, so it picks the new value up on its next run.
        }

        private async Task RefreshNewsfeedAsync(bool resetScroll = false)
        {
            // No new fetches once the window has really exited; a periodic tick
            // can still fire this during the close sequence.
            if (_closed || _newsfeedRefreshing) return;
            _newsfeedRefreshing = true;
            NewsfeedRefreshButton.IsEnabled = false;
            NewsfeedStatusText.Text = "Updating headlines and calendar...";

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
                _newsfeedTrayIcon?.SetToolTip($"ChartAnalysis - {_news.Count} headlines · {_calendar.Count} events");

                var status = $"Updated {DateTime.Now:HH:mm:ss} · {_news.Count} headlines · {_calendar.Count} events";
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
                NewsfeedStatusText.Text = status;
            }
            catch (Exception ex)
            {
                if (!_closed)
                {
                    NewsfeedStatusText.Text = $"Update failed: {ex.Message}";
                }
            }
            finally
            {
                // Always release the refresh lock, even after a real exit -
                // otherwise every later call would early-return forever.
                _newsfeedRefreshing = false;

                // UI work (re-enabling the button, prewarming the hidden
                // panel) is skipped once the window has really exited.
                if (!_closed)
                {
                    NewsfeedRefreshButton.IsEnabled = true;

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

            NewsEmptyText.Visibility = displayedNewsCount == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (displayedNewsCount == 0)
            {
                NewsEmptyText.Text = _news.Count == 0
                    ? "No headlines in the last 24 hours.\nClick Refresh to fetch the latest news."
                    : "No important headlines in the last 24 hours.";
            }

            CalendarEmptyText.Visibility = displayedCalendarCount == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (displayedCalendarCount == 0)
            {
                CalendarEmptyText.Text = _calendar.Count == 0
                    ? "No events scheduled from yesterday through Sunday."
                    : "No important G20 events scheduled from yesterday through Sunday.";
            }
        }

        private async void StockCodeButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement element
                || element.DataContext is not IndexConstituent stock)
            {
                return;
            }

            // The heavyweights now live in the newsfeed drawer; close it so the chart
            // (which opens over the results) is not hidden underneath the drawer.
            SetNewsfeedOpen(false);

            await ShowStockChartAsync(stock);
        }

        private async Task ShowStockChartAsync(IndexConstituent stock)
        {
            // The chart opens over the results area.
            ShowStockChartFrame();

            StockChartTitleText.Text = $"{stock.Name} · {stock.Code}";
            StockChartSubtitleText.Text = "Historical daily OHLC · last 180 trading sessions";
            StockChartStatsText.Text = string.Empty;
            StockChartStatusText.Foreground = CountdownIdleBrush;

            if (string.IsNullOrWhiteSpace(stock.QuoteSymbol))
            {
                _stockHistoryCts?.Cancel();
                _stockHistoryCts = null;
                _stockHistoryCode = stock.Code;
                StockChart.SetPrices(Array.Empty<DailyPrice>(), "Daily history unavailable.");
                StockChartStatusText.Text =
                    "Daily history is available for Hong Kong, US and mainland China constituents only.";
                return;
            }

            StockChartStatusText.Text = "Loading daily history…";

            _stockHistoryCode = stock.Code;
            StockChart.SetPrices(Array.Empty<DailyPrice>(), "Loading daily history…");

            _stockHistoryCts?.Cancel();
            var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            _stockHistoryCts = cts;

            try
            {
                var prices = await _quoteService.GetDailyHistoryAsync(stock.QuoteSymbol, 180, cts.Token);

                // Real exit while the history loaded: the chart, its statistics
                // and its status line must not be touched again.
                if (_closed) return;
                if (cts.IsCancellationRequested) return;
                if (!ReferenceEquals(_stockHistoryCts, cts) || _stockHistoryCode != stock.Code) return;

                if (prices.Count == 0)
                {
                    StockChart.SetPrices(Array.Empty<DailyPrice>(), "No daily history returned.");
                    StockChartStatusText.Foreground = ErrorBrush;
                    StockChartStatusText.Text = "No daily history returned for this stock.";
                    return;
                }

                StockChart.SetPrices(prices);
                StockChartStatsText.Text = BuildStockStats(prices);
                StockChartStatusText.Foreground = CountdownIdleBrush;
                StockChartStatusText.Text =
                    $"Updated {FormatLocalTime(DateTime.Now)} · {prices.Count} sessions";
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested)
            {
                // _closed keeps the timeout message (and chart redraw) off a
                // window that has already really exited.
                if (!_closed
                    && ReferenceEquals(_stockHistoryCts, cts) && _stockHistoryCode == stock.Code)
                {
                    StockChart.SetPrices(Array.Empty<DailyPrice>(), "Daily history request timed out.");
                    StockChartStatusText.Foreground = ErrorBrush;
                    StockChartStatusText.Text = "Daily history request timed out. Click the code to retry.";
                }
            }
            catch (Exception ex)
            {
                if (!_closed
                    && ReferenceEquals(_stockHistoryCts, cts) && _stockHistoryCode == stock.Code)
                {
                    StockChart.SetPrices(Array.Empty<DailyPrice>(), "Daily history unavailable.");
                    StockChartStatusText.Foreground = ErrorBrush;
                    StockChartStatusText.Text = "Daily history unavailable: " + ex.Message;
                }
            }
            finally
            {
                if (ReferenceEquals(_stockHistoryCts, cts))
                {
                    _stockHistoryCts = null;
                }

                cts.Dispose();
            }
        }

        private void ShowStockChartFrame()
        {
            StockChartExpandFrame.BeginAnimation(UIElement.OpacityProperty, null);

            if (StockChartExpandFrame.Visibility == Visibility.Visible)
            {
                StockChartExpandFrame.Opacity = 1;
                return;
            }

            StockChartExpandFrame.Opacity = 0;
            StockChartExpandFrame.Visibility = Visibility.Visible;

            StockChartExpandFrame.BeginAnimation(
                UIElement.OpacityProperty,
                new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                });
        }

        private void HideStockChart(bool animate)
        {
            _stockHistoryCts?.Cancel();
            _stockHistoryCts = null;
            _stockHistoryCode = null;

            if (StockChartExpandFrame.Visibility != Visibility.Visible)
            {
                StockChart.Clear();
                ResetStockChartTexts();
                return;
            }

            if (!animate)
            {
                StockChartExpandFrame.BeginAnimation(UIElement.OpacityProperty, null);
                StockChartExpandFrame.Opacity = 1;
                StockChartExpandFrame.Visibility = Visibility.Collapsed;
                StockChart.Clear();
                ResetStockChartTexts();
                return;
            }

            var animation = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(150))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
            };

            animation.Completed += (_, _) =>
            {
                if (_stockHistoryCode is not null) return;

                StockChartExpandFrame.BeginAnimation(UIElement.OpacityProperty, null);
                StockChartExpandFrame.Opacity = 1;
                StockChartExpandFrame.Visibility = Visibility.Collapsed;
                StockChart.Clear();
                ResetStockChartTexts();
            };

            StockChartExpandFrame.BeginAnimation(UIElement.OpacityProperty, animation);
        }

        private void CloseStockChartButton_Click(object sender, RoutedEventArgs e)
        {
            HideStockChart(animate: true);
        }

        private void ResetStockChartTexts()
        {
            StockChartTitleText.Text = "Daily chart";
            StockChartSubtitleText.Text = "Click a stock code to load its history.";
            StockChartStatsText.Text = string.Empty;
            StockChartStatusText.Foreground = CountdownIdleBrush;
            StockChartStatusText.Text = "Click a stock code to load its daily history.";
        }

        private static string BuildStockStats(IReadOnlyList<DailyPrice> prices)
        {
            var last = prices[^1];
            var previous = prices.Count > 1 ? prices[^2] : last;
            var change = previous.Close == 0
                ? 0
                : (last.Close - previous.Close) / previous.Close * 100;
            var high = prices.Max(price => price.High);
            var low = prices.Min(price => price.Low);
            var average = prices.Skip(Math.Max(0, prices.Count - 20)).Average(price => price.Close);

            return string.Format(
                CultureInfo.InvariantCulture,
                "{0:dd MMM yyyy}   Close {1:0.00} ({2:+0.00;-0.00;0.00}%)   Range {3:0.00}–{4:0.00}   MA20 {5:0.00}",
                last.Date,
                last.Close,
                change,
                low,
                high,
                average);
        }

        private async Task RefreshIndexQuotesAsync()
        {
            // No new quote requests once the window has really exited; a
            // periodic tick can still fire this during the close sequence.
            if (_closed) return;

            var index = _selectedIndex;
            var quoteSymbols = index.Heavyweights
                .Select(constituent => constituent.QuoteSymbol)
                .Where(symbol => !string.IsNullOrWhiteSpace(symbol))
                .ToList();

            if (quoteSymbols.Count == 0)
            {
                _hasIndexQuotes = false;
                _marketContext = string.Empty;

                var statusText =
                    $"Live change data is unavailable for the {index.Name}. Constituents are listed by index weight.";
                _liveIndexSnapshot = CreateIndexSnapshot(
                    $"{index.ShortName} heavyweights",
                    $"{index.Heavyweights.Count} constituents · heaviest first",
                    index.Heavyweights,
                    statusText,
                    statusIsError: false,
                    hasQuotes: false,
                    marketContext: string.Empty);

                ClearChangeDistribution();
                IndexDrawerQuoteStatusText.Foreground = CountdownIdleBrush;
                IndexDrawerQuoteStatusText.Text = statusText;

                return;
            }

            _quoteCts?.Cancel();
            var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            _quoteCts = cts;

            IndexDrawerQuoteStatusText.Foreground = CountdownIdleBrush;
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
            }
            catch (OperationCanceledException)
            {
                // Closing cancels _quoteCts while keeping the request identity
                // intact, which makes this catch reachable after a real exit:
                // _closed keeps the error line (and the snapshot status) off
                // the heavyweight column of a closed window.
                if (_closed || !ReferenceEquals(_selectedIndex, index) || !ReferenceEquals(_quoteCts, cts)) return;

                SetLiveIndexStatus(
                    "Latest changes timed out. Click Refresh to try again.",
                    statusIsError: true);
            }
            catch (Exception ex)
            {
                if (_closed || !ReferenceEquals(_selectedIndex, index) || !ReferenceEquals(_quoteCts, cts)) return;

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

            var updatedAt = DateTime.Now;
            _hasIndexQuotes = true;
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
                $"{index.Heavyweights.Count} constituents · heaviest first",
                items,
                statusText,
                statusIsError: false,
                hasQuotes: true,
                _marketContext);

            HeavyweightSync.Sync(_heavyweightItems, items);
            UpdateChangeDistribution(items);
            IndexDrawerQuoteStatusText.Foreground = CountdownIdleBrush;
            IndexDrawerQuoteStatusText.Text = statusText;
        }

        private static IndexSnapshot CreateIndexSnapshot(
            string title,
            string subtitle,
            IReadOnlyList<IndexConstituent> constituents,
            string statusText,
            bool statusIsError,
            bool hasQuotes,
            string marketContext)
        {
            return new IndexSnapshot
            {
                Title = title,
                Subtitle = subtitle,
                Constituents = HeavyweightSync.SnapshotCopies(constituents),
                StatusText = statusText,
                StatusIsError = statusIsError,
                HasQuotes = hasQuotes,
                MarketContext = marketContext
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
            HeavyweightSync.Sync(_heavyweightItems, snapshot.Constituents);

            if (snapshot.HasQuotes)
            {
                UpdateChangeDistribution(snapshot.Constituents);
            }
            else
            {
                ClearChangeDistribution();
            }

            IndexDrawerQuoteStatusText.Foreground = snapshot.StatusIsError
                ? ErrorBrush
                : CountdownIdleBrush;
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
                    snapshot.MarketContext);
            }

            IndexDrawerQuoteStatusText.Foreground = statusIsError
                ? ErrorBrush
                : CountdownIdleBrush;
            IndexDrawerQuoteStatusText.Text = statusText;
        }

        private void UpdateChangeDistribution(IReadOnlyList<IndexConstituent> items)
        {
            var changes = items
                .Where(item => item.ChangePercent is { } value && double.IsFinite(value))
                .Select(item => item.ChangePercent!.Value)
                .ToList();

            if (changes.Count == 0)
            {
                ClearChangeDistribution();
                return;
            }

            var down2 = changes.Count(value => value <= -2);
            var down = changes.Count(value => value > -2 && value < 0);
            var up = changes.Count(value => value >= 0 && value < 2);
            var up2 = changes.Count(value => value >= 2);

            SetDistributionSegment(ChangeDown2Column, ChangeDown2Bar, ChangeDown2CountText, down2);
            SetDistributionSegment(ChangeDownColumn, ChangeDownBar, ChangeDownCountText, down);
            SetDistributionSegment(ChangeUpColumn, ChangeUpBar, ChangeUpCountText, up);
            SetDistributionSegment(ChangeUp2Column, ChangeUp2Bar, ChangeUp2CountText, up2);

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
            ChangeDistributionPanel.Visibility = Visibility.Collapsed;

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
                    + $"≤ -2% {changes.Count(value => value <= -2)}, "
                    + $"-2% to 0 {changes.Count(value => value > -2 && value < 0)}, "
                    + $"0 to 2% {changes.Count(value => value >= 0 && value < 2)}, "
                    + $"≥ 2% {changes.Count(value => value >= 2)}.\n";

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

        private void RefreshWindowsButton_Click(object sender, RoutedEventArgs e)
        {
            _ = RefreshWindowsAsync();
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
            ApiBaseUrlTextBox.Text = provider.ApiBaseUrl;
            ApiKeyBox.Password = provider.ApiKey;
            ModelComboBox.ItemsSource = Array.Empty<string>();
            ModelComboBox.Text = provider.PreferredModel;

            _settings.ProviderId = provider.Id;
            _settings.ApiBaseUrl = provider.ApiBaseUrl;
            _settings.ApiKey = provider.ApiKey;
            _settings.RequestJsonMode = provider.RequestJsonMode;
            _settings.Model = provider.PreferredModel;

            CaptureAiSettingsSnapshot();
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
            if (SaveProviderButton is null) return;

            var locked = _isBusy || _autoTimer.IsEnabled;

            var dirty = !string.Equals(ProviderComboBox.Text.Trim(), _savedAiProviderName, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(ApiBaseUrlTextBox.Text.Trim(), _savedAiApiBaseUrl, StringComparison.Ordinal)
                || !string.Equals(ApiKeyBox.Password.Trim(), _savedAiApiKey, StringComparison.Ordinal)
                || !string.Equals(ModelComboBox.Text.Trim(), _savedAiModel, StringComparison.OrdinalIgnoreCase);

            SaveProviderButton.IsEnabled = dirty && !locked;
            // Delete only removes a saved entry: a prefilled provider the user has not
            // saved yet (or blank Custom) has nothing to delete.
            DeleteProviderButton.IsEnabled = !locked
                && AiProviderCatalog.IsSaved(GetSelectedProviderId());
        }

        private void SaveProviderButton_Click(object sender, RoutedEventArgs e)
        {
            var name = ProviderComboBox.Text.Trim();
            if (name.Length == 0)
            {
                ShowProviderFileStatus("Type a provider name first.", true);
                return;
            }

            var baseUrl = ApiBaseUrlTextBox.Text.Trim();
            if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                ShowProviderFileStatus("Enter a valid HTTP(S) API base URL before saving.", true);
                return;
            }

            var provider = AiProviderCatalog.Resolve(name);
            var sectionName = name.Equals("custom", StringComparison.OrdinalIgnoreCase)
                ? ProviderSettingsFile.CustomSectionName
                : provider.Id == "custom"
                    ? name
                    : provider.DisplayName;

            // Keep the current file contents and replace only the entry being saved.
            var entries = ProviderSettingsFile.Load()
                .Where(entry => !entry.Name.Equals(sectionName, StringComparison.OrdinalIgnoreCase))
                .Where(entry => !entry.ApiKey.Equals(ApiKeyBox.Password.Trim(), StringComparison.Ordinal))
                .ToList();

            entries.Add(new SavedProviderEntry
            {
                Name = sectionName,
                ApiBaseUrl = baseUrl,
                ApiKey = ApiKeyBox.Password.Trim(),
                Model = ModelComboBox.Text.Trim()
            });

            // Also update the in-memory settings so the model is picked up straight away.
            _settings.Model = ModelComboBox.Text.Trim();

            // The provider just saved becomes the active selection.
            var activeId = sectionName.Equals(ProviderSettingsFile.CustomSectionName, StringComparison.OrdinalIgnoreCase)
                ? "custom"
                : "saved:" + sectionName.ToLowerInvariant();

            try
            {
                ProviderSettingsFile.Save(entries, activeId);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ShowProviderFileStatus("Could not save ChartAnalysis.json: " + ex.Message, true);
                return;
            }

            // Show the saved name in the dropdown and reload so the list is byte-identical to disk.
            LoadProviderSettingsFile();
            SelectProviderInUi(AiProviderCatalog.NamedSelection(sectionName));

            // The fields now match what was just written to disk.
            CaptureAiSettingsSnapshot();
            ShowProviderFileStatus("Saved " + sectionName + " to ChartAnalysis.json.", false);
        }

        private async void DeleteProviderButton_Click(object sender, RoutedEventArgs e)
        {
            var name = ProviderComboBox.Text.Trim();
            var sectionName = name.Length == 0 ? string.Empty : ProviderSettingsFile.Load()
                .Select(entry => entry.Name)
                .FirstOrDefault(entryName => entryName.Equals(name, StringComparison.OrdinalIgnoreCase));

            sectionName ??= AiProviderCatalog.Resolve(name).DisplayName;

            var deletedId = sectionName.Equals(ProviderSettingsFile.CustomSectionName, StringComparison.OrdinalIgnoreCase)
                ? "custom"
                : "saved:" + sectionName.ToLowerInvariant();

            // Remember where the deleted entry sat so we can load the next one afterwards.
            var deletedIndex = ProviderComboBox.SelectedIndex;
            for (var i = 0; i < ProviderComboBox.Items.Count; i++)
            {
                if (ProviderComboBox.Items[i] is ComboBoxItem candidate
                    && string.Equals(candidate.Tag as string, deletedId, StringComparison.OrdinalIgnoreCase))
                {
                    deletedIndex = i;
                    break;
                }
            }

            var entries = ProviderSettingsFile.Load()
                .Where(entry => !entry.Name.Equals(sectionName, StringComparison.OrdinalIgnoreCase)
                                && !entry.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                .ToList();

            try
            {
                ProviderSettingsFile.Save(entries);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ShowProviderFileStatus("Could not update ChartAnalysis.json: " + ex.Message, true);
                return;
            }

            LoadProviderSettingsFile();

            // Pick the entry to load after deletion. Prefer the next provider in the list, but
            // when that slot is the empty "Custom" entry (or there is no next item), fall back
            // to the previous provider so the fields stay populated.
            var count = ProviderComboBox.Items.Count;
            if (count > 0)
            {
                var targetIndex = Math.Clamp(deletedIndex, 0, count - 1);

                // "Custom" is always the last dropdown entry and holds no endpoint/key/model.
                var targetIsCustom = targetIndex == count - 1
                    && string.Equals(
                        (ProviderComboBox.Items[targetIndex] as ComboBoxItem)?.Tag as string,
                        "custom",
                        StringComparison.OrdinalIgnoreCase);

                if (targetIsCustom && count > 1)
                {
                    targetIndex = count - 2;
                }

                _suppressProviderChange = true;
                ProviderComboBox.SelectedIndex = targetIndex;
                _suppressProviderChange = false;

                if (ProviderComboBox.SelectedItem is ComboBoxItem item)
                {
                    ProviderComboBox.Text = item.Content as string ?? ProviderComboBox.Text;
                }

                // Load the chosen provider's data into the fields.
                var provider = AiProviderCatalog.Get(
                    (ProviderComboBox.SelectedItem as ComboBoxItem)?.Tag as string);
                await ApplyProviderAsync(provider, forceRefresh: false, preserveModel: string.Empty);
            }

            PersistActiveProvider();
            ShowProviderFileStatus(sectionName + " deleted from ChartAnalysis.json.", false);
        }

        private void ShowProviderFileStatus(string message, bool isError)
        {
            ProviderFileStatusText.Text = message;
            ProviderFileStatusText.Foreground = isError ? ErrorBrush : CountdownIdleBrush;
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

        private async void AnalyzeNowButton_Click(object sender, RoutedEventArgs e)
        {
            // While auto mode is running the capture icon shortcuts the wait: it points the timer
            // at "now" instead of starting a second, competing run.
            if (_autoTimer.IsEnabled)
            {
                RequestAutoCaptureNow();
                return;
            }

            if (_isBusy)
            {
                StopCurrentRun();
                return;
            }

            await RunCaptureAndAnalyzeAsync();
        }

        private void RequestAutoCaptureNow()
        {
            if (!_autoTimer.IsEnabled) return;

            if (_isBusy)
            {
                // The current run owns the UI; fire the next one as soon as it finishes.
                _autoRunNowRequested = true;
                SetStatus("Auto mode - capture queued for the moment the current analysis finishes.");
                return;
            }

            // Re-arm the existing timer at "now" so the normal auto-mode path performs the capture.
            _forceAutoCapture = true;
            _autoTimer.Interval = TimeSpan.FromMilliseconds(1);
            _nextRunAt = DateTime.Now;
            UpdateScheduleUi();
            SetStatus("Auto mode - capturing now…");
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
                    // never happen - no first capture either, since auto mode
                    // itself never started.
                    SetStatus("Auto mode needs a refresh interval - set one in General settings.", true);
                    return;
                }

                if (MarketTimeService.IsMarketOpen(_selectedIndex))
                {
                    SetStatus("Auto mode started - running the first analysis…");
                    await RunCaptureAndAnalyzeAsync();
                }
                else
                {
                    SetStatus(
                        $"Auto mode started - waiting for the {_selectedIndex.MarketName} market to open "
                        + $"({_selectedIndex.SessionDescription}).");
                }
            }
            catch (Exception ex)
            {
                StopAuto();
                SetStatus("Auto mode could not start: " + ex.Message, true);
            }
        }

        private void AutoTimer_Tick(object? sender, EventArgs e)
        {
            // Leave "capture now" mode after a single tick, even if the timer was shortened by
            // the capture button. ScheduleNextAutoRun will set the real interval when the run ends.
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
                // Keep auto mode armed, but do not capture outside market hours. The next tick
                // is moved to the next market open so the countdown matches it.
                ScheduleNextAutoRun();
                SetStatus(
                    $"Auto mode is waiting for the {_selectedIndex.MarketName} market to open "
                    + $"({_selectedIndex.SessionDescription}).");
                return;
            }

            _ = RunCaptureAndAnalyzeAsync();
        }

        /// <summary>
        /// Points the auto timer at the next allowed capture: the common refresh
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
                // put any parked windows back ourselves - and stop the countdown
                // timer too, otherwise it keeps ticking against a "pending" run
                // that will never come.
                WindowCaptureService.EndAutoModeSession();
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

            // Load once even outside market hours; after that refresh automatically
            // only while the selected index's cash market is open.
            if (_hasIndexQuotes && !MarketTimeService.IsMarketOpen(_selectedIndex)) return;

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
            AnalysisTimeoutText.Foreground = CountdownActiveBrush;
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
            PreviewPlaceholder.Visibility = Visibility.Visible;
            ResetVerdict();

            if (showStatus)
            {
                SetStatus("Results cleared.");
            }
        }

        private async Task RunCaptureAndAnalyzeAsync(byte[]? suppliedImage = null, string? suppliedSource = null)
        {
            // Real exit while a run was being queued (an auto tick during
            // close): start nothing and touch nothing.
            if (_closed) return;

            if (_isBusy)
            {
                SetStatus("A capture/analysis is already running - skipping this run.");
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

                byte[] png;
                string source;

                // The input freeze is deliberately scoped to the chart capture so
                // input is available again during the analysis itself.
                using (CreateCaptureInputFreeze(suppliedImage is null))
                {
                    if (suppliedImage is not null)
                    {
                        png = suppliedImage;
                        source = string.IsNullOrWhiteSpace(suppliedSource) ? "Loaded image" : suppliedSource!;
                    }
                    else
                    {
                        var target = GetSelectedTarget();
                        var capture = await CaptureTargetAsync(target, token);

                        // The window may really have exited while the capture
                        // ran; do not touch the UI (or the history being
                        // cleared) from here on.
                        if (_closed) return;

                        png = capture.PngBytes;
                        source = capture.SourceDescription;
                    }
                }

                // The run stays in the background: the previously displayed analysis (and its
                // screenshots) stays on screen until the new result is ready.
                SetStatus($"Analyzing {source} with {_settings.Model}…");

                // The service enforces the same limit on the HTTP request; mirror it as a visible countdown.
                _analysisDeadline = DateTime.Now.AddSeconds(AiAnalysisService.RequestTimeoutSeconds);
                UpdateAnalysisTimeoutText();
                _analysisTimeoutTimer.Start();

                // Capture the sidebar exactly as it is sent to the AI, so stepping back to this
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
                AddAnalysisHistoryEntry(result, png, indexSnapshot);
                _lastImageSource = source;
                DisplayResult(result);
                ApplyIndexSnapshot(indexSnapshot);
                UpdatePreview(png);
                resultDisplayed = true;

                if (_autoTimer.IsEnabled)
                {
                    CheckEntryAlert(result);
                }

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
                        PreviewPlaceholder.Text = "No capture yet - click Capture & Analyze.";
                        PreviewPlaceholder.Visibility = Visibility.Visible;
                    }
                    if (_autoTimer.IsEnabled)
                    {
                        if (_autoRunNowRequested)
                        {
                            // The user asked for an immediate capture while this run was in progress.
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

        /// <summary>
        /// Silent capture is used only while auto mode repeats on its own. A manual capture keeps
        /// raising the window so the user can see what is being sent.
        /// </summary>
        private bool IsSilentCaptureActive =>
            _settings.SilentAutoCapture && _autoTimer.IsEnabled;

        private WindowInfo GetSelectedTarget()
        {
            if (TargetWindowCombo.SelectedItem is WindowInfo target) return target;
            throw new InvalidOperationException("Select a target window from the list first.");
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

            return new AppSettings
            {
                ProviderId = providerId,
                ApiBaseUrl = ApiBaseUrlTextBox.Text.Trim(),
                Model = ModelComboBox.Text.Trim(),
                ApiKey = enteredKey.Length > 0
                    ? enteredKey
                    : (providerId.Equals("custom", StringComparison.OrdinalIgnoreCase)
                        ? string.Empty
                        : _settings.ApiKey),
                FocusDelayMs = GetSelectedFocusDelayMs(),
                Strategy = GetSelectedStrategy(),
                CaptureMode = CaptureMode.ForegroundScreen,
                SilentAutoCapture = SilentAutoCaptureCheckBox.IsChecked == true,
                EntryAlertPercent = GetSelectedEntryAlertPercent(),
                RequestJsonMode = _settings.RequestJsonMode,
                IndexId = _selectedIndex.Id,
                ChartWindowKeyword = _selectedIndex.WindowKeyword
            };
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

        /// <summary>
        /// Lists windows in the background and repopulates the target combo when done.
        /// Enumeration walks UI Automation for every browser window, so it must never run
        /// on the UI thread (startup used to block on it before the window was shown).
        /// A newer call supersedes an in-flight one: the old token is cancelled and its
        /// result discarded. On timeout/failure the previous list and selection are kept
        /// and the reason is shown in the status bar.
        /// </summary>
        private async Task RefreshWindowsAsync()
        {
            _enumerateWindowsCts?.Cancel();
            var cts = new CancellationTokenSource();
            _enumerateWindowsCts = cts;
            _isRefreshingWindows = true;
            RefreshWindowsButton.IsEnabled = false;
            Cursor = System.Windows.Input.Cursors.Wait;

            try
            {
                var windows = await _captureService.EnumerateWindowsAsync(cts.Token);
                if (_closed || !ReferenceEquals(_enumerateWindowsCts, cts)) return;

                RefreshWindows(windows);

                // If a previous instance died while auto mode had the chart window parked
                // at the desktop edge, put it back on screen now that a target is known.
                try
                {
                    WindowCaptureService.RestoreStaleParkedWindow(GetSelectedTarget().Handle);
                }
                catch (InvalidOperationException)
                {
                    // No target window enumerated; nothing to un-park.
                }
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested)
            {
                // Superseded by a newer refresh, or the window is closing.
            }
            catch (Exception ex)
            {
                if (!_closed && ReferenceEquals(_enumerateWindowsCts, cts))
                {
                    SetStatus("Could not list windows: " + ex.Message, true);
                }
            }
            finally
            {
                // Field-clearing and the busy/cursor reset must only happen for the
                // newest refresh, but the CTS itself is disposed unconditionally:
                // a superseded call would otherwise leak its (already cancelled)
                // CTS for the process lifetime. Same pattern as ShowStockChartAsync.
                if (ReferenceEquals(_enumerateWindowsCts, cts))
                {
                    _enumerateWindowsCts = null;
                    _isRefreshingWindows = false;

                    // Recompute button/combo enablement (busy/auto locks still
                    // apply) and clear the wait cursor set above - except after
                    // a real exit, when the closing path owns the UI and SetBusy
                    // would touch cursors and inputs of a closed window.
                    if (!_closed)
                    {
                        SetBusy(_isBusy);
                    }
                }

                cts.Dispose();
            }
        }

        private void RefreshWindows(IReadOnlyList<WindowInfo> windows)
        {
            var previous = TargetWindowCombo.SelectedItem as WindowInfo;
            TargetWindowCombo.ItemsSource = windows;

            // Always prefer a browser window/tab whose title matches the selected index keyword,
            // regardless of the current selection. Background tabs are included, so a chart on
            // tab 1 is found even while a news tab is active.
            var keyword = _selectedIndex.WindowKeyword.Trim();
            var preferred = keyword.Length == 0
                ? null
                : FindWindowByKeyword(windows, keyword, browserOnly: true);

            if (preferred is not null)
            {
                TargetWindowCombo.SelectedItem = preferred;
            }
            else if (previous is not null)
            {
                var match = windows.FirstOrDefault(w =>
                    w.Handle == previous.Handle && w.IsTab == previous.IsTab && w.TabIndex == previous.TabIndex);
                match ??= windows.FirstOrDefault(w =>
                    w.Handle == previous.Handle &&
                    string.Equals(w.Title, previous.Title, StringComparison.OrdinalIgnoreCase));
                match ??= windows.FirstOrDefault(w =>
                    string.Equals(w.Title, previous.Title, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(w.ProcessName, previous.ProcessName, StringComparison.OrdinalIgnoreCase));
                if (match is not null) TargetWindowCombo.SelectedItem = match;
            }

            if (TargetWindowCombo.SelectedIndex < 0 && windows.Count > 0)
            {
                TargetWindowCombo.SelectedIndex = 0;
            }
        }

        private static WindowInfo? FindWindowByKeyword(
            IEnumerable<WindowInfo> windows,
            string keyword,
            bool browserOnly)
        {
            return windows.FirstOrDefault(w =>
                (!browserOnly || WindowCaptureService.IsBrowserProcess(w.ProcessName))
                && w.Title.Contains(keyword, StringComparison.OrdinalIgnoreCase));
        }

        private void ApplySettingsToUi()
        {
            // The provider fields are filled by LoadProviderSettingsFile from ChartAnalysis.json.
            SelectProviderInUi(_settings.ProviderId);

            // Restore the model last saved by the user.
            ModelComboBox.Text = _settings.Model;

            SelectFocusDelayMs(_settings.FocusDelayMs);
            SelectStrategyInUi(_settings.Strategy);
            SelectEntryAlertPercent(_settings.EntryAlertPercent);
            SilentAutoCaptureCheckBox.IsChecked = _settings.SilentAutoCapture;
            SelectIndexInUi(_settings.IndexId);
        }

        private void IndexComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressIndexChange) return;
            if (IndexComboBox.SelectedItem is not MarketIndex index) return;

            ApplySelectedIndex(index, refreshWindows: true, loadQuotes: true);
        }

        private void SelectIndexInUi(string indexId)
        {
            var index = IndexCatalog.FindById(indexId)
                ?? IndexCatalog.FindByWindowKeyword(_settings.ChartWindowKeyword)
                ?? IndexCatalog.DefaultIndex;

            _suppressIndexChange = true;
            IndexComboBox.SelectedItem = index;
            ApplySelectedIndex(index, refreshWindows: false, loadQuotes: false);
            _suppressIndexChange = false;
        }

        private void ApplySelectedIndex(MarketIndex index, bool refreshWindows, bool loadQuotes)
        {
            _selectedIndex = index;
            _settings.IndexId = index.Id;
            _settings.ChartWindowKeyword = index.WindowKeyword;
            _indexHeavyweights = index.Heavyweights;

            var title = $"{index.ShortName} heavyweights";
            var subtitle = $"{index.Heavyweights.Count} constituents · heaviest first";
            var statusText = index.HasQuoteData
                ? loadQuotes
                    ? "Loading latest changes…"
                    : "Updates automatically every minute while the selected market is open."
                : $"Live change data is unavailable for the {index.Name}. Constituents are listed by index weight.";

            HeavyweightSync.Sync(_heavyweightItems, _indexHeavyweights);
            IndexDrawerTitleText.Text = title;
            IndexDrawerSubtitle.Text = subtitle;

            _hasIndexQuotes = false;
            _marketContext = string.Empty;
            ClearChangeDistribution();
            _quoteCts?.Cancel();
            _quoteCts = null;

            _liveIndexSnapshot = CreateIndexSnapshot(
                title,
                subtitle,
                _indexHeavyweights,
                statusText,
                statusIsError: false,
                hasQuotes: false,
                marketContext: string.Empty);

            IndexDrawerQuoteStatusText.Foreground = CountdownIdleBrush;
            IndexDrawerQuoteStatusText.Text = statusText;

            if (index.HasQuoteData && loadQuotes)
            {
                _ = RefreshIndexQuotesAsync();
            }

            if (refreshWindows)
            {
                _ = RefreshWindowsAsync();
            }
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

        private int GetSelectedFocusDelayMs()
        {
            return SnapFocusDelayMs(FocusDelaySlider.Value);
        }

        private void SelectFocusDelayMs(int milliseconds)
        {
            FocusDelaySlider.Value = SnapFocusDelayMs(milliseconds);
            UpdateFocusDelayText();
        }

        private static int SnapFocusDelayMs(double value)
        {
            var stepped = (int)Math.Round(value / 100.0, MidpointRounding.AwayFromZero) * 100;
            return Math.Clamp(stepped, 0, 1000);
        }

        private void FocusDelaySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (FocusDelayValueText is not null) UpdateFocusDelayText();
        }

        private void UpdateFocusDelayText()
        {
            FocusDelayValueText.Text = $"{SnapFocusDelayMs(FocusDelaySlider.Value)} ms";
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
        /// positions (0 = Off, 1 = 60%, … 8 = 95%) so a drag or one keyboard step always lands on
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

        private void StrategyComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdatePredictionHeader();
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
            ApiBaseUrlTextBox.Text = provider.ApiBaseUrl;
            ApiKeyBox.Password = provider.ApiKey;

            _settings.ProviderId = provider.Id;
            _settings.ApiBaseUrl = provider.ApiBaseUrl;
            _settings.ApiKey = provider.ApiKey;
            _settings.RequestJsonMode = provider.RequestJsonMode;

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
                ShowModelStatus(provider.ApiBaseUrl.Length == 0
                    ? "Enter the API base URL and API key, then click Refresh to load models."
                    : string.Empty);
            }

            _settings.Model = ModelComboBox.Text.Trim();

            CaptureAiSettingsSnapshot();
        }



        /// <summary>
        /// Shows only actionable model-load messages. The routine "Loaded N models" success line is
        /// hidden so the AI settings panel stays clean.
        /// </summary>
        private void ShowModelStatus(string? message)
        {
            var text = message?.Trim() ?? string.Empty;

            if (text.Length == 0 || text.StartsWith("Loaded ", StringComparison.OrdinalIgnoreCase))
            {
                ModelStatusText.Text = string.Empty;
                ModelStatusText.Visibility = Visibility.Collapsed;
                return;
            }

            ModelStatusText.Text = text;
            ModelStatusText.Visibility = Visibility.Visible;
        }

        private void SetBusy(bool busy)
        {
            _isBusy = busy;
            // A run happens in the background, so keep the normal pointer and leave history
            // browsing usable instead of showing a wait cursor over the whole window -
            // except while a window enumeration is in progress: it set the Wait cursor,
            // and an analysis starting mid-refresh must not wipe it before the list
            // finishes (the refresh's own SetBusy restores the arrow when it ends).
            if (!_isRefreshingWindows)
            {
                Cursor = System.Windows.Input.Cursors.Arrow;
            }

            // Auto mode locks inputs for its whole lifetime, not just while a capture is running.
            var autoOn = _autoTimer.IsEnabled;
            var lockInputs = busy || autoOn;
            var manualStop = busy && !autoOn;

            // Auto mode uses the same button as its stop control (pressed-in look while on),
            // but the capture icon stays enabled: pressing it while auto mode runs brings
            // the next capture forward to now.
            AnalyzeNowButton.IsEnabled = true;
            AnalyzeNowButton.ToolTip = autoOn
                ? (_isBusy ? "Capture now - queued after the current analysis" : "Capture now")
                : manualStop ? "Stop analysis" : "Capture & Analyze";
            RefreshWindowsButton.IsEnabled = !lockInputs && !_isRefreshingWindows;
            TargetWindowCombo.IsEnabled = !lockInputs;
            IndexComboBox.IsEnabled = !lockInputs;
            FocusDelaySlider.IsEnabled = !lockInputs;
            StrategyComboBox.IsEnabled = !lockInputs;
            AutoModeButton.IsEnabled = autoOn || !busy;
            EntryAlertPercentSlider.IsEnabled = !lockInputs;
            SilentAutoCaptureCheckBox.IsEnabled = !lockInputs;
            MinimizeToTrayCheckBox.IsEnabled = !lockInputs;
            CloseToTrayCheckBox.IsEnabled = !lockInputs;
            AutoStartCheckBox.IsEnabled = !lockInputs;
            RefreshIntervalTextBox.IsEnabled = !lockInputs;
            ProviderComboBox.IsEnabled = !lockInputs;
            ModelComboBox.IsEnabled = !lockInputs;
            RefreshModelsButton.IsEnabled = !lockInputs;
            ApiBaseUrlTextBox.IsEnabled = !lockInputs;
            ApiKeyBox.IsEnabled = !lockInputs;
            UpdateAiSettingsButtonsState();
            // Scrolling stays available so locked content can still be viewed.
            ResultsScrollViewer.IsEnabled = true;
        }

        /// <summary>
        /// Active look for toggle icon buttons (auto mode, newsfeed, menu, important):
        /// the glyph never changes - an active button's whole face is highlighted
        /// (bright gray fill, white border, nudged down 1px), clearly lighter than the
        /// hover and pressed shades in BaseButtonStyle. Releasing clears the local
        /// colours so the normal rest/hover/pressed style triggers apply again.
        /// </summary>
        private static void SetToggleButtonPressed(Button button, bool pressed)
        {
            if (pressed)
            {
                button.Background = BrushFromHex("#666666");
                button.BorderBrush = BrushFromHex("#FFFFFF");
            }
            else
            {
                button.ClearValue(Control.BackgroundProperty);
                button.ClearValue(Control.BorderBrushProperty);
            }

            if (button.RenderTransform is not TranslateTransform transform)
            {
                transform = new TranslateTransform();
                button.RenderTransform = transform;
            }
            transform.Y = pressed ? 1 : 0;
        }

        private void StartAutoUi()
        {
            // Same glyph while active; the pressed-in look shows auto mode is on
            // (pressing the button again stops it).
            AutoModeButton.Content = AutoModeGlyph;
            AutoModeButton.ToolTip = "Stop auto mode";
            SetToggleButtonPressed(AutoModeButton, pressed: true);
        }

        private void StopAuto()
        {
            _autoTimer.Stop();
            _countdownTimer.Stop();
            _nextRunAt = null;
            _autoRunNowRequested = false;
            _forceAutoCapture = false;

            // Put the chart and news windows back exactly where the user had them before auto mode.
            WindowCaptureService.EndAutoModeSession();

            SetBusy(_isBusy);
            UpdateScheduleUi();
            SetStatus("Auto mode stopped.");
        }

        private void UpdateScheduleUi()
        {
            if (_autoTimer.IsEnabled)
            {
                StartAutoUi();
            }
            else
            {
                AutoModeButton.Content = AutoModeGlyph;
                AutoModeButton.ToolTip = "Auto mode";
                SetToggleButtonPressed(AutoModeButton, pressed: false);
            }

            UpdateCountdownText();
        }

        private void UpdateCountdownText()
        {
            // While an analysis is running only the AI timeout countdown is shown;
            // the next-capture countdown resumes once the run finishes.
            if (_isBusy)
            {
                NextRunText.Visibility = Visibility.Collapsed;
                return;
            }

            NextRunText.Visibility = Visibility.Visible;

            if (!_autoTimer.IsEnabled)
            {
                NextRunText.Text = "Next run: -";
                NextRunText.Foreground = CountdownIdleBrush;
                return;
            }

            NextRunText.Foreground = CountdownActiveBrush;

            // Outside market hours the next capture waits for the next open, so show that
            // countdown instead of the interval that is currently armed.
            if (!MarketTimeService.IsMarketOpen(_selectedIndex))
            {
                var nextOpenUtc = MarketTimeService.GetNextMarketOpenUtc(_selectedIndex, DateTime.UtcNow);
                if (!nextOpenUtc.HasValue)
                {
                    NextRunText.Text = "Next capture: market hours unavailable";
                    return;
                }

                var openLocal = MarketTimeService.ToMarketLocalTime(_selectedIndex, nextOpenUtc.Value);
                var wait = nextOpenUtc.Value - DateTime.UtcNow;
                NextRunText.Text =
                    $"Next capture when market opens in {FormatCountdown(wait)} "
                    + $"({openLocal:HH:mm} {_selectedIndex.TimeZoneAbbreviation})";
                return;
            }

            if (!_nextRunAt.HasValue)
            {
                NextRunText.Text = "Next capture: pending";
                return;
            }

            var seconds = Math.Ceiling((_nextRunAt.Value - DateTime.Now).TotalSeconds);
            NextRunText.Text = seconds <= 0
                ? "Next capture: now"
                : $"Next capture in {seconds:0}s";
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

        private void SetStatus(string message, bool isError = false)
        {
            StatusText.Text = message;
            StatusText.Foreground = isError ? ErrorBrush : CountdownIdleBrush;
        }

        private void UpdatePreview(byte[] png)
        {
            _lastImageBytes = png;
            PreviewImage.Source = CreateBitmapImage(png, PreviewDecodePixelWidth);
            PreviewPlaceholder.Visibility = Visibility.Collapsed;
        }

        /// <summary>
        /// Blocks key presses and mouse-button/wheel input for the duration of the snapshot phase.
        /// Pointer movement stays live so the cursor does not freeze. One snapshot takes about one
        /// focus delay. Background buffer and silent captures do not take focus, so they need no freeze.
        /// </summary>
        private InputBlocker? CreateCaptureInputFreeze(bool willCapture)
        {
            if (!willCapture || IsSilentCaptureActive || _settings.CaptureMode != CaptureMode.ForegroundScreen)
            {
                return null;
            }

            return _settings.FocusDelayMs > 0
                ? new InputBlocker(TimeSpan.FromMilliseconds(_settings.FocusDelayMs))
                : null;
        }

        /// <summary>
        /// Captures one window. Auto mode uses the silent window-buffer path: its chart
        /// window is recorded and parked at the desktop edge once, kept active there for the
        /// whole session, and restored when auto mode stops or the app exits. A silent capture
        /// failure is reported as a failed run instead of falling back to a visible capture that
        /// would steal focus.
        /// </summary>
        private async Task<CaptureResult> CaptureTargetAsync(
            WindowInfo target,
            CancellationToken cancellationToken)
        {
            if (IsSilentCaptureActive)
            {
                SetStatus($"Capturing {target.Title} silently from its window buffer…");

                // Auto mode parks its target windows once and keeps them at the desktop edge for
                // the whole session, so they stay active and keep fetching data between captures.
                _captureService.ParkForAutoMode(target);

                return await _captureService.CaptureSilentlyAsync(
                    target,
                    _settings.FocusDelayMs,
                    cancellationToken);
            }

            var backgroundCapture = _settings.CaptureMode == CaptureMode.PrintWindow;
            SetStatus(backgroundCapture
                ? $"Capturing {target.Title} from its window buffer…"
                : $"Capturing {target.Title} - waiting for it to finish painting…");

            return await _captureService.CaptureAsync(
                target,
                _settings.CaptureMode,
                bringToFront: !backgroundCapture,
                true,
                _settings.FocusDelayMs,
                cancellationToken);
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
            PreviewPlaceholder.Text = "Capturing chart…";
            PreviewPlaceholder.Visibility = Visibility.Visible;

            RenderSignals(new[] { "Scanning…" }, null);
            TrendText.Text = "Analyzing…";
            ReversalText.Text = "Working…";
            SwingTimeframeText.Text = "Reversal TF: 1H";
            TimeframeText.Text = "Working…";
            SwingHorizonText.Text = "Horizon…";
            PriceText.Text = "Price: -";
            SummaryText.Text = "Capturing the chart and waiting for the AI analysis…";
            RecommendationText.Text = string.Empty;
            NewsContextText.Text = "…";

            EvidenceList.ItemsSource = Array.Empty<string>();
            IndicatorsList.ItemsSource = Array.Empty<string>();
            VisibleTimeframesList.ItemsSource = Array.Empty<TimeframeDisplayItem>();
            SupportList.ItemsSource = Array.Empty<string>();
            ResistanceList.ItemsSource = Array.Empty<string>();

            ShowPredictionInProgress();

            TrendBadge.Background = BrushFromHex("#333333");
            ReversalBadge.Background = BrushFromHex("#333333");
        }

        private void ResetVerdict()
        {
            RenderSignals(Array.Empty<string>(), null);
            TrendText.Text = "No analysis yet";
            ReversalText.Text = "-";
            SwingTimeframeText.Text = "Reversal TF: 1H";
            TimeframeText.Text = "Chart TF: -";
            SwingHorizonText.Text = "Horizon: -";
            PriceText.Text = "Price: -";
            SummaryText.Text = "Capture a chart to begin.";
            RecommendationText.Text = string.Empty;
            NewsContextText.Text = string.Empty;

            EvidenceList.ItemsSource = Array.Empty<string>();
            IndicatorsList.ItemsSource = Array.Empty<string>();
            VisibleTimeframesList.ItemsSource = Array.Empty<TimeframeDisplayItem>();
            SupportList.ItemsSource = Array.Empty<string>();
            ResistanceList.ItemsSource = Array.Empty<string>();

            ResetPredictionDisplay();

            TrendBadge.Background = BrushFromHex("#333333");
            ReversalBadge.Background = BrushFromHex("#333333");
        }

        private void DisplayResult(AnalysisResult result)
        {
            RenderSignals(result.PossibleSignals, result.SignalBias);

            var confidence = string.IsNullOrWhiteSpace(result.TrendConfidence)
                ? "confidence n/a"
                : result.TrendConfidence.Trim();
            TrendText.Text = $"{result.TrendNormalized} · {confidence}";

            var reversalTf = new[] { result.DecisionTimeframe, result.ReversalTimeframe }
                .FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim() ?? "1H";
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

            if (!string.IsNullOrWhiteSpace(result.ReversalProbability))
            {
                ReversalText.Text += $" ({result.ReversalProbability})";
            }

            TrendBadge.Background = BrushFromHex(result.TrendNormalized switch
            {
                "Bullish" => "#166534",
                "Bearish" => "#991B1B",
                "Sideways" => "#444444",
                _ => "#333333"
            });

            ReversalBadge.Background = BrushFromHex(result.ReversalNormalized switch
            {
                "Bullish reversal" => "#166534",
                "Bearish reversal" => "#991B1B",
                "Reversal warning" => "#444444",
                _ => "#333333"
            });

            SummaryText.Text = result.Summary;
            RecommendationText.Text = result.Recommendation;
            NewsContextText.Text = OrDash(result.NewsContext);

            EvidenceList.ItemsSource = WithPlaceholder(result.Evidence, "No evidence returned.");
            IndicatorsList.ItemsSource = WithPlaceholder(result.Indicators, "No indicators identified.");
            VisibleTimeframesList.ItemsSource = BuildTimeframeItems(result);
            SupportList.ItemsSource = WithPlaceholder(result.SupportLevels, "Not visible.");
            ResistanceList.ItemsSource = WithPlaceholder(result.ResistanceLevels, "Not visible.");

            ApplyPredictionDisplay(result);
        }

        /// <summary>
        /// Renders the prediction panel: one green BULL segment and one red BEAR segment in the
        /// probability bar, each with a column listing its continuation/reversal split and the
        /// targets of every setup on that side.
        /// </summary>
        private void ApplyPredictionDisplay(AnalysisResult result)
        {
            var items = BuildPredictionSideDisplayItems(result);

            UpdatePredictionHeader();
            RenderPredictionSummary(items);
            RenderPredictionColumns(items);
            RenderPredictionBar(items);
            PredictionEmptyText.Text = "No major prediction above 10%.";
            PredictionEmptyText.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void ShowPredictionInProgress()
        {
            UpdatePredictionHeader();
            RenderPredictionSummary(Array.Empty<PredictionSideDisplayItem>());
            RenderPredictionColumns(Array.Empty<PredictionSideDisplayItem>());
            RenderPredictionPlaceholderBar(BrushFromHex("#333333"));
            PredictionEmptyText.Text = "Analyzing…";
            PredictionEmptyText.Visibility = Visibility.Visible;
        }

        private void ResetPredictionDisplay()
        {
            UpdatePredictionHeader();
            RenderPredictionSummary(Array.Empty<PredictionSideDisplayItem>());
            RenderPredictionColumns(Array.Empty<PredictionSideDisplayItem>());
            RenderPredictionPlaceholderBar(BrushFromHex("#2A2A2A"));
            PredictionEmptyText.Text = "Capture a chart to begin.";
            PredictionEmptyText.Visibility = Visibility.Visible;
        }

        private void UpdatePredictionHeader()
        {
            if (PredictionHeader is null || StrategyComboBox is null) return;
            PredictionHeader.Text = $"PREDICTION ({GetSelectedStrategy()})";
        }

        /// <summary>
        /// Renders the legend row above the probability bar: the direction icon, side name and
        /// total chance for each side, with the bullish side on the left and the bearish side on
        /// the right, positioned over its share of the bar.
        /// </summary>
        private void RenderPredictionSummary(IReadOnlyList<PredictionSideDisplayItem> items)
        {
            PredictionSummaryGrid.Children.Clear();
            PredictionSummaryGrid.ColumnDefinitions.Clear();
            if (items.Count == 0) return;

            for (var i = 0; i < items.Count; i++)
            {
                var item = items[i];
                PredictionSummaryGrid.ColumnDefinitions.Add(new ColumnDefinition
                {
                    Width = new GridLength(Math.Max(item.Probability, 1d), GridUnitType.Star)
                });

                var alignment = items.Count == 1
                    ? HorizontalAlignment.Left
                    : i == 0 ? HorizontalAlignment.Left
                    : i == items.Count - 1 ? HorizontalAlignment.Right
                    : HorizontalAlignment.Center;

                var text = new TextBlock
                {
                    Foreground = item.AccentBrush,
                    FontSize = 13,
                    FontWeight = FontWeights.Bold,
                    TextWrapping = TextWrapping.Wrap,
                    HorizontalAlignment = alignment,
                    TextAlignment = alignment switch
                    {
                        HorizontalAlignment.Right => TextAlignment.Right,
                        HorizontalAlignment.Center => TextAlignment.Center,
                        _ => TextAlignment.Left
                    },
                    Margin = new Thickness(0, 0, alignment == HorizontalAlignment.Right ? 0 : 10, 0)
                };

                // Trend-up for bulls, down arrow for bears, matching the prediction mock.
                if (item.Icon.Length > 0)
                {
                    text.Inlines.Add(new Run(item.Icon + "  ")
                    {
                        FontFamily = new FontFamily("Segoe MDL2 Assets"),
                        FontSize = 14
                    });
                }
                text.Inlines.Add(new Run(item.Label + " "));
                text.Inlines.Add(new Run(item.PercentText));

                Grid.SetColumn(text, i);
                PredictionSummaryGrid.Children.Add(text);
            }
        }

        private void RenderPredictionBar(IReadOnlyList<PredictionSideDisplayItem> items)
        {
            PredictionBarGrid.Children.Clear();
            PredictionBarGrid.ColumnDefinitions.Clear();
            if (items.Count == 0) return;

            for (var i = 0; i < items.Count; i++)
            {
                var item = items[i];
                PredictionBarGrid.ColumnDefinitions.Add(new ColumnDefinition
                {
                    Width = new GridLength(Math.Max(item.Probability, 1d), GridUnitType.Star)
                });

                var isFirst = i == 0;
                var isLast = i == items.Count - 1;
                var segment = new Border
                {
                    Background = item.BarBrush,
                    CornerRadius = new CornerRadius(
                        isFirst ? 8 : 0,
                        isLast ? 8 : 0,
                        isLast ? 8 : 0,
                        isFirst ? 8 : 0),
                    Margin = new Thickness(0, 0, isLast ? 0 : 1, 0)
                };

                Grid.SetColumn(segment, i);
                PredictionBarGrid.Children.Add(segment);
            }
        }

        private void RenderPredictionPlaceholderBar(Brush brush)
        {
            PredictionBarGrid.Children.Clear();
            PredictionBarGrid.ColumnDefinitions.Clear();
            PredictionBarGrid.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = new GridLength(1, GridUnitType.Star)
            });

            var segment = new Border
            {
                Background = brush,
                CornerRadius = new CornerRadius(8)
            };
            Grid.SetColumn(segment, 0);
            PredictionBarGrid.Children.Add(segment);
        }

        /// <summary>
        /// Renders one column per scenario side side by side. The columns are equal width, and
        /// every target card joins one shared row height so a reason that wraps onto a second
        /// line does not leave the other cards uneven. Card content is vertically centred.
        /// </summary>
        private void RenderPredictionColumns(IReadOnlyList<PredictionSideDisplayItem> items)
        {
            PredictionColumnsGrid.Children.Clear();
            PredictionColumnsGrid.ColumnDefinitions.Clear();
            PredictionColumnsGrid.RowDefinitions.Clear();
            if (items.Count == 0) return;

            // A single row header holds each side's continuation/reversal split. Every card
            // row below it uses the same shared-size group, so all cards take the tallest
            // card's height regardless of how many lines their reason needs.
            Grid.SetIsSharedSizeScope(PredictionColumnsGrid, true);
            PredictionColumnsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var maxTargets = items.Max(item => item.Targets.Count);
            for (var row = 0; row < maxTargets; row++)
            {
                PredictionColumnsGrid.RowDefinitions.Add(new RowDefinition
                {
                    Height = GridLength.Auto,
                    SharedSizeGroup = "PredictionTargetCard"
                });
            }

            for (var i = 0; i < items.Count; i++)
            {
                var item = items[i];
                PredictionColumnsGrid.ColumnDefinitions.Add(new ColumnDefinition
                {
                    Width = new GridLength(1, GridUnitType.Star)
                });

                // The first column hugs the left edge and the last hugs the right edge; columns
                // in between are centred. The cards themselves always fill their equal-width
                // column.
                var alignment = items.Count == 1
                    ? HorizontalAlignment.Left
                    : i == 0 ? HorizontalAlignment.Left
                    : i == items.Count - 1 ? HorizontalAlignment.Right
                    : HorizontalAlignment.Center;
                var textAlign = alignment switch
                {
                    HorizontalAlignment.Right => TextAlignment.Right,
                    HorizontalAlignment.Center => TextAlignment.Center,
                    _ => TextAlignment.Left
                };

                // Even gaps between columns so equal-width cards stay exactly equal.
                var leftMargin = items.Count <= 1 || i == 0 ? 0 : 6;
                var rightMargin = items.Count <= 1 || i == items.Count - 1 ? 0 : 6;

                // Continuation and reversal setups on this side, with their own shares. The
                // BULL/BEAR heading already appears in the legend above the bar, so it is not
                // repeated here.
                if (item.CompositionText.Length > 0)
                {
                    var composition = new TextBlock
                    {
                        Text = item.CompositionText,
                        Foreground = BrushFromHex("#888888"),
                        FontSize = 10.5,
                        TextWrapping = TextWrapping.Wrap,
                        TextAlignment = textAlign,
                        Margin = new Thickness(leftMargin, 0, rightMargin, 6)
                    };
                    Grid.SetRow(composition, 0);
                    Grid.SetColumn(composition, i);
                    PredictionColumnsGrid.Children.Add(composition);
                }

                for (var t = 0; t < item.Targets.Count; t++)
                {
                    var card = CreatePredictionTargetCard(item.Targets[t], item.AccentBrush);
                    card.Margin = new Thickness(leftMargin, 0, rightMargin, 8);
                    Grid.SetRow(card, t + 1);
                    Grid.SetColumn(card, i);
                    PredictionColumnsGrid.Children.Add(card);
                }
            }
        }

        /// <summary>
        /// The scenarios the prediction panel can show, taken from the AI's predictions list.
        /// Fraction probabilities (0.55) are scaled to percent, and scenarios at or below the 10%
        /// visibility floor are dropped, so anything built from this list matches exactly what
        /// the user sees. The scenarios are projected into local copies: scaling the stored
        /// scenario in place used to mutate the AnalysisResult kept in history, so the stored
        /// probabilities no longer matched what the AI actually returned.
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

        private List<PredictionSideDisplayItem> BuildPredictionSideDisplayItems(AnalysisResult result)
        {
            var scenarios = GetDisplayablePredictionScenarios(result);

            // Group the scenarios by direction: all bull setups form the green left segment and
            // all bear setups the red right segment. Continuation/reversal shares and targets
            // are combined within their side.
            var parsed = scenarios
                .Select(scenario =>
                {
                    var label = NormalizePredictionLabel(scenario.Label);
                    return (
                        Label: label,
                        Probability: Math.Clamp(scenario.Probability ?? 0m, 0m, 100m),
                        Scenario: scenario,
                        Side: ScenarioSide(label));
                })
                .Where(entry => entry.Probability > 10m)
                .ToList();

            var items = new List<PredictionSideDisplayItem>();
            foreach (var side in new[] { 0, 2, 1 })
            {
                var group = parsed
                    .Where(entry => entry.Side == side)
                    .OrderByDescending(entry => entry.Probability)
                    .ToList();
                if (group.Count == 0) continue;

                var probability = group.Sum(entry => entry.Probability);
                var (barBrush, accentBrush) = side switch
                {
                    0 => (BrushFromHex("#22C55E"), BrushFromHex("#22C55E")),
                    2 => (BrushFromHex("#EF4444"), BrushFromHex("#EF4444")),
                    _ => PredictionBrushes(group[0].Label)
                };

                items.Add(new PredictionSideDisplayItem
                {
                    Label = side switch
                    {
                        0 => "BULL",
                        2 => "BEAR",
                        _ => group[0].Label
                    },
                    Icon = side switch
                    {
                        0 => "\uEAFC",   // Market: rising trend arrow
                        2 => "\uE74B",   // Down arrow
                        _ => string.Empty
                    },
                    Probability = (double)probability,
                    PercentText = $"{probability:0.#}%",
                    CompositionText = BuildPredictionCompositionText(group),
                    Targets = BuildPredictionTargets(group),
                    BarBrush = barBrush,
                    AccentBrush = accentBrush
                });
            }

            return items;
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

        /// <summary>
        /// Summarises how a side's probability is split between reversal and continuation
        /// setups, e.g. "(38% Reversal / 17% Continuation)".
        /// </summary>
        private static string BuildPredictionCompositionText(
            IReadOnlyList<(string Label, decimal Probability, PredictionScenario Scenario, int Side)> group)
        {
            var parts = new List<(string Kind, decimal Total)>();
            foreach (var kind in new[] { "Reversal", "Continuation" })
            {
                var total = group
                    .Where(entry => PredictionScenarioKind(entry.Label) == kind)
                    .Sum(entry => entry.Probability);
                if (total > 0m) parts.Add((kind, total));
            }

            if (parts.Count == 0) return string.Empty;
            if (parts.Count == 1) return $"({parts[0].Kind})";
            return "(" + string.Join(" / ", parts.Select(part => $"{part.Total:0.#}% {part.Kind}")) + ")";
        }

        /// <summary>
        /// Collects the targets of every setup on one side, keeping the first occurrence of a
        /// price so a target shared by the reversal and continuation setups is listed once.
        /// </summary>
        private static List<PredictionTargetDisplayItem> BuildPredictionTargets(
            IReadOnlyList<(string Label, decimal Probability, PredictionScenario Scenario, int Side)> group)
        {
            var targets = new List<PredictionTargetDisplayItem>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var entry in group)
            {
                AddTarget(entry.Scenario.Target1, entry.Scenario.Target1Probability, entry.Scenario.Target1Reason);
                AddTarget(entry.Scenario.Target2, entry.Scenario.Target2Probability, entry.Scenario.Target2Reason);
            }

            return targets;

            void AddTarget(string? target, decimal? probability, string? reason)
            {
                var price = FormatTargetPrice(target);
                if (price.Length == 0) return;

                var key = TryParsePrice(target)?.ToString("0.####", CultureInfo.InvariantCulture)
                    ?? price.ToLowerInvariant();
                if (!seen.Add(key)) return;

                targets.Add(new PredictionTargetDisplayItem
                {
                    PriceText = price,
                    ProbabilityText = probability.HasValue ? $"({probability.Value:0.#}% probability)" : string.Empty,
                    ReasonText = CleanTargetReason(reason)
                });
            }
        }

        /// <summary>
        /// Builds the card that shows one target: price, chance pill and the short reason
        /// describing the chart feature behind it, with the side's accent bar on the left.
        /// </summary>
        private Border CreatePredictionTargetCard(PredictionTargetDisplayItem target, Brush accent)
        {
            var details = new StackPanel();

            var titleRow = new WrapPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };
            titleRow.Children.Add(new TextBlock
            {
                Text = target.PriceText,
                Foreground = BrushFromHex("#F2F2F2"),
                FontSize = 14,
                FontWeight = FontWeights.Bold,
                VerticalAlignment = VerticalAlignment.Center
            });

            if (target.ProbabilityText.Length > 0)
            {
                titleRow.Children.Add(new Border
                {
                    Background = AccentTint(accent, 0x24),
                    BorderBrush = AccentTint(accent, 0x55),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(9),
                    Padding = new Thickness(8, 2, 8, 2),
                    Margin = new Thickness(8, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock
                    {
                        Text = target.ProbabilityText,
                        Foreground = accent,
                        FontSize = 10,
                        FontWeight = FontWeights.SemiBold
                    }
                });
            }

            details.Children.Add(titleRow);

            if (target.ReasonText.Length > 0)
            {
                details.Children.Add(new TextBlock
                {
                    Text = target.ReasonText,
                    Foreground = BrushFromHex("#A0A0A0"),
                    FontSize = 11,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 4, 0, 0)
                });
            }

            var accentBar = new Border
            {
                Width = 3,
                Background = accent,
                CornerRadius = new CornerRadius(1.5),
                Margin = new Thickness(0, 1, 10, 1)
            };

            var content = new Grid { VerticalAlignment = VerticalAlignment.Center };
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            content.Children.Add(accentBar);
            Grid.SetColumn(details, 1);
            content.Children.Add(details);

            return new Border
            {
                Background = BrushFromHex("#1C1C1C"),
                BorderBrush = BrushFromHex("#2F2F2F"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, 0, 0, 8),
                Child = content
            };
        }

        private static string CleanTargetReason(string? reason)
        {
            var value = reason?.Trim() ?? string.Empty;
            if (value.Length == 0 || !IsReadableTarget(value)) return string.Empty;
            return value.TrimEnd('.', ' ', ',');
        }

        private static SolidColorBrush AccentTint(Brush accent, byte alpha)
        {
            var color = accent is SolidColorBrush solid
                ? solid.Color
                : Color.FromRgb(0x88, 0x88, 0x88);
            var tint = new SolidColorBrush(Color.FromArgb(alpha, color.R, color.G, color.B));
            tint.Freeze();
            return tint;
        }

        private static string PredictionScenarioKind(string label)
        {
            var lower = label.ToLowerInvariant();
            if (lower.Contains("revers")) return "Reversal";
            if (lower.Contains("continu")) return "Continuation";
            return string.Empty;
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

        private static (Brush Bar, Brush Accent) PredictionBrushes(string label)
        {
            var lower = label.ToLowerInvariant();
            var isReversal = lower.Contains("revers");

            if (lower.Contains("bull"))
            {
                return isReversal
                    ? (BrushFromHex("#4ADE80"), BrushFromHex("#4ADE80"))
                    : (BrushFromHex("#22C55E"), BrushFromHex("#22C55E"));
            }

            if (lower.Contains("bear"))
            {
                return isReversal
                    ? (BrushFromHex("#F87171"), BrushFromHex("#F87171"))
                    : (BrushFromHex("#EF4444"), BrushFromHex("#EF4444"));
            }

            return (BrushFromHex("#888888"), BrushFromHex("#888888"));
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

        private static decimal? TryParsePrice(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;

            var match = Regex.Match(value.Replace(",", string.Empty), @"-?\d+(?:\.\d+)?");
            return match.Success
                   && decimal.TryParse(match.Value, NumberStyles.Any, CultureInfo.InvariantCulture, out var price)
                ? price
                : null;
        }

        private static List<TimeframeDisplayItem> BuildTimeframeItems(AnalysisResult result)
        {
            var items = result.VisibleTimeframes
                .Where(timeframe => !string.IsNullOrWhiteSpace(timeframe))
                .Select(timeframe => new TimeframeDisplayItem { Text = timeframe.Trim() })
                .ToList();

            if (items.Count == 0)
            {
                items.Add(new TimeframeDisplayItem { Text = "Not visible." });
            }

            var decision = result.DecisionTimeframe?.Trim();
            if (string.IsNullOrWhiteSpace(decision)
                || decision.Equals("not visible", StringComparison.OrdinalIgnoreCase))
            {
                return items;
            }

            var existing = items.FirstOrDefault(item =>
                item.Text.Equals(decision, StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
            {
                existing.Text = $"{existing.Text} (swing decision)";
                existing.IsDecision = true;
            }
            else
            {
                items.Add(new TimeframeDisplayItem
                {
                    Text = $"{decision} (swing decision)",
                    IsDecision = true
                });
            }

            return items;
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

            // Highlight this app in the taskbar without changing the window state or stealing focus.
            AlertAppWindow();

            var best = hits[0];
            var extra = hits.Count > 1 ? $" (+{hits.Count - 1} more)" : string.Empty;
            SetStatus(
                $"{best.Side} target at {best.Probability:0.#}% probability (alert {threshold}%+){extra}"
                + " - ChartAnalysis highlighted in the taskbar.");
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
                var color = item.Contains("bear", StringComparison.OrdinalIgnoreCase) ? "#F87171"
                          : item.Contains("bull", StringComparison.OrdinalIgnoreCase) ? "#4ADE80"
                          : "#D0D0D0";

                var badge = new Border
                {
                    Style = (Style)FindResource("Badge"),
                    Background = BrushFromHex("#1C1C1C"),
                    Child = new TextBlock
                    {
                        Text = item,
                        Foreground = BrushFromHex(color),
                        FontWeight = FontWeights.SemiBold,
                        TextWrapping = TextWrapping.Wrap
                    }
                };

                SignalBadgesPanel.Children.Add(badge);
            }
        }

        private static string OrDash(string? value) => string.IsNullOrWhiteSpace(value) ? "-" : value.Trim();

        private static IEnumerable<string> WithPlaceholder(List<string> values, string placeholder)
        {
            return values is { Count: > 0 } ? values : new[] { placeholder };
        }

        /// <summary>
        /// Renders one history entry as the plain-text report used by Copy analysis and the
        /// TXT save option: the same fields the verdict and details cards show, laid out with
        /// section headers, ending on the standing not-financial-advice line. Static like the
        /// other render helpers so it cannot touch UI state - the caller picks the entry.
        /// </summary>
        private static string BuildAnalysisReportText(AnalysisHistoryEntry entry)
        {
            var result = entry.Result;
            var builder = new StringBuilder();

            builder.AppendLine("CHART ANALYSIS REPORT");
            builder.AppendLine($"Captured: {entry.Timestamp.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}");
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

            // Same fallback the verdict badge uses: the decision timeframe drives the call.
            var reversalTf = new[] { result.DecisionTimeframe, result.ReversalTimeframe }
                .FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim() ?? "1H";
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
        }

        private sealed class PredictionSideDisplayItem
        {
            public string Label { get; init; } = string.Empty;
            public string Icon { get; init; } = string.Empty;
            public string PercentText { get; init; } = string.Empty;
            public string CompositionText { get; init; } = string.Empty;
            public IReadOnlyList<PredictionTargetDisplayItem> Targets { get; init; } = Array.Empty<PredictionTargetDisplayItem>();
            public double Probability { get; init; }
            public Brush BarBrush { get; init; } = null!;
            public Brush AccentBrush { get; init; } = null!;
        }

        private sealed class PredictionTargetDisplayItem
        {
            public string PriceText { get; init; } = string.Empty;
            public string ProbabilityText { get; init; } = string.Empty;
            public string ReasonText { get; init; } = string.Empty;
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
