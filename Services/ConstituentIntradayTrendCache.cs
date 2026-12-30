using ChartAnalysis.Models;

namespace ChartAnalysis.Services;

/// <summary>
/// Throttled single-flight cache for the heavyweight intraday mini-charts. Each symbol
/// resolves its 1-day 5-minute series (Yahoo Finance with Tencent fallback), then keeps
/// only the latest trading day's closing prices oldest first. Results stay fresh for a
/// few seconds so a quote refresh at the configured interval always picks up new bars,
/// while rapid scrolling reuses the same request. Failures and empty results are never
/// cached.
/// </summary>
public sealed class ConstituentIntradayTrendCache
{
    private static readonly TimeSpan CacheDuration = TimeSpan.FromSeconds(5);
    private const int MaxConcurrentFetches = 4;

    private readonly Func<string, ChartSeries?, CancellationToken, Task<ChartSeries?>> _seriesLoader;
    private readonly Func<DateTimeOffset> _clock;
    private readonly SemaphoreSlim _fetchLimiter = new(MaxConcurrentFetches, MaxConcurrentFetches);
    private readonly object _gate = new();
    private readonly Dictionary<string, TrendCacheEntry> _cache =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ChartSeries> _series =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Task<IReadOnlyList<double>>> _inFlight =
        new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource _cancelAllSource = new();
    private int _generation;

    public ConstituentIntradayTrendCache(
        Func<string, CancellationToken, Task<ChartSeries?>> seriesLoader,
        Func<DateTimeOffset>? clock = null)
        : this(AdaptLoader(seriesLoader), clock)
    {
    }

    public ConstituentIntradayTrendCache(
        Func<string, ChartSeries?, CancellationToken, Task<ChartSeries?>> seriesLoader,
        Func<DateTimeOffset>? clock = null)
    {
        _seriesLoader = seriesLoader ?? throw new ArgumentNullException(nameof(seriesLoader));
        _clock = clock ?? DefaultClock;
    }

    private static Func<string, ChartSeries?, CancellationToken, Task<ChartSeries?>> AdaptLoader(
        Func<string, CancellationToken, Task<ChartSeries?>> seriesLoader)
    {
        if (seriesLoader is null) throw new ArgumentNullException(nameof(seriesLoader));
        return (symbol, _, cancellationToken) => seriesLoader(symbol, cancellationToken);
    }

    private static DateTimeOffset DefaultClock() => DateTimeOffset.UtcNow;

    /// <summary>Production loader using the chart data service's incremental 1-day intraday series.</summary>
    public static Func<string, ChartSeries?, CancellationToken, Task<ChartSeries?>> CreateLoader(
        ChartDataService? service = null)
    {
        var dataService = service ?? new ChartDataService();
        return (quoteSymbol, known, cancellationToken) =>
        {
            var symbol = (quoteSymbol ?? string.Empty).Trim();
            if (symbol.Length == 0) return Task.FromResult<ChartSeries?>(null);
            var chartSymbol = ChartSymbolResolver.Resolve(symbol);
            return dataService.GetSeriesUpdateAsync(
                chartSymbol,
                ChartTimeframe.OneDay,
                known,
                forceFullRefresh: false,
                cancellationToken);
        };
    }

    public async Task<IReadOnlyList<double>> GetClosesAsync(
        string quoteSymbol,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var symbol = (quoteSymbol ?? string.Empty).Trim();
        if (symbol.Length == 0)
        {
            return Array.Empty<double>();
        }

        Task<IReadOnlyList<double>>? shared;
        lock (_gate)
        {
            var now = _clock();
            if (_cache.TryGetValue(symbol, out var entry))
            {
                if (now < entry.Expiry)
                {
                    return entry.Closes;
                }

                _cache.Remove(symbol);
            }

            if (!_inFlight.TryGetValue(symbol, out shared))
            {
                shared = StartFetch(symbol);
                _inFlight[symbol] = shared;
                if (shared.IsCompleted)
                {
                    _inFlight.Remove(symbol);
                }
            }
        }

        return await shared.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    public void CancelAll()
    {
        CancellationTokenSource previous;
        lock (_gate)
        {
            Interlocked.Increment(ref _generation);
            _inFlight.Clear();
            _cache.Clear();
            _series.Clear();
            previous = _cancelAllSource;
            _cancelAllSource = new CancellationTokenSource();
        }

        previous.Cancel();
    }

    private Task<IReadOnlyList<double>> StartFetch(string symbol)
    {
        var completion = new TaskCompletionSource<IReadOnlyList<double>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        _ = RunFetchAsync(symbol, Volatile.Read(ref _generation), _cancelAllSource.Token, completion);
        return completion.Task;
    }

    private async Task RunFetchAsync(
        string symbol,
        int generation,
        CancellationToken fetchToken,
        TaskCompletionSource<IReadOnlyList<double>> completion)
    {
        var closes = Array.Empty<double>() as IReadOnlyList<double>;
        Exception? failure = null;
        var cancelled = false;
        try
        {
            await _fetchLimiter.WaitAsync(fetchToken).ConfigureAwait(false);
            try
            {
                ChartSeries? known;
                lock (_gate)
                {
                    _series.TryGetValue(symbol, out known);
                }

                var series = await _seriesLoader(symbol, known, fetchToken).ConfigureAwait(false);
                closes = ExtractLatestDayCloses(series?.Bars);

                if (Volatile.Read(ref _generation) != generation)
                {
                    cancelled = true;
                }
                else if (series is not null && closes.Count > 0)
                {
                    lock (_gate)
                    {
                        if (Volatile.Read(ref _generation) == generation)
                        {
                            _series[symbol] = series;
                            _cache[symbol] = new TrendCacheEntry(closes, _clock().Add(CacheDuration));
                        }
                    }
                }
            }
            finally
            {
                _fetchLimiter.Release();
            }
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        catch (Exception exception)
        {
            failure = exception;
        }

        lock (_gate)
        {
            if (_inFlight.TryGetValue(symbol, out var registered)
                && ReferenceEquals(registered, completion.Task))
            {
                _inFlight.Remove(symbol);
            }
        }

        if (cancelled)
        {
            completion.TrySetCanceled(fetchToken);
        }
        else if (failure is not null)
        {
            completion.TrySetException(failure);
        }
        else
        {
            completion.TrySetResult(closes);
        }
    }

    /// <summary>
    /// Keeps only the latest trading day present in the intraday payload, ascending by
    /// time, and projects it to finite close prices. A payload spanning two sessions
    /// therefore shows the current (or most recent) session only.
    /// </summary>
    internal static IReadOnlyList<double> ExtractLatestDayCloses(IReadOnlyList<PriceBar>? bars)
    {
        if (bars is null || bars.Count == 0) return Array.Empty<double>();

        var ordered = bars
            .Where(bar => double.IsFinite(bar.Close))
            .OrderBy(bar => bar.Time)
            .ToList();
        if (ordered.Count == 0) return Array.Empty<double>();

        var latestDate = ordered[^1].Time.Date;
        return ordered
            .Where(bar => bar.Time.Date == latestDate)
            .Select(bar => bar.Close)
            .ToArray();
    }

    private sealed record TrendCacheEntry(IReadOnlyList<double> Closes, DateTimeOffset Expiry);
}
