using System;
using System.Collections.Generic;
using System.Linq;
using ChartAnalysis.Models;

namespace ChartAnalysis.Services;

/// <summary>
/// Orchestrates cached history reads through <see cref="MarketDataStore"/> and refreshes
/// through <see cref="IMarketHistoryFetcher"/> using interval- and market-aware TTLs.
/// Database failures never prevent a freshly fetched primary series from being returned;
/// a failed fetch falls back to stored bars only when the database read succeeds.
/// </summary>
public sealed class MarketDatabaseSync
{
    private readonly MarketDataStore _store;
    private readonly IMarketHistoryFetcher _fetcher;

    private bool _initialized;
    private bool _storeUnavailable;

    public MarketDatabaseSync(MarketDataStore? store = null, IMarketHistoryFetcher? fetcher = null)
    {
        _store = store ?? new MarketDataStore();
        _fetcher = fetcher ?? new MarketHistoryFetcher();
    }

    public async Task<ChartSourceBars?> GetOrSyncAsync(
        ChartSymbol symbol,
        string interval,
        MarketIndex? market,
        bool forceFullRefresh = false,
        CancellationToken cancellationToken = default)
    {
        if (symbol is null || string.IsNullOrWhiteSpace(symbol.Key)) return null;
        if (!MarketDataStore.Intervals.Contains(interval)) return null;

        var key = symbol.Key;
        var storeAvailable = EnsureStoreInitialized();

        MarketSyncState? state = null;
        IReadOnlyList<PriceBar>? cachedBars = null;
        var dbReadOk = false;
        var count = 0;

        if (storeAvailable)
        {
            try
            {
                state = _store.GetSyncState(key, interval);
            }
            catch
            {
                state = null;
            }

            try
            {
                cachedBars = _store.ReadBars(key, interval);
                dbReadOk = true;
            }
            catch
            {
                cachedBars = null;
                dbReadOk = false;
            }

            try
            {
                count = _store.CountBars(key, interval);
            }
            catch
            {
                count = cachedBars?.Count ?? 0;
            }
        }

        var marketOpen = market is not null && MarketTimeService.IsRealtimeWindow(market, DateTime.UtcNow);
        var ttl = FreshnessTtl(interval, marketOpen);

        if (!forceFullRefresh
            && state is not null
            && count >= 2
            && cachedBars is not null
            && DateTime.UtcNow - state.LastSuccessUtc <= ttl)
        {
            return new ChartSourceBars(state.Source, cachedBars, false, state.PreviousClose);
        }

        IReadOnlyList<ChartSourceBars>? candidates;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            candidates = await _fetcher.FetchCandidatesAsync(symbol, interval, market, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return BuildStaleFallback(dbReadOk, cachedBars, state);
        }

        var primary = Select(candidates);
        if (primary is null)
        {
            if (storeAvailable)
            {
                try
                {
                    _store.RecordSourceRun(key, interval, "", "empty", 0, null);
                }
                catch
                {
                    // Database failures must not hide the fetch outcome.
                }
            }

            return BuildStaleFallback(dbReadOk, cachedBars, state);
        }

        var mergedBars = MergeCachedVolume(primary.Bars, dbReadOk ? cachedBars : null);

        if (storeAvailable)
        {
            try
            {
                _store.UpsertBars(key, interval, mergedBars, primary.Source);
            }
            catch
            {
                // The freshly fetched primary series is still returned below.
            }

            try
            {
                _store.SaveSyncState(key, interval, primary.Source, DateTime.UtcNow, primary.PreviousClose, null);
            }
            catch
            {
            }

            try
            {
                _store.RecordSourceRun(key, interval, primary.Source, "ok", mergedBars.Count, null);
            }
            catch
            {
            }
        }

        return new ChartSourceBars(primary.Source, mergedBars, false, primary.PreviousClose);
    }

    /// <summary>
    /// Cache lifetime for <paramref name="interval"/>; shorter while the cash market is in its
    /// real-time window so live bars refresh promptly.
    /// </summary>
    internal static TimeSpan FreshnessTtl(string interval, bool marketOpen) => interval switch
    {
        MarketDataStore.Daily => marketOpen ? TimeSpan.FromMinutes(10) : TimeSpan.FromHours(6),
        MarketDataStore.Hourly => marketOpen ? TimeSpan.FromMinutes(2) : TimeSpan.FromMinutes(30),
        MarketDataStore.FiveMinute => marketOpen ? TimeSpan.FromSeconds(30) : TimeSpan.FromMinutes(30),
        _ => TimeSpan.Zero,
    };

    /// <summary>
    /// Chooses the primary candidate: the first with at least two bars and a positive finite
    /// volume bar, otherwise the first with at least two bars, otherwise <c>null</c>.
    /// </summary>
    internal static ChartSourceBars? Select(IReadOnlyList<ChartSourceBars>? candidates)
    {
        if (candidates is null || candidates.Count == 0) return null;

        ChartSourceBars? firstUsable = null;
        foreach (var candidate in candidates)
        {
            if (candidate is null || candidate.Bars is null || candidate.Bars.Count < 2) continue;

            firstUsable ??= candidate;
            if (HasVolume(candidate.Bars)) return candidate;
        }

        return firstUsable;
    }

    internal static bool HasPositiveVolume(ChartSourceBars? bars)
    {
        if (bars?.Bars is null) return false;
        return HasVolume(bars.Bars);
    }

    private static bool HasVolume(IReadOnlyList<PriceBar> bars)
    {
        foreach (var bar in bars)
        {
            if (IsPositiveFiniteVolume(bar.Volume)) return true;
        }

        return false;
    }

    private static bool IsPositiveFiniteVolume(double volume) =>
        !double.IsNaN(volume) && !double.IsInfinity(volume) && volume > 0;

    private static IReadOnlyList<PriceBar> MergeCachedVolume(
        IReadOnlyList<PriceBar> primaryBars,
        IReadOnlyList<PriceBar>? cachedBars)
    {
        if (primaryBars is null || primaryBars.Count == 0 || cachedBars is null || cachedBars.Count == 0)
        {
            return primaryBars ?? Array.Empty<PriceBar>();
        }

        Dictionary<DateTime, double>? cachedVolumeByTime = null;
        foreach (var cached in cachedBars)
        {
            if (!IsPositiveFiniteVolume(cached.Volume)) continue;
            cachedVolumeByTime ??= new Dictionary<DateTime, double>(cachedBars.Count);
            cachedVolumeByTime.TryAdd(cached.Time, cached.Volume);
        }

        if (cachedVolumeByTime is null) return primaryBars;

        List<PriceBar>? merged = null;
        for (var i = 0; i < primaryBars.Count; i++)
        {
            var bar = primaryBars[i];
            if (IsPositiveFiniteVolume(bar.Volume)) continue;
            if (!cachedVolumeByTime.TryGetValue(bar.Time, out var volume)) continue;
            merged ??= new List<PriceBar>(primaryBars);
            merged[i] = new PriceBar(bar.Time, bar.Open, bar.High, bar.Low, bar.Close, volume);
        }

        return merged ?? primaryBars;
    }

    private static ChartSourceBars? BuildStaleFallback(
        bool dbReadOk,
        IReadOnlyList<PriceBar>? cachedBars,
        MarketSyncState? state)
    {
        if (!dbReadOk || cachedBars is null || cachedBars.Count < 2) return null;
        return new ChartSourceBars(state?.Source ?? string.Empty, cachedBars, false, state?.PreviousClose);
    }

    private bool EnsureStoreInitialized()
    {
        if (_initialized) return !_storeUnavailable;

        _initialized = true;
        try
        {
            _store.Initialize();
        }
        catch
        {
            _storeUnavailable = true;
        }

        return !_storeUnavailable;
    }
}
