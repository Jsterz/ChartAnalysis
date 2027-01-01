using System.Collections.Concurrent;
using ChartAnalysis.Models;

namespace ChartAnalysis.Services;

/// <summary>
/// Loads the merged chart series for a symbol and timeframe: history comes from the SQLite-backed
/// market database sync (daily/hourly/closed five-minute), real-time data always comes from the
/// 1-minute series, and the two are combined by <see cref="ChartMergedSeriesBuilder"/>.
/// Fetched history and the process-wide 1-minute series are cached with short TTLs.
/// </summary>
public sealed class ChartMergedDataService
{
    private static readonly TimeSpan OneMinuteCacheTtl = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan DailyRealtimeTtl = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan DailyClosedTtl = TimeSpan.FromHours(6);
    private static readonly TimeSpan HourlyRealtimeTtl = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan HourlyClosedTtl = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan FiveDaysTtl = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan FiveMinClosedTtl = TimeSpan.FromMinutes(30);

    private static readonly ConcurrentDictionary<string, CacheEntry> SeriesCache =
        new(StringComparer.Ordinal);

    private readonly MarketDatabaseSync _database;
    private readonly ChartDataService _dataService = new();

    public ChartMergedDataService(MarketDatabaseSync? database = null)
    {
        _database = database ?? new MarketDatabaseSync();
    }

    /// <summary>
    /// Fetches the single latest live quote for the symbol. Used by the frequent
    /// 10-second refresh so it does not re-download historical bars.
    /// </summary>
    public Task<ChartQuote?> GetLiveQuoteAsync(
        ChartSymbol symbol,
        string preferredSource = "",
        CancellationToken cancellationToken = default) =>
        _dataService.GetLiveQuoteAsync(symbol, preferredSource, cancellationToken);

    private sealed record CacheEntry(ChartSourceBars Value, DateTime ExpiresAtUtc);

    internal static void ResetCaches() => SeriesCache.Clear();

    internal static bool ShouldUseRealtime(MarketIndex? market, DateTime utcNow) =>
        market is not null && MarketTimeService.IsRealtimeWindow(market, utcNow);

    internal static bool ShouldUseClosedFiveMinuteHistory(ChartTimeframe timeframe, bool marketClosed) =>
        timeframe == ChartTimeframe.OneDay && marketClosed;

    internal static bool ShouldFetchOneMinute(ChartTimeframe timeframe, bool useRealtime, bool hasHistory) =>
        useRealtime
        || timeframe == ChartTimeframe.OneMinute
        || timeframe == ChartTimeframe.OneMonth
        || ChartTimeframes.BarMinutes(timeframe) == 0
        || (timeframe == ChartTimeframe.OneDay && !useRealtime && !hasHistory);

    internal static ChartSourceBars? ToSourceBars(ChartSeries? series, bool isRealtime) =>
        series is null
            ? null
            : new ChartSourceBars(series.Source, series.Bars, isRealtime, series.PreviousClose);

    /// <summary>
    /// Loads and merges the series for <paramref name="symbol"/> and <paramref name="timeframe"/>.
    /// Returns null when the symbol key is blank or both history and real-time data are missing.
    /// </summary>
    public async Task<ChartSeries?> GetSeriesAsync(
        ChartSymbol symbol,
        ChartTimeframe timeframe,
        MarketIndex? market,
        bool forceFullRefresh = false,
        CancellationToken cancellationToken = default)
    {
        if (symbol is null || string.IsNullOrWhiteSpace(symbol.Key)) return null;

        var now = DateTime.UtcNow;
        var useRealtime = ShouldUseRealtime(market, now);
        var marketClosed = market is not null && !useRealtime;

        ChartSourceBars? history = null;
        if (ChartTimeframes.BarMinutes(timeframe) == 0)
        {
            history = await GetCachedAsync(
                "daily|" + symbol.Key + "|" + timeframe,
                useRealtime ? DailyRealtimeTtl : DailyClosedTtl,
                forceFullRefresh,
                async ct => await _database.GetOrSyncAsync(
                    symbol, MarketDataStore.Daily, market, forceFullRefresh, ct),
                cancellationToken);
        }
        else if (timeframe == ChartTimeframe.OneMonth)
        {
            history = await GetCachedAsync(
                "hourly|" + symbol.Key,
                useRealtime ? HourlyRealtimeTtl : HourlyClosedTtl,
                forceFullRefresh,
                async ct => await _database.GetOrSyncAsync(
                    symbol, MarketDataStore.Hourly, market, forceFullRefresh, ct),
                cancellationToken);
        }
        else if (timeframe == ChartTimeframe.FiveDays)
        {
            history = await GetCachedAsync(
                "fivedays|" + symbol.Key,
                FiveDaysTtl,
                forceFullRefresh,
                async ct => ToSourceBars(
                    await _dataService.GetSeriesAsync(symbol, ChartTimeframe.FiveDays, ct),
                    isRealtime: false),
                cancellationToken);
        }
        else if (ShouldUseClosedFiveMinuteHistory(timeframe, marketClosed))
        {
            history = await GetCachedAsync(
                "fivemin|" + symbol.Key,
                FiveMinClosedTtl,
                forceFullRefresh,
                async ct => await _database.GetOrSyncAsync(
                    symbol, MarketDataStore.FiveMinute, market, forceFullRefresh, ct),
                cancellationToken,
                accept: frame => ChartFlatBarFilter.Sanitize(frame.Bars, market).Count > 0);
        }

        ChartSourceBars? realtime = null;
        if (ShouldFetchOneMinute(timeframe, useRealtime, history is not null))
        {
            realtime = await GetCachedAsync(
                "one-minute|" + symbol.Key,
                OneMinuteCacheTtl,
                forceFullRefresh,
                async ct => ToSourceBars(
                    await _dataService.GetSeriesAsync(symbol, ChartTimeframe.OneMinute, ct),
                    isRealtime: true),
                cancellationToken,
                accept: frame => ChartFlatBarFilter.Sanitize(frame.Bars, market).Count > 0,
                allowStaleOnFailure: true);
        }

        if (history is null && realtime is null) return null;

        if (timeframe == ChartTimeframe.OneDay && useRealtime)
        {
            history = null;
        }

        var series = ChartMergedSeriesBuilder.Build(
            symbol,
            timeframe,
            market,
            history,
            realtime,
            useRealtime,
            DateTime.UtcNow);
        if (series is null) return null;

        if (series.IsIntraday)
        {
            var sanitized = ChartFlatBarFilter.Sanitize(series.Bars, market);
            if (sanitized.Count == 0) return null;
            if (!ReferenceEquals(sanitized, series.Bars))
            {
                series = series.WithBars(sanitized, series.PreviousClose);
            }
        }

        return series;
    }

    internal static async Task<ChartSourceBars?> GetCachedAsync(
        string key,
        TimeSpan ttl,
        bool forceFullRefresh,
        Func<CancellationToken, Task<ChartSourceBars?>> fetch,
        CancellationToken cancellationToken,
        Func<ChartSourceBars, bool>? accept = null,
        bool allowStaleOnFailure = false)
    {
        var now = DateTime.UtcNow;
        if (!forceFullRefresh
            && SeriesCache.TryGetValue(key, out var entry)
            && now < entry.ExpiresAtUtc
            && (accept is null || accept(entry.Value)))
        {
            return entry.Value;
        }

        var value = await fetch(cancellationToken);
        if (value is not null && (accept is null || accept(value)))
        {
            SeriesCache[key] = new CacheEntry(value, DateTime.UtcNow.Add(ttl));
            return value;
        }

        if (allowStaleOnFailure
            && SeriesCache.TryGetValue(key, out var stale)
            && (accept is null || accept(stale.Value)))
        {
            return stale.Value;
        }

        // A frame rejected by accept never falls through as a usable value.
        return null;
    }
}
