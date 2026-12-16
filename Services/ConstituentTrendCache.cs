using ChartAnalysis.Models;

namespace ChartAnalysis.Services;

/// <summary>
/// Throttled single-flight cache of recent daily closing prices for the
/// heavyweight sparklines. Concurrent requests for one symbol share a single
/// history fetch, all fetches together are capped at four in-flight requests,
/// and successful payloads (two or more finite closes) are replayed from cache
/// for ten minutes. Failures and empty results are never cached, so the next
/// row load retries the feed instead of replaying the blank.
/// </summary>
public sealed class ConstituentTrendCache
{
    /// <summary>History window requested from the loader; matches the sparkline's data need.</summary>
    public const int TradingDays = 30;

    /// <summary>How long a successful fetch stays fresh.</summary>
    private static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(10);

    /// <summary>Maximum concurrent history requests across all symbols.</summary>
    private const int MaxConcurrentFetches = 4;

    private readonly Func<string, CancellationToken, Task<IReadOnlyList<DailyPrice>>> _historyLoader;
    private readonly Func<DateTimeOffset> _clock;
    private readonly SemaphoreSlim _fetchLimiter = new(MaxConcurrentFetches, MaxConcurrentFetches);
    private readonly object _gate = new();
    private readonly Dictionary<string, TrendCacheEntry> _cache =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Task<IReadOnlyList<double>>> _inFlight =
        new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource _cancelAllSource = new();
    private int _generation;

    /// <param name="historyLoader">
    /// Fetches one quote-feed symbol's daily history in ascending date order;
    /// use <see cref="CreateLoader"/> to wire <see cref="StockQuoteService.GetDailyHistoryAsync"/>
    /// with the sparkline's <see cref="TradingDays"/> window.
    /// </param>
    /// <param name="clock">
    /// Time source for cache expiry; defaults to wall time. Only invoked briefly
    /// under an internal lock, so it must be cheap and non-blocking (tests
    /// inject a controlled value).
    /// </param>
    public ConstituentTrendCache(
        Func<string, CancellationToken, Task<IReadOnlyList<DailyPrice>>> historyLoader,
        Func<DateTimeOffset>? clock = null)
    {
        _historyLoader = historyLoader ?? throw new ArgumentNullException(nameof(historyLoader));
        _clock = clock ?? DefaultClock;
    }

    private static DateTimeOffset DefaultClock() => DateTimeOffset.Now;

    /// <summary>
    /// Production loader bound to <see cref="StockQuoteService.GetDailyHistoryAsync"/>
    /// with <paramref name="quoteService"/>'s 30-trading-day sparkline window.
    /// </summary>
    public static Func<string, CancellationToken, Task<IReadOnlyList<DailyPrice>>> CreateLoader(
        StockQuoteService quoteService) =>
        (quoteSymbol, cancellationToken) =>
            quoteService.GetDailyHistoryAsync(quoteSymbol, TradingDays, cancellationToken);

    /// <summary>
    /// Returns up to <see cref="TradingDays"/> ascending daily closing prices for one
    /// quote-feed symbol (<c>hk00700</c>, <c>usAAPL</c>, <c>sh600519</c> ...), oldest first.
    /// A blank symbol returns an empty list without touching the feed. Symbols are
    /// trimmed and compared case-insensitively, so quote and history feeds agree on
    /// the same underlying request.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Awaiting this method throws when the caller's own token is cancelled, but
    /// that only abandons the caller: the shared fetch keeps running for any other
    /// callers of the same symbol and its result still lands in the cache. Loader
    /// failures propagate to every caller waiting on that fetch and are never cached.
    /// </para>
    /// </remarks>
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
                    // A synchronously completing loader finished before this task
                    // could be registered; leaving the completed task here would
                    // replay an empty or failed result instead of retrying.
                    _inFlight.Remove(symbol);
                }
            }
        }

        // Waiting on the caller's own token abandons only this caller; the shared
        // fetch keeps running for other callers and may still be cached.
        return await shared.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Cancels every in-flight history fetch for real window shutdown and drops the
    /// cache, so completions that were already in the air can never be stored as
    /// fresh results. The instance stays usable afterwards: the next
    /// <see cref="GetClosesAsync"/> call starts a new fetch under a fresh
    /// cancellation source.
    /// </summary>
    public void CancelAll()
    {
        CancellationTokenSource previous;
        lock (_gate)
        {
            // Fetches started before this bump belong to the old generation: even a
            // loader that ignores cancellation cannot write its stale result back.
            Interlocked.Increment(ref _generation);
            _inFlight.Clear();
            _cache.Clear();
            previous = _cancelAllSource;
            _cancelAllSource = new CancellationTokenSource();
        }

        // Cancelled outside the gate so completion continuations running inline on
        // this thread never stack up on the lock. The old source is intentionally
        // left undisposed because in-flight fetches still hold its token.
        previous.Cancel();
    }

    /// <summary>Starts one shared fetch for <paramref name="symbol"/>; called under <see cref="_gate"/>.</summary>
    private Task<IReadOnlyList<double>> StartFetch(string symbol)
    {
        var completion = new TaskCompletionSource<IReadOnlyList<double>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        // Every outcome (success, empty, failure, cancellation) is folded into the
        // completion source, so the pipeline's own task is intentionally unobserved.
        _ = RunFetchAsync(symbol, Volatile.Read(ref _generation), _cancelAllSource.Token, completion);
        return completion.Task;
    }

    /// <summary>
    /// Runs one shared history fetch: waits for a limiter slot, calls the loader with
    /// the shutdown token (never a caller's token), and folds the outcome into the
    /// shared completion. All exceptions are captured into that completion, so the
    /// discarded returned task never throws.
    /// </summary>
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
                var prices = await _historyLoader(symbol, fetchToken).ConfigureAwait(false);
                closes = ExtractCloses(prices);

                if (Volatile.Read(ref _generation) != generation)
                {
                    // CancelAll() fired while this fetch was in the air: hand the
                    // waiting callers cancellation instead of results fetched before
                    // the shutdown, and keep the stale completion out of the cache.
                    cancelled = true;
                }
                else if (HasTwoFiniteCloses(closes))
                {
                    lock (_gate)
                    {
                        if (Volatile.Read(ref _generation) == generation)
                        {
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

        // Remove this fetch from the in-flight map before completing the shared task,
        // so a caller arriving right after an empty or failed result starts a fresh
        // fetch instead of replaying the failed one. CancelAll() may already have
        // cleared (or replaced) the entry, so remove only this exact task.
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
    /// Projects one history payload onto the sparkline's inputs: rows sorted by date
    /// ascending (the loader already returns ascending order, but sorting here keeps
    /// a shuffled payload from mirroring the trend), newest <see cref="TradingDays"/>
    /// rows only, close price per row.
    /// </summary>
    internal static IReadOnlyList<double> ExtractCloses(IReadOnlyList<DailyPrice>? prices)
    {
        if (prices is null || prices.Count == 0)
        {
            return Array.Empty<double>();
        }

        return prices
            .Where(price => price is not null)
            .OrderBy(price => price.Date)
            .TakeLast(TradingDays)
            .Select(price => price.Close)
            .ToArray();
    }

    /// <summary>True when at least two of the closes are finite, the minimum the sparkline can draw.</summary>
    private static bool HasTwoFiniteCloses(IReadOnlyList<double> closes)
    {
        var finite = 0;
        foreach (var close in closes)
        {
            if (double.IsFinite(close) && ++finite >= 2)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Cached closes plus the clock time at which they stop being fresh.</summary>
    private sealed record TrendCacheEntry(IReadOnlyList<double> Closes, DateTimeOffset Expiry);
}
