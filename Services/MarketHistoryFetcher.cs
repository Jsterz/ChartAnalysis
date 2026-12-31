using ChartAnalysis.Models;

namespace ChartAnalysis.Services;

/// <summary>
/// Fetches candidate chart series from every configured market-history source for one
/// interval, ordered so the strongest source for that interval is tried first.
/// </summary>
public interface IMarketHistoryFetcher
{
    Task<IReadOnlyList<ChartSourceBars>> FetchCandidatesAsync(
        ChartSymbol symbol,
        string interval,
        MarketIndex? market,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Per-interval candidate history fetcher. Sources are tried in a fixed order per interval.
/// For most intervals every candidate with at least two bars is kept and fetching stops as
/// soon as a kept candidate carries volume; hourly history fetches every source and merges
/// them around a native hourly primary series, using derived lower-timeframe candidates only
/// to fill missing volume and missing or newer buckets.
/// Provider failures are skipped; caller cancellation is rethrown.
/// </summary>
public sealed class MarketHistoryFetcher : IMarketHistoryFetcher
{
    private readonly ChartFreeSourceService _freeSource;
    private readonly EastmoneyHistoryService _eastmoney;
    private readonly TencentHistoryService _tencent;

    public MarketHistoryFetcher(
        ChartFreeSourceService? freeSource = null,
        EastmoneyHistoryService? eastmoney = null,
        TencentHistoryService? tencent = null)
    {
        _freeSource = freeSource ?? new ChartFreeSourceService();
        _eastmoney = eastmoney ?? new EastmoneyHistoryService();
        _tencent = tencent ?? new TencentHistoryService();
    }

    /// <summary>
    /// Source labels for <paramref name="interval"/> in fetch order. Returns an empty list for
    /// any interval other than <c>1d</c>, <c>60m</c> and <c>5m</c>.
    /// </summary>
    public static IReadOnlyList<string> SourceOrder(string interval) => interval switch
    {
        "1d" => new[] { "Yahoo Finance", "Stooq", "Eastmoney", "Tencent" },
        "60m" => new[] { "Eastmoney", "Yahoo Finance", "Tencent" },
        "5m" => new[] { "Eastmoney", "Tencent", "Yahoo Finance" },
        _ => Array.Empty<string>(),
    };

    public async Task<IReadOnlyList<ChartSourceBars>> FetchCandidatesAsync(
        ChartSymbol symbol,
        string interval,
        MarketIndex? market,
        CancellationToken cancellationToken = default)
    {
        if (symbol is null || string.IsNullOrWhiteSpace(symbol.Key))
        {
            return Array.Empty<ChartSourceBars>();
        }

        var order = SourceOrder(interval);
        if (order.Count == 0)
        {
            return Array.Empty<ChartSourceBars>();
        }

        if (interval == "60m")
        {
            return await FetchMergedHourlyAsync(symbol, market, order, cancellationToken);
        }

        var results = new List<ChartSourceBars>();
        foreach (var source in order)
        {
            cancellationToken.ThrowIfCancellationRequested();

            ChartSourceBars? candidate;
            try
            {
                candidate = await FetchFromSourceAsync(
                    source, symbol, interval, market, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                continue;
            }

            if (candidate is null || candidate.Bars is null || candidate.Bars.Count < 2)
            {
                continue;
            }

            results.Add(candidate);
            if (HasVolume(candidate))
            {
                break;
            }
        }

        return results;
    }

    private async Task<IReadOnlyList<ChartSourceBars>> FetchMergedHourlyAsync(
        ChartSymbol symbol,
        MarketIndex? market,
        IReadOnlyList<string> order,
        CancellationToken cancellationToken)
    {
        var candidates = new List<ChartSourceBars>();
        foreach (var source in order)
        {
            cancellationToken.ThrowIfCancellationRequested();

            ChartSourceBars? candidate;
            try
            {
                candidate = await FetchFromSourceAsync(
                    source, symbol, "60m", market, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                continue;
            }

            if (candidate is null || candidate.Bars is null || candidate.Bars.Count < 2)
            {
                continue;
            }

            candidates.Add(candidate);
        }

        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var source = await _eastmoney.GetFiveMinuteHistoryAsync(
                symbol, 2000, cancellationToken);
            if (source?.Bars is { Count: >= 2 } fiveMinute
                && fiveMinute.Any(bar => bar.Volume > 0))
            {
                var stitched = ChartHourlyStitcher.Stitch(fiveMinute, market);
                if (stitched.Count >= 2)
                {
                    candidates.Add(new ChartSourceBars(
                        "Eastmoney", stitched, false, source.PreviousClose, "5m"));
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
        }

        var merged = MergeHourlyCandidates(candidates, market);
        return merged is null
            ? Array.Empty<ChartSourceBars>()
            : new[] { merged };
    }

    internal static ChartSourceBars? MergeHourlyCandidates(
        IReadOnlyList<ChartSourceBars>? candidates,
        MarketIndex? market)
    {
        if (candidates is null || candidates.Count == 0) return null;

        var usable = new List<ChartSourceBars>();
        foreach (var candidate in candidates)
        {
            if (candidate?.Bars is { Count: >= 2 })
            {
                usable.Add(candidate);
            }
        }

        if (usable.Count == 0) return null;
        if (usable.Count == 1) return usable[0] with { Source = Label(usable[0]) };

        // Primary selection: a native hourly candidate always beats any derived candidate.
        // Among natives prefer the longest one that carries volume, then the longest one,
        // and only fall back to derived candidates when no native candidate exists.
        var primaryIndex = -1;
        var primaryCount = -1;
        for (var i = 0; i < usable.Count; i++)
        {
            if (IsDerived(usable[i]) || !HasVolume(usable[i])) continue;
            var count = usable[i].Bars.Count;
            if (count > primaryCount)
            {
                primaryIndex = i;
                primaryCount = count;
            }
        }

        if (primaryIndex < 0)
        {
            for (var i = 0; i < usable.Count; i++)
            {
                if (IsDerived(usable[i])) continue;
                var count = usable[i].Bars.Count;
                if (count > primaryCount)
                {
                    primaryIndex = i;
                    primaryCount = count;
                }
            }
        }

        if (primaryIndex < 0)
        {
            for (var i = 0; i < usable.Count; i++)
            {
                var count = usable[i].Bars.Count;
                if (count > primaryCount)
                {
                    primaryIndex = i;
                    primaryCount = count;
                }
            }
        }

        var primary = usable[primaryIndex];
        var byBucket = new Dictionary<DateTime, PriceBar>();
        var primaryFirstBucket = DateTime.MaxValue;
        var primaryLastTime = DateTime.MinValue;
        foreach (var bar in primary.Bars)
        {
            var bucket = ChartHourlyStitcher.SessionBucketStart(bar.Time, market);
            byBucket[bucket] = bar;
            if (bucket < primaryFirstBucket)
            {
                primaryFirstBucket = bucket;
            }
            if (bar.Time > primaryLastTime)
            {
                primaryLastTime = bar.Time;
            }
        }

        var contributed = new bool[usable.Count];
        for (var c = 0; c < usable.Count; c++)
        {
            if (c == primaryIndex) continue;

            var donor = usable[c];
            foreach (var donorBar in donor.Bars)
            {
                var bucket = ChartHourlyStitcher.SessionBucketStart(donorBar.Time, market);
                if (bucket < primaryFirstBucket) continue;

                if (byBucket.TryGetValue(bucket, out var existing))
                {
                    if (IsPositiveVolume(donorBar.Volume) && !IsPositiveVolume(existing.Volume))
                    {
                        byBucket[bucket] = existing with { Volume = donorBar.Volume };
                        contributed[c] = true;
                    }

                    continue;
                }

                if (!IsPositiveVolume(donorBar.Volume) && donorBar.Time <= primaryLastTime)
                {
                    continue;
                }

                byBucket[bucket] = donorBar;
                contributed[c] = true;
            }
        }

        var primaryLabel = Label(primary);
        var contributedLabels = new List<string>();
        for (var c = 0; c < usable.Count; c++)
        {
            if (c == primaryIndex || !contributed[c]) continue;

            var label = Label(usable[c]);
            if (string.Equals(label, primaryLabel, StringComparison.Ordinal)) continue;
            if (!contributedLabels.Contains(label, StringComparer.Ordinal))
            {
                contributedLabels.Add(label);
            }
        }

        var sourceLabel = contributedLabels.Count == 0
            ? primaryLabel
            : primaryLabel + " + " + string.Join(" + ", contributedLabels);

        double? previousClose = primary.PreviousClose;
        if (previousClose is null)
        {
            for (var i = 0; i < usable.Count; i++)
            {
                if (i == primaryIndex) continue;
                if (usable[i].PreviousClose is not null)
                {
                    previousClose = usable[i].PreviousClose;
                    break;
                }
            }
        }

        var bars = byBucket.Values
            .OrderBy(bar => bar.Time)
            .ToList();
        return new ChartSourceBars(sourceLabel, bars, primary.IsRealtime, previousClose);
    }

    private Task<ChartSourceBars?> FetchFromSourceAsync(
        string source,
        ChartSymbol symbol,
        string interval,
        MarketIndex? market,
        CancellationToken cancellationToken) => (source, interval) switch
    {
        ("Yahoo Finance", "1d") => _freeSource.GetYahooDailyAsync(
            symbol, ChartTimeframe.OneYear, cancellationToken),
        ("Stooq", "1d") => _freeSource.GetStooqDailyAsync(symbol, cancellationToken),
        ("Eastmoney", "1d") => _eastmoney.GetDailyAsync(symbol, cancellationToken),
        ("Tencent", "1d") => _tencent.GetDailyAsync(symbol, cancellationToken),
        ("Eastmoney", "60m") => _eastmoney.GetHourlyAsync(symbol, cancellationToken),
        ("Yahoo Finance", "60m") => _freeSource.GetHourlyAsync(symbol, cancellationToken),
        ("Tencent", "60m") => _tencent.GetHourlyAsync(symbol, cancellationToken, market),
        ("Eastmoney", "5m") => _eastmoney.GetFiveMinuteAsync(symbol, cancellationToken),
        ("Tencent", "5m") => _tencent.GetFiveMinuteAsync(symbol, cancellationToken),
        ("Yahoo Finance", "5m") => _freeSource.GetYahooFiveMinuteAsync(symbol, cancellationToken),
        _ => Task.FromResult<ChartSourceBars?>(null),
    };

    private static bool IsDerived(ChartSourceBars candidate) =>
        !string.IsNullOrWhiteSpace(candidate.DerivedFrom);

    private static string Label(ChartSourceBars candidate) =>
        string.IsNullOrWhiteSpace(candidate.DerivedFrom)
            ? candidate.Source
            : candidate.Source + " " + candidate.DerivedFrom + "→60m";

    private static bool HasVolume(ChartSourceBars candidate) =>
        candidate.Bars.Any(bar => IsPositiveVolume(bar.Volume));

    private static bool IsPositiveVolume(double volume) =>
        double.IsFinite(volume) && volume > 0;
}
