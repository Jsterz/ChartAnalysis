using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using ChartAnalysis.Models;
using ChartAnalysis.Services;

namespace ChartAnalysis.Controls;

/// <summary>
/// Chart card hosting <see cref="CandlestickChart"/> with timeframe pills, indicator toggles,
/// live quote updates and status text. All UI state is owned and updated on the UI thread.
/// </summary>
public partial class ChartView : UserControl
{
    private const int RequestTimeoutSeconds = 20;
    private const int LiveBadgeMinutes = 20;
    private const int MaxAutoRetryCount = 2;

    /// <summary>Delay before automatically retrying a failed chart load.</summary>
    internal static TimeSpan AutoRetryDelay => TimeSpan.FromSeconds(3);

    private readonly ChartDataService _dataService = new();
    private readonly ChartSeriesCache _seriesCache = new();
    private readonly DispatcherTimer _liveTimer;
    private readonly DispatcherTimer _retryTimer;
    private TimeSpan _refreshInterval = TimeSpan.FromSeconds(60);

    private MarketIndex? _market;
    private ChartSymbol _symbol = new(string.Empty, string.Empty, string.Empty, string.Empty, string.Empty);
    private ChartSeries? _series;
    private ChartRenderData? _renderData;
    private ChartTimeframe _timeframe = ChartTimeframe.OneDay;
    private ChartRenderOptions _options = new(true, true, true);
    private string? _fixedTimeframeLabel;

    private bool _syncingTimeframes;
    private bool _syncingToggles;
    private bool _refreshing;
    private bool _liveTickInFlight;
    private bool _lastLoadFailed;
    private int _requestId;
    private int _autoRetries;
    private CancellationTokenSource? _loadCts;
    private DateTime? _lastSeriesAt;
    private DateTime? _lastFullLoadAt;

    public ChartView()
    {
        InitializeComponent();

        _liveTimer = new DispatcherTimer { Interval = _refreshInterval };
        _liveTimer.Tick += LiveTimer_Tick;

        _retryTimer = new DispatcherTimer();
        _retryTimer.Tick += RetryTimer_Tick;

        var timeframeStyle = FindResource("ChartTimeframeButtonStyle") as Style;
        _syncingTimeframes = true;
        try
        {
            foreach (var timeframe in ChartTimeframes.All)
            {
                var button = new RadioButton
                {
                    Content = ChartTimeframes.Label(timeframe),
                    Tag = timeframe,
                    GroupName = "ChartTimeframes",
                    Style = timeframeStyle,
                };
                button.Checked += TimeframeButton_Checked;
                if (timeframe == ChartTimeframe.OneDay) button.IsChecked = true;
                TimeframePanel.Children.Add(button);
            }
        }
        finally
        {
            _syncingTimeframes = false;
        }
    }

    public ChartSymbol CurrentSymbol => _symbol;

    public ChartTimeframe CurrentTimeframe => _timeframe;

    public ChartRenderOptions CurrentOptions => _options;

    /// <summary>
    /// True only when a market has been configured and its cash session is closed.
    /// With no market set the view keeps its original always-refresh behaviour.
    /// </summary>
    public bool IsMarketClosed => _market is not null && !MarketTimeService.IsMarketOpen(_market);

    public void SetMarket(MarketIndex index)
    {
        ArgumentNullException.ThrowIfNull(index);
        _market = index;
    }

    public event EventHandler<ChartTimeframe>? TimeframeChanged;

    public event EventHandler<ChartRenderOptions>? OptionsChanged;

    public event EventHandler<string>? StatusChanged;

    public void SetSymbol(ChartSymbol symbol)
    {
        ArgumentNullException.ThrowIfNull(symbol);

        _autoRetries = 0;
        _retryTimer.Stop();
        _symbol = symbol;
        _series = null;
        _renderData = null;
        _lastSeriesAt = null;
        _lastFullLoadAt = null;
        _lastLoadFailed = false;
        SymbolTitleText.Text = symbol.DisplayName;
        UpdateSubtitle();
        HeaderChanged?.Invoke(this, EventArgs.Empty);

        if (string.IsNullOrWhiteSpace(symbol.Key))
        {
            _loadCts?.Cancel();
            Chart.Clear();
            ClearPriceHeader();
            LiveBadge.Visibility = Visibility.Collapsed;
            SetStatus("Select a stock to load its chart.");
            return;
        }

        if (IsMarketClosed && TryShowCachedSeries(symbol, _timeframe))
        {
            return;
        }

        _ = RefreshAsync(force: true);
    }

    public void SetPaneMode(string timeframeLabel)
    {
        SetCompactMode();
        HeaderRow.Visibility = Visibility.Collapsed;
        PaneLabelText.Text = timeframeLabel;
        PaneLabelText.Visibility = Visibility.Visible;
    }

    public void SetCompactMode()
    {
        ChartRefreshButton.Visibility = Visibility.Collapsed;
        ToolbarRow.Visibility = Visibility.Collapsed;
        ChartStatusText.Visibility = Visibility.Collapsed;
    }

    public string DisplayName => string.IsNullOrWhiteSpace(_symbol.DisplayName) ? "Chart" : _symbol.DisplayName;

    public string DataSourceLabel => _series is null && _lastLoadFailed
        ? "Data source unavailable"
        : FormatSourceLabel(_series?.Source, _series?.IsIntraday ?? false);

    internal static string FormatSourceLabel(string? source, bool isIntraday)
    {
        if (string.IsNullOrWhiteSpace(source)) return "Data source pending";
        if (isIntraday && string.Equals(source, "Yahoo Finance", StringComparison.Ordinal))
        {
            return "Yahoo Finance (delayed)";
        }

        return source;
    }

    internal static bool IsDelayedSource(string? source, bool isIntraday)
    {
        return isIntraday
            && string.Equals(source, "Yahoo Finance", StringComparison.OrdinalIgnoreCase);
    }

    public string LastPriceDisplay => LastPriceText.Text;

    public string ChangeDisplay => ChangeText.Text;

    public Brush ChangeBrush => ChangeText.Foreground;

    public bool IsLive => LiveBadge.Visibility == Visibility.Visible;

    public event EventHandler? HeaderChanged;

    public void ConfigureFixedTimeframe(ChartTimeframe timeframe, string label)
    {
        _autoRetries = 0;
        _retryTimer.Stop();
        _fixedTimeframeLabel = label;
        TimeframePanel.Visibility = Visibility.Collapsed;

        _syncingTimeframes = true;
        try
        {
            foreach (var child in TimeframePanel.Children)
            {
                if (child is RadioButton { Tag: ChartTimeframe tag } button && tag == timeframe)
                {
                    button.IsChecked = true;
                    break;
                }
            }
        }
        finally
        {
            _syncingTimeframes = false;
        }

        if (_timeframe != timeframe)
        {
            _timeframe = timeframe;
            _series = null;
            _renderData = null;
            _lastSeriesAt = null;
            _lastFullLoadAt = null;
            _lastLoadFailed = false;
        }

        UpdateSubtitle();
        if (IsMarketClosed && TryShowCachedSeries(_symbol, _timeframe))
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(_symbol.Key))
        {
            _ = RefreshAsync(force: true);
        }
    }

    public void SetTimeframe(ChartTimeframe timeframe)
    {
        _autoRetries = 0;
        _retryTimer.Stop();
        _syncingTimeframes = true;
        try
        {
            foreach (var child in TimeframePanel.Children)
            {
                if (child is RadioButton { Tag: ChartTimeframe tag } button && tag == timeframe)
                {
                    button.IsChecked = true;
                    break;
                }
            }
        }
        finally
        {
            _syncingTimeframes = false;
        }

        if (_timeframe != timeframe)
        {
            // The old series belongs to the previous timeframe; never let it be
            // mistaken for fresh data while the new timeframe loads.
            _timeframe = timeframe;
            _series = null;
            _renderData = null;
            _lastSeriesAt = null;
            _lastFullLoadAt = null;
            _lastLoadFailed = false;
        }

        UpdateSubtitle();
        if (IsMarketClosed && TryShowCachedSeries(_symbol, _timeframe))
        {
            return;
        }

        _ = RefreshAsync(force: true);
    }

    public void SetOptions(ChartRenderOptions options)
    {
        _options = options;

        _syncingToggles = true;
        try
        {
            MaToggle.IsChecked = options.ShowMovingAverages;
            RsiToggle.IsChecked = options.ShowRsi;
            MacdToggle.IsChecked = options.ShowMacd;
        }
        finally
        {
            _syncingToggles = false;
        }

        RebuildRenderData();
    }

    /// <summary>
    /// Applies the shared Automatic refresh interval from General settings. Zero turns
    /// automatic chart updates off; any positive value sets the update cadence.
    /// </summary>
    public void SetRefreshInterval(TimeSpan interval)
    {
        if (interval < TimeSpan.Zero) interval = TimeSpan.Zero;

        _refreshInterval = interval;
        _liveTimer.Stop();
        if (_refreshInterval > TimeSpan.Zero)
        {
            _liveTimer.Interval = _refreshInterval;
            _liveTimer.Start();
        }
    }

    /// <summary>
    /// Marks the view as active or inactive. When <paramref name="active"/> is true any
    /// missing or stale data is loaded on demand; the live timer runs whenever an interval
    /// is configured, independent of the visible section.
    /// </summary>
    public void SetActive(bool active)
    {
        if (active) _ = RefreshIfStaleAsync();
    }

    public async Task RefreshIfStaleAsync()
    {
        if (string.IsNullOrWhiteSpace(_symbol.Key)) return;

        if (IsMarketClosed)
        {
            if (_series is null && !TryShowCachedSeries(_symbol, _timeframe))
            {
                await RefreshAsync(force: false);
            }

            return;
        }

        if (_series is null || IsSeriesStale(_lastSeriesAt, _refreshInterval, DateTime.UtcNow))
        {
            await RefreshAsync(force: false);
        }
    }

    internal static bool IsSeriesStale(DateTime? lastSeriesAtUtc, TimeSpan refreshInterval, DateTime utcNow)
    {
        return lastSeriesAtUtc is null
            || (refreshInterval > TimeSpan.Zero && utcNow - lastSeriesAtUtc.Value >= refreshInterval);
    }

    /// <summary>
    /// Returns <paramref name="current"/> only when it belongs to the requested symbol key
    /// and timeframe, so an incremental update can safely merge into it.
    /// </summary>
    internal static ChartSeries? KnownSeriesFor(ChartSeries? current, ChartSymbol symbol, ChartTimeframe timeframe)
    {
        if (current is null) return null;
        if (current.Timeframe != timeframe) return null;
        if (!string.Equals(current.Symbol, symbol.Key, StringComparison.Ordinal)) return null;
        return current;
    }

    public async Task RefreshAsync(bool force = false, bool forceFullRefresh = false)
    {
        if (string.IsNullOrWhiteSpace(_symbol.Key)) return;
        if (_refreshing && !force) return;

        var requestId = ++_requestId;
        var symbol = _symbol;
        var timeframe = _timeframe;
        var known = KnownSeriesFor(_series, symbol, timeframe);

        _retryTimer.Stop();

        var queueCts = new CancellationTokenSource();
        var previousCts = _loadCts;
        _loadCts = queueCts;
        if (previousCts is not null)
        {
            previousCts.Cancel();
            previousCts.Dispose();
        }

        _refreshing = true;
        SetStatus($"Loading {symbol.DisplayName} {ChartTimeframes.Label(timeframe)} chart…");

        try
        {
            // The scheduler serializes loads across panes; the request timeout only starts
            // once the scheduler grants the slot so queue wait time never counts against it.
            var series = await ChartLoadScheduler.Shared.RunAsync(
                ChartTimeframes.LoadPriority(timeframe),
                async token =>
                {
                    using var requestCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                    requestCts.CancelAfter(TimeSpan.FromSeconds(RequestTimeoutSeconds));
                    try
                    {
                        return await _dataService.GetSeriesUpdateAsync(symbol, timeframe, known, forceFullRefresh, requestCts.Token);
                    }
                    catch (OperationCanceledException) when (requestCts.IsCancellationRequested && !token.IsCancellationRequested)
                    {
                        return null;
                    }
                },
                queueCts.Token);

            if (requestId != _requestId
                || queueCts.IsCancellationRequested
                || !string.Equals(_symbol.Key, symbol.Key, StringComparison.Ordinal)
                || _timeframe != timeframe)
            {
                return;
            }

            if (series is null)
            {
                // Keep the chart currently on screen; retry shortly instead of blanking it.
                _lastLoadFailed = true;
                UpdateSubtitle();
                HeaderChanged?.Invoke(this, EventArgs.Empty);
                SetStatus(
                    $"Chart data unavailable for {symbol.DisplayName} {ChartTimeframes.Label(timeframe)} - retrying…",
                    danger: true);
                ScheduleAutoRetry(requestId);
                return;
            }

            _autoRetries = 0;
            _retryTimer.Stop();
            _lastLoadFailed = false;
            _series = series.WithDisplayName(symbol.DisplayName);
            _seriesCache.Store(symbol, timeframe, series);
            _lastSeriesAt = DateTime.UtcNow;
            _lastFullLoadAt = DateTime.UtcNow;
            _renderData = TechnicalIndicators.BuildRenderData(_series, _options);
            Chart.SetData(_renderData);

            if (_series.Bars.Count > 0)
            {
                UpdatePriceHeader(_series.Bars[^1].Close, _series.PreviousClose);
            }
            else
            {
                ClearPriceHeader();
            }

            var lastBarTime = _series.Bars.Count > 0 ? _series.Bars[^1].Time : (DateTime?)null;
            var showLive = _series.IsIntraday
                && lastBarTime is { } time
                && time >= DateTime.Now.AddMinutes(-LiveBadgeMinutes);
            LiveBadge.Visibility = showLive ? Visibility.Visible : Visibility.Collapsed;

            UpdateSubtitle();
            HeaderChanged?.Invoke(this, EventArgs.Empty);
            SetStatus($"Updated {DateTime.Now:HH:mm:ss} · {_series.Bars.Count} bars · {_series.Source}");
        }
        catch (OperationCanceledException) when (requestId != _requestId || queueCts.IsCancellationRequested)
        {
            // Superseded by a newer request or a symbol/timeframe change.
        }
        catch (Exception ex)
        {
            if (requestId != _requestId || queueCts.IsCancellationRequested) return;
            _lastLoadFailed = true;
            UpdateSubtitle();
            HeaderChanged?.Invoke(this, EventArgs.Empty);
            SetStatus($"Chart data unavailable: {ex.Message}", danger: true);
            ScheduleAutoRetry(requestId);
        }
        finally
        {
            queueCts.Dispose();
            if (requestId == _requestId)
            {
                _refreshing = false;
                if (ReferenceEquals(_loadCts, queueCts)) _loadCts = null;
            }
        }
    }

    /// <summary>
    /// Decides whether a failed load should be retried automatically. Retries happen only
    /// while the market is open, for the still-current request, and below the retry limit.
    /// </summary>
    internal static bool ShouldAutoRetry(bool marketOpen, bool superseded, int attempts)
    {
        return marketOpen && !superseded && attempts < MaxAutoRetryCount;
    }

    /// <summary>
    /// Decides whether a failed load with an empty pane (no series on screen yet) should
    /// schedule another auto-retry. Unlike <see cref="ShouldAutoRetry"/>, the attempt limit
    /// does not apply: the pane keeps retrying while the market is open until data arrives.
    /// </summary>
    internal static bool ShouldAutoRetryEmptyChart(bool marketOpen) => marketOpen;

    private void ScheduleAutoRetry(int requestId)
    {
        if (requestId != _requestId) return;
        var retry = _series is null
            ? ShouldAutoRetryEmptyChart(!IsMarketClosed)
            : ShouldAutoRetry(!IsMarketClosed, superseded: false, _autoRetries);
        if (!retry) return;

        _autoRetries++;
        _retryTimer.Stop();
        _retryTimer.Interval = AutoRetryDelay;
        _retryTimer.Start();
    }

    private void RetryTimer_Tick(object? sender, EventArgs e)
    {
        _retryTimer.Stop();
        if (_refreshing) return;
        _ = RefreshAsync(force: false);
    }

    public async Task<ChartRenderData?> GetRenderDataAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(_symbol.Key)) return null;

        var seriesMatches = _series is not null
            && _series.Timeframe == _timeframe
            && string.Equals(_series.Symbol, _symbol.Key, StringComparison.Ordinal);

        // Prefer exactly what the chart is currently showing so the analysis image
        // matches the visible chart. Only fetch when no matching data exists yet.
        if (seriesMatches && _renderData is not null)
        {
            return _renderData;
        }

        if (!seriesMatches)
        {
            if (!IsMarketClosed || !TryShowCachedSeries(_symbol, _timeframe))
            {
                await RefreshAsync(force: true).WaitAsync(cancellationToken);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (_series is null
            || _series.Timeframe != _timeframe
            || !string.Equals(_series.Symbol, _symbol.Key, StringComparison.Ordinal))
        {
            return null;
        }

        _renderData ??= TechnicalIndicators.BuildRenderData(_series, _options);
        return _renderData;
    }

    private async void LiveTimer_Tick(object? sender, EventArgs e)
    {
        if (_refreshing || _liveTickInFlight) return;

        var symbol = _symbol;
        if (string.IsNullOrWhiteSpace(symbol.Key)) return;

        if (IsMarketClosed)
        {
            // Never poll live quotes while the market is closed: reuse the cached
            // series, or load it once when nothing is on screen yet.
            if (_series is null && !TryShowCachedSeries(symbol, _timeframe)) _ = RefreshAsync(force: false);
            return;
        }

        var timeframe = _timeframe;
        var requestId = _requestId;

        _liveTickInFlight = true;
        try
        {
            ChartQuote? quote = null;
            try
            {
                quote = await _dataService.GetLiveQuoteAsync(symbol, _series?.Source ?? "", CancellationToken.None);
            }
            catch
            {
                // Live quotes are best-effort; the periodic full refresh recovers.
            }

            // Discard the quote if the view switched timeframe/symbol, or a full refresh
            // superseded it while the quote request was in flight.
            if (_timeframe != timeframe
                || requestId != _requestId
                || !string.Equals(_symbol.Key, symbol.Key, StringComparison.Ordinal))
            {
                return;
            }

            if (quote.HasValue && _series is not null && ChartDataService.CanApplyLiveQuote(_series, quote.Value))
            {
                var liveQuote = quote.Value;
                _series = ChartDataService.ApplyLiveQuote(_series, liveQuote);
                _seriesCache.Store(symbol, timeframe, _series);
                _lastSeriesAt = DateTime.UtcNow;
                _renderData = TechnicalIndicators.BuildRenderData(_series, _options);
                Chart.SetData(_renderData);
                UpdatePriceHeader(liveQuote.Price, _series.PreviousClose);
                SetStatus(
                    $"Live · {liveQuote.Price.ToString("0.##", CultureInfo.InvariantCulture)} · {DateTime.Now:HH:mm:ss} · {liveQuote.Source}");
            }

            // Reload the series only when its bar period has advanced; the live quote above
            // keeps the current bar fresh in between.
            if (ChartTimeframes.ShouldReloadSeriesOnTick(timeframe, _series is not null, _lastFullLoadAt?.ToLocalTime(), DateTime.Now))
            {
                await RefreshAsync(force: false);
            }
        }
        finally
        {
            _liveTickInFlight = false;
        }
    }

    /// <summary>
    /// Shows the cached series for <paramref name="symbol"/> and <paramref name="timeframe"/>
    /// without touching the network. Any in-flight load is cancelled and invalidated so it can
    /// never overwrite the cached data. Returns false when the cache has no entry.
    /// </summary>
    private bool TryShowCachedSeries(ChartSymbol symbol, ChartTimeframe timeframe)
    {
        if (!_seriesCache.TryGet(symbol, timeframe, out var cached)) return false;

        _autoRetries = 0;
        _retryTimer.Stop();
        _lastLoadFailed = false;

        var previousCts = _loadCts;
        _loadCts = null;
        if (previousCts is not null)
        {
            previousCts.Cancel();
            previousCts.Dispose();
        }

        _requestId++;
        _refreshing = false;

        _series = cached.WithDisplayName(symbol.DisplayName);
        _lastSeriesAt = cached.FetchedAtUtc;
        _lastFullLoadAt = cached.FetchedAtUtc;
        _renderData = TechnicalIndicators.BuildRenderData(_series, _options);
        Chart.SetData(_renderData);

        if (_series.Bars.Count > 0)
        {
            UpdatePriceHeader(_series.Bars[^1].Close, _series.PreviousClose);
        }
        else
        {
            ClearPriceHeader();
        }

        var lastBarTime = _series.Bars.Count > 0 ? _series.Bars[^1].Time : (DateTime?)null;
        var showLive = _series.IsIntraday
            && lastBarTime is { } time
            && time >= DateTime.Now.AddMinutes(-LiveBadgeMinutes);
        LiveBadge.Visibility = showLive ? Visibility.Visible : Visibility.Collapsed;

        UpdateSubtitle();
        HeaderChanged?.Invoke(this, EventArgs.Empty);
        SetStatus($"Cached · {_series.Bars.Count} bars · {_series.Source}");
        return true;
    }

    private void RebuildRenderData()
    {
        if (_series is null) return;

        _renderData = TechnicalIndicators.BuildRenderData(_series, _options);
        Chart.SetData(_renderData);
    }

    private void UpdatePriceHeader(double price, double? previousClose)
    {
        LastPriceText.Text = price.ToString("0.##", CultureInfo.InvariantCulture);

        if (previousClose is not double previous
            || previous == 0
            || double.IsNaN(previous)
            || double.IsInfinity(previous))
        {
            ChangeText.Text = "-";
            ChangeText.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            HeaderChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        var change = (price - previous) / previous;
        ChangeText.Text = change.ToString("+0.00%;-0.00%;0.00%", CultureInfo.InvariantCulture);
        ChangeText.SetResourceReference(
            TextBlock.ForegroundProperty,
            change >= 0 ? "SuccessBrush" : "DangerBrush");
        HeaderChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ClearPriceHeader()
    {
        LastPriceText.Text = "-";
        ChangeText.Text = "-";
        ChangeText.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        HeaderChanged?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateSubtitle()
    {
        var source = _series?.Source;
        var isIntraday = _series?.IsIntraday ?? false;
        ChartSubtitleText.Text = $"{_fixedTimeframeLabel ?? ChartTimeframes.Label(_timeframe)} · {FormatSourceLabel(source, isIntraday)}";
        DelayBadge.Visibility = IsDelayedSource(source, isIntraday) ? Visibility.Visible : Visibility.Collapsed;
        DelayBadge.ToolTip ??= "Yahoo Finance intraday data is delayed by about 15 minutes.";
    }

    private void SetStatus(string text, bool danger = false)
    {
        ChartStatusText.Text = text;
        ChartStatusText.SetResourceReference(
            TextBlock.ForegroundProperty,
            danger ? "DangerBrush" : "MutedBrush");
        StatusChanged?.Invoke(this, text);
    }

    private void ChartRefreshButton_Click(object sender, RoutedEventArgs e)
    {
        _ = RefreshAsync(force: true, forceFullRefresh: true);
    }

    private void TimeframeButton_Checked(object sender, RoutedEventArgs e)
    {
        if (_syncingTimeframes) return;
        if (sender is not FrameworkElement { Tag: ChartTimeframe timeframe }) return;
        if (timeframe == _timeframe) return;

        _autoRetries = 0;
        _retryTimer.Stop();
        _timeframe = timeframe;
        _series = null;
        _renderData = null;
        _lastSeriesAt = null;
        _lastFullLoadAt = null;
        _lastLoadFailed = false;
        UpdateSubtitle();
        if (!IsMarketClosed || !TryShowCachedSeries(_symbol, _timeframe))
        {
            _ = RefreshAsync(force: true);
        }

        TimeframeChanged?.Invoke(this, timeframe);
    }

    private void IndicatorToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncingToggles) return;
        // Guard against IsChecked="True" firing during InitializeComponent before the
        // other toggles have been created.
        if (MaToggle is null || RsiToggle is null || MacdToggle is null) return;

        var options = new ChartRenderOptions(
            MaToggle.IsChecked == true,
            RsiToggle.IsChecked == true,
            MacdToggle.IsChecked == true);
        _options = options;
        RebuildRenderData();
        OptionsChanged?.Invoke(this, options);
    }
}
