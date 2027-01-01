using System;
using System.Collections.Generic;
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
    private const string DelayedSourceTooltip = "This data source is delayed and not real-time.";

    /// <summary>
    /// Delay before retrying after the whole source catalog failed. Individual sources are
    /// tried back-to-back with no delay; only an exhausted catalog waits this long before
    /// cycling back to the first source.
    /// </summary>
    internal static TimeSpan AutoRetryDelay => TimeSpan.FromMinutes(1);

    /// <summary>Cadence for the single-point live quote refresh while the market is open.</summary>
    internal static TimeSpan LiveQuoteRefreshInterval => TimeSpan.FromSeconds(1);

    private readonly ChartMergedDataService _mergedDataService = new();
    private readonly ChartSeriesCache _seriesCache = new();
    private readonly DispatcherTimer _liveTimer;
    private readonly DispatcherTimer _marketOpenTimer;
    private readonly DispatcherTimer _retryTimer;
    private TimeSpan _refreshInterval = TimeSpan.FromSeconds(60);

    private MarketIndex? _market;
    private ChartSymbol _symbol = new(string.Empty, string.Empty, string.Empty, string.Empty, string.Empty);
    private ChartSeries? _series;
    private ChartSharedPrice? _sharedPrice;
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

        Chart.ViewportChanged += (_, _) => ViewportChanged?.Invoke(this, EventArgs.Empty);

        _liveTimer = new DispatcherTimer { Interval = _refreshInterval };
        _liveTimer.Tick += LiveTimer_Tick;

        _marketOpenTimer = new DispatcherTimer();
        _marketOpenTimer.Tick += MarketOpenTimer_Tick;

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
    public bool IsMarketClosed => IsMarketClosedAt(_market, DateTime.UtcNow);

    internal static bool IsMarketClosedAt(MarketIndex? market, DateTime utcNow) =>
        market is not null && !MarketTimeService.IsRealtimeWindow(market, utcNow);

    public void SetMarket(MarketIndex index)
    {
        ArgumentNullException.ThrowIfNull(index);
        _market = index;
        UpdateLiveTimer();
    }

    public event EventHandler<ChartTimeframe>? TimeframeChanged;

    public event EventHandler<ChartRenderOptions>? OptionsChanged;

    public event EventHandler<string>? StatusChanged;

    public event EventHandler? ViewportChanged;

    public void SetSymbol(ChartSymbol symbol)
    {
        ArgumentNullException.ThrowIfNull(symbol);

        _autoRetries = 0;
        _retryTimer.Stop();
        _symbol = symbol;
        _lastSeriesAt = null;
        _lastFullLoadAt = null;
        _lastLoadFailed = false;
        ClearChartDisplay();
        SymbolTitleText.Text = symbol.DisplayName;
        UpdateSubtitle();

        if (string.IsNullOrWhiteSpace(symbol.Key))
        {
            SetStatus("Select a stock to load its chart.");
            return;
        }

        SetStatus("Updating…");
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
        PaneHeaderPanel.Visibility = Visibility.Visible;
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
        : FormatSourceLabel(_series?.Source);

    internal static string FormatSourceLabel(string? source)
    {
        if (string.IsNullOrWhiteSpace(source)) return "Data source pending";
        return source;
    }

    internal static bool IsDelayedSource(string? source)
    {
        if (string.IsNullOrWhiteSpace(source)) return false;

        var segments = source.Split(
            " + ",
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        foreach (var segment in segments)
        {
            if (string.Equals(segment, "Yahoo Finance", StringComparison.OrdinalIgnoreCase)
                || string.Equals(segment, "Stooq", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    internal static bool IsDataDelayed(
        string? source,
        bool marketClosed,
        DateTime? lastBarTime,
        int barMinutes,
        DateTime now,
        bool isRealtimeFed = false)
    {
        if (marketClosed) return false;
        if (!isRealtimeFed && IsDelayedSource(source)) return true;
        if (lastBarTime is null) return false;

        var duration = barMinutes > 0 ? TimeSpan.FromMinutes(barMinutes) : TimeSpan.FromDays(1);
        return now > lastBarTime.Value + duration + TimeSpan.FromMinutes(1);
    }

    internal static DateTime ExchangeNowLocal(MarketIndex? market, DateTime utcNow) =>
        market is null ? utcNow.ToLocalTime() : MarketTimeService.ToMarketLocalTime(market, utcNow);

    private DateTime ExchangeNow() => ExchangeNowLocal(_market, DateTime.UtcNow);

    public string LastPriceDisplay => LastPriceText.Text;

    public string ChangeDisplay => ChangeText.Text;

    public Brush ChangeBrush => ChangeText.Foreground;

    public bool IsLive => LiveBadge.Visibility == Visibility.Visible;

    public bool IsViewModified => Chart.IsViewModified;

    public void ResetChartView() => Chart.ResetView();

    /// <summary>
    /// Clears everything painted for the previous symbol/timeframe immediately: cancels any
    /// in-flight load, clears the series, chart and shared price, blanks the price header and
    /// hides the live/delay badges. Leaves the symbol, timeframe and status text untouched.
    /// </summary>
    internal void ClearChartDisplay()
    {
        var loadCts = _loadCts;
        _loadCts = null;
        loadCts?.Cancel();
        _requestId++;
        _refreshing = false;
        _series = null;
        _sharedPrice = null;
        _renderData = null;
        Chart.Clear();
        Chart.SetSharedPrice(null, null);
        ClearPriceHeader(raiseHeaderChanged: false);
        LiveBadge.Visibility = Visibility.Collapsed;
        DelayBadge.Visibility = Visibility.Collapsed;
        PaneDelayBadge.Visibility = Visibility.Collapsed;
    }

    public event EventHandler? HeaderChanged;

    public ChartSharedPrice? SharedPrice => _sharedPrice;

    public ChartReferenceSeries? ReferenceSeries => _series is { Bars.Count: > 0 } series
        ? new ChartReferenceSeries(series.BarMinutes, series.Bars)
        : null;

    public ChartPricePoint? PricePoint => _series is null
        || !string.Equals(_series.Symbol, _symbol.Key, StringComparison.Ordinal)
        ? null
        : ChartSharedPriceResolver.FromSeries(_series);

    /// <summary>
    /// Applies the canonical shared price across panes. Does not raise <see cref="HeaderChanged"/>
    /// because the caller is the header-change handler itself.
    /// </summary>
    public void ApplySharedPrice(ChartSharedPrice? shared, IReadOnlyList<ChartReferenceSeries>? references = null)
    {
        _sharedPrice = shared;
        Chart.SetSharedPrice(shared?.Price, shared?.PreviousClose);

        if (shared is { } price)
        {
            if (_series is not null)
            {
                SetPriceHeader(price.Price, price.PreviousClose, raiseHeaderChanged: false);
            }

            if (_series is { } current
                && KnownSeriesFor(current, _symbol, _timeframe) is not null)
            {
                var aligned = ChartLiveBarMerger.AlignToSharedPrice(current, price, _market, references);
                if (!ReferenceEquals(aligned, current))
                {
                    _series = aligned;
                    _renderData = TechnicalIndicators.BuildRenderData(aligned, _options);
                    Chart.SetData(_renderData);
                }
            }
        }
        else if (_series is { Bars.Count: > 0 } series)
        {
            SetPriceHeader(series.Bars[^1].Close, series.PreviousClose, raiseHeaderChanged: false);
        }
    }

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
            _lastSeriesAt = null;
            _lastFullLoadAt = null;
            _lastLoadFailed = false;
            ClearChartDisplay();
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
            _lastSeriesAt = null;
            _lastFullLoadAt = null;
            _lastLoadFailed = false;
            ClearChartDisplay();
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
        UpdateLiveTimer();
    }

    /// <summary>
    /// Runs the live timer only while the market is open and a positive interval is set;
    /// while the market is closed it arms a one-shot timer for the next session open.
    /// </summary>
    private void UpdateLiveTimer()
    {
        _liveTimer.Stop();
        _marketOpenTimer.Stop();
        UpdateSubtitle();

        if (_refreshInterval <= TimeSpan.Zero)
        {
            HeaderChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        if (IsMarketClosed)
        {
            var nextOpen = MarketTimeService.GetNextMarketOpenUtc(_market!, DateTime.UtcNow);
            if (nextOpen is not null)
            {
                _marketOpenTimer.Interval = MarketWakeDelay(DateTime.UtcNow, nextOpen);
                _marketOpenTimer.Start();
            }
        }
        else
        {
            _liveTimer.Interval = _refreshInterval > LiveQuoteRefreshInterval
                ? LiveQuoteRefreshInterval
                : _refreshInterval;
            _liveTimer.Start();
        }

        HeaderChanged?.Invoke(this, EventArgs.Empty);
    }

    internal static bool ShouldRunLiveTimer(bool marketClosed, TimeSpan refreshInterval)
    {
        return !marketClosed && refreshInterval > TimeSpan.Zero;
    }

    internal static bool ShouldShowLiveBadge(bool isIntraday, DateTime? lastBarUtc, DateTime exchangeNow, bool marketClosed)
    {
        if (marketClosed) return false;
        return isIntraday
            && lastBarUtc is { } t
            && t >= exchangeNow.AddMinutes(-LiveBadgeMinutes);
    }

    internal static TimeSpan MarketWakeDelay(DateTime utcNow, DateTime? nextOpenUtc)
    {
        if (nextOpenUtc is null || nextOpenUtc.Value - utcNow < TimeSpan.FromSeconds(1))
        {
            return TimeSpan.FromSeconds(1);
        }

        return nextOpenUtc.Value - utcNow;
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
        SetStatus("Updating…");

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
                        return await _mergedDataService.GetSeriesAsync(symbol, timeframe, _market, forceFullRefresh, requestCts.Token);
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
            var showLive = ShouldShowLiveBadge(_series.IsIntraday, lastBarTime, ExchangeNow(), IsMarketClosed);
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
            if (ReferenceEquals(_loadCts, queueCts)) _loadCts = null;
            if (requestId == _requestId)
            {
                _refreshing = false;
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
    /// schedule another auto-retry. The attempt limit does not apply and the retry runs
    /// even while the market is closed: the pane keeps retrying until data arrives so a
    /// missing source can recover on a later attempt.
    /// </summary>
    internal static bool ShouldAutoRetryEmptyChart(bool marketOpen) => true;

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
        if (IsMarketClosed && _series is not null) return;
        _ = RefreshAsync(force: false, forceFullRefresh: _series is null);
    }

    private void MarketOpenTimer_Tick(object? sender, EventArgs e)
    {
        _marketOpenTimer.Stop();
        UpdateLiveTimer();
        if (ShouldRunLiveTimer(IsMarketClosed, _refreshInterval))
        {
            _ = RefreshIfStaleAsync();
        }
    }

    public async Task<ChartRenderData?> GetRenderDataAsync(CancellationToken cancellationToken) =>
        await EnsureRenderDataAsync(cancellationToken);

    public async Task<ChartPaneSnapshot?> GetPaneSnapshotAsync(CancellationToken cancellationToken)
    {
        var renderData = await EnsureRenderDataAsync(cancellationToken);
        if (renderData is null) return null;

        var snapshot = Chart.CaptureSnapshot();
        if (snapshot is not null) return snapshot;

        var visibleBars = ChartPainter.GetWindow(
            renderData.Bars.Count,
            ChartPainter.PlotWidth(440),
            0,
            ChartPainter.DefaultSlotWidth).Visible;
        return new ChartPaneSnapshot(
            renderData,
            0,
            visibleBars,
            1.0,
            null,
            _sharedPrice?.Price,
            _sharedPrice?.PreviousClose,
            440,
            700);
    }

    private async Task<ChartRenderData?> EnsureRenderDataAsync(CancellationToken cancellationToken)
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
        if (IsMarketClosed)
        {
            // Never poll live quotes while the market is closed: re-arm for the next open
            // and reuse the cached series when nothing is on screen yet.
            UpdateLiveTimer();
            if (_series is null && !string.IsNullOrWhiteSpace(_symbol.Key))
            {
                TryShowCachedSeries(_symbol, _timeframe);
            }

            return;
        }

        if (_refreshing || _liveTickInFlight) return;
        if (string.IsNullOrWhiteSpace(_symbol.Key)) return;

        _liveTickInFlight = true;
        try
        {
            await RefreshLiveQuoteAsync();
        }
        finally
        {
            _liveTickInFlight = false;
        }
    }

    /// <summary>
    /// Live-tick refresh: once a series is loaded, only the single latest quote is
    /// fetched and merged into the current bar, avoiding a full historical reload
    /// every 10 seconds. A full series load is only used when no stable series is
    /// on screen yet.
    /// </summary>
    private async Task RefreshLiveQuoteAsync()
    {
        var series = _series;
        if (series is null
            || series.Timeframe != _timeframe
            || !string.Equals(series.Symbol, _symbol.Key, StringComparison.Ordinal))
        {
            await RefreshAsync(force: false);
            return;
        }

        var symbol = _symbol;
        var timeframe = _timeframe;
        var requestId = _requestId;

        ChartQuote? quote;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            var preferredSource = series.Source.StartsWith("Tencent", StringComparison.OrdinalIgnoreCase)
                ? "Tencent"
                : string.Empty;
            quote = await _mergedDataService.GetLiveQuoteAsync(symbol, preferredSource, cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch
        {
            return;
        }

        if (quote is null
            || requestId != _requestId
            || _timeframe != timeframe
            || !string.Equals(_symbol.Key, symbol.Key, StringComparison.Ordinal))
        {
            return;
        }

        // The session may have closed while the quote was in flight; never merge
        // a post-close (or half-day) quote into the chart.
        if (IsMarketClosed) return;

        var current = _series;
        if (current is null
            || current.Timeframe != timeframe
            || !string.Equals(current.Symbol, symbol.Key, StringComparison.Ordinal))
        {
            return;
        }

        var updated = ChartDataService.ApplyLiveQuote(current, quote.Value);
        _series = updated.WithDisplayName(symbol.DisplayName);
        _seriesCache.Store(symbol, timeframe, _series);
        _lastSeriesAt = DateTime.UtcNow;
        _lastLoadFailed = false;
        _renderData = TechnicalIndicators.BuildRenderData(_series, _options);
        Chart.SetData(_renderData);

        if (_series.Bars.Count > 0)
        {
            UpdatePriceHeader(_series.Bars[^1].Close, _series.PreviousClose);
        }

        var lastBarTime = _series.Bars.Count > 0 ? _series.Bars[^1].Time : (DateTime?)null;
        var showLive = ShouldShowLiveBadge(_series.IsIntraday, lastBarTime, ExchangeNow(), IsMarketClosed);
        LiveBadge.Visibility = showLive ? Visibility.Visible : Visibility.Collapsed;

        UpdateSubtitle();
        HeaderChanged?.Invoke(this, EventArgs.Empty);
        SetStatus($"Updated {DateTime.Now:HH:mm:ss} · live quote · {quote.Value.Source}");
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
        var showLive = ShouldShowLiveBadge(_series.IsIntraday, lastBarTime, ExchangeNow(), IsMarketClosed);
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

    private void UpdatePriceHeader(double price, double? previousClose) =>
        SetPriceHeader(price, previousClose, raiseHeaderChanged: true);

    private void SetPriceHeader(double price, double? previousClose, bool raiseHeaderChanged)
    {
        LastPriceText.Text = price.ToString("0.##", CultureInfo.InvariantCulture);

        if (previousClose is not double previous
            || previous == 0
            || double.IsNaN(previous)
            || double.IsInfinity(previous))
        {
            ChangeText.Text = "-";
            ChangeText.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            if (raiseHeaderChanged) HeaderChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        var change = (price - previous) / previous;
        ChangeText.Text = change.ToString("+0.00%;-0.00%;0.00%", CultureInfo.InvariantCulture);
        ChangeText.SetResourceReference(
            TextBlock.ForegroundProperty,
            change >= 0 ? "SuccessBrush" : "DangerBrush");
        if (raiseHeaderChanged) HeaderChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ClearPriceHeader(bool raiseHeaderChanged = true)
    {
        LastPriceText.Text = "-";
        ChangeText.Text = "-";
        ChangeText.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        if (raiseHeaderChanged) HeaderChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Sets the displayed series and refreshes the subtitle and delay badges; for UI tests.</summary>
    internal void ApplySeriesForTests(ChartSeries? series)
    {
        _series = series;
        if (series is not null)
        {
            _symbol = new ChartSymbol(series.Symbol, series.DisplayName, string.Empty, string.Empty, string.Empty);
        }

        _renderData = series is null ? null : TechnicalIndicators.BuildRenderData(series, _options);
        Chart.SetData(_renderData);
        if (series is { Bars.Count: > 0 })
        {
            UpdatePriceHeader(series.Bars[^1].Close, series.PreviousClose);
        }
        else
        {
            ClearPriceHeader();
        }
        UpdateSubtitle();
    }

    private void UpdateSubtitle()
    {
        var source = _series?.Source;
        var lastBarTime = _series is { Bars.Count: > 0 } ? _series.Bars[^1].Time : (DateTime?)null;
        var delayed = IsDataDelayed(
            source,
            IsMarketClosed,
            lastBarTime,
            _series?.BarMinutes ?? 0,
            ExchangeNow(),
            _series?.IsRealtimeFed ?? false);
        ChartSubtitleText.Text = $"{_fixedTimeframeLabel ?? ChartTimeframes.Label(_timeframe)} · {FormatSourceLabel(source)}";
        var delayVisibility = delayed ? Visibility.Visible : Visibility.Collapsed;
        DelayBadge.Visibility = delayVisibility;
        PaneDelayBadge.Visibility = delayVisibility;
        DelayBadge.ToolTip = DelayedSourceTooltip;
        PaneDelayBadge.ToolTip = DelayedSourceTooltip;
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
        ClearChartDisplay();
        _lastSeriesAt = null;
        _lastFullLoadAt = null;
        _lastLoadFailed = false;
        SetStatus("Updating…");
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
