using ChartAnalysis.Models;

namespace ChartAnalysis.Services;

/// <summary>
/// Merges a historical series with real-time one-minute bars into the final
/// <see cref="ChartSeries"/> shown by a chart pane. Historical bars keep their own granularity
/// (daily bars are normalized to midnight, intraday bars are treated as bucket-start bars);
/// real-time bars are aggregated per session and overlaid so only the current partial bucket
/// replaces the matching historical bar. All methods are pure and never mutate their inputs.
/// </summary>
public static class ChartMergedSeriesBuilder
{
    private static readonly int[] IntradayTargets = { 1, 5, 10, 15, 30, 60 };

    /// <summary>
    /// Builds the merged series for <paramref name="symbol"/> and <paramref name="timeframe"/>.
    /// Returns null when both sources are missing or no bars remain after merging.
    /// </summary>
    public static ChartSeries? Build(
        ChartSymbol symbol,
        ChartTimeframe timeframe,
        MarketIndex? market,
        ChartSourceBars? history,
        ChartSourceBars? realtimeOneMinute,
        bool useRealtime,
        DateTime utcNow)
    {
        var targetMinutes = ChartTimeframes.BarMinutes(timeframe);
        var historyBars = history?.Bars;
        var realtimeBars = realtimeOneMinute?.Bars;
        var historyPresent = historyBars is { Count: > 0 };
        var realtimePresent = realtimeBars is { Count: > 0 };
        if (!historyPresent && !realtimePresent) return null;

        var (bars, overlayApplied, realtimeFed) = BuildCore(
            targetMinutes,
            market,
            historyBars,
            realtimeBars,
            useRealtime);
        if (bars is null || bars.Count == 0) return null;

        var cap = ChartTimeframes.TencentBarCount(timeframe);
        if (cap > 0 && bars.Count > cap)
        {
            var offset = bars.Count - cap;
            var trimmed = new PriceBar[cap];
            for (var i = 0; i < cap; i++)
            {
                trimmed[i] = bars[offset + i];
            }

            bars = trimmed;
        }

        var source = ResolveSource(history, realtimeOneMinute, historyPresent, overlayApplied);
        var previousClose = history?.PreviousClose ?? realtimeOneMinute?.PreviousClose;

        return new ChartSeries(
            symbol.Key,
            symbol.DisplayName,
            timeframe,
            bars,
            source,
            utcNow,
            isIntraday: targetMinutes > 0,
            barMinutes: targetMinutes,
            previousClose: previousClose,
            isRealtimeFed: realtimeFed);
    }

    /// <summary>
    /// Builds the bars for <paramref name="targetMinutes"/> (0 means daily; 1, 5, 10, 15, 30 or
    /// 60 mean intraday) from historical bars and real-time one-minute bars. Returns null when
    /// the target is unsupported or no bars remain.
    /// </summary>
    public static IReadOnlyList<PriceBar>? BuildBarsForMinutes(
        int targetMinutes,
        MarketIndex? market,
        IReadOnlyList<PriceBar>? historyBars,
        IReadOnlyList<PriceBar>? realtimeOneMinuteBars,
        bool useRealtime)
    {
        return BuildCore(
            targetMinutes,
            market,
            historyBars,
            realtimeOneMinuteBars,
            useRealtime).Bars;
    }

    private static (IReadOnlyList<PriceBar>? Bars, bool OverlayApplied, bool RealtimeFed) BuildCore(
        int targetMinutes,
        MarketIndex? market,
        IReadOnlyList<PriceBar>? historyBars,
        IReadOnlyList<PriceBar>? realtimeOneMinuteBars,
        bool useRealtime)
    {
        var (bars, overlayApplied, realtimeFed) = BuildCoreCore(
            targetMinutes,
            market,
            historyBars,
            realtimeOneMinuteBars,
            useRealtime);
        if (targetMinutes <= 0) return (bars, overlayApplied, realtimeFed);

        if (bars is null || bars.Count == 0)
        {
            return (null, overlayApplied, realtimeFed);
        }

        var sanitized = ChartFlatBarFilter.Sanitize(bars, market);
        return sanitized.Count == 0
            ? (null, overlayApplied, realtimeFed)
            : (sanitized, overlayApplied, realtimeFed);
    }

    private static (IReadOnlyList<PriceBar>? Bars, bool OverlayApplied, bool RealtimeFed) BuildCoreCore(
        int targetMinutes,
        MarketIndex? market,
        IReadOnlyList<PriceBar>? historyBars,
        IReadOnlyList<PriceBar>? realtimeOneMinuteBars,
        bool useRealtime)
    {
        if (targetMinutes != 0 && Array.IndexOf(IntradayTargets, targetMinutes) < 0)
        {
            return (null, false, false);
        }

        var sessions = market?.Sessions ?? Array.Empty<MarketSession>();
        var hasSessions = sessions.Count > 0;

        var history = NormalizeHistory(targetMinutes, historyBars, market, sessions, hasSessions);
        var hasHistory = history.Count > 0;

        IReadOnlyList<PriceBar> realtime = Array.Empty<PriceBar>();
        if (realtimeOneMinuteBars is { Count: > 0 }
            && (useRealtime || targetMinutes == 0 || targetMinutes == 60 || !hasHistory))
        {
            realtime = hasSessions
                ? AggregateWithSessions(realtimeOneMinuteBars, sessions, targetMinutes)
                : AggregateWithoutSessions(realtimeOneMinuteBars, targetMinutes);
        }

        if (hasHistory && realtime.Count > 0)
        {
            if (targetMinutes != 0)
            {
                var newestHistoryTime = history[^1].Time;
                var overlay = new List<PriceBar>(realtime.Count);
                foreach (var bar in realtime)
                {
                    if (bar.Time >= newestHistoryTime) overlay.Add(bar);
                }

                if (overlay.Count == 0) return (history, false, false);

                var intradayMerged = ChartSessionAggregator.MergeOverlay(history, overlay);
                return (intradayMerged.Count > 0 ? intradayMerged : null, true, true);
            }

            var dailyRealtimeFed = realtime[^1].Time.Date >= history[^1].Time.Date;
            var merged = ChartSessionAggregator.MergeDailyOverlay(history, realtime);
            return (merged.Count > 0 ? merged : null, true, dailyRealtimeFed);
        }

        if (hasHistory) return (history, false, false);
        if (realtime.Count > 0) return (realtime, false, true);
        return (null, false, false);
    }

    private static IReadOnlyList<PriceBar> AggregateWithSessions(
        IReadOnlyList<PriceBar> realtimeOneMinuteBars,
        IReadOnlyList<MarketSession> sessions,
        int targetMinutes)
    {
        if (targetMinutes != 0)
        {
            return ChartSessionAggregator.AggregateToMinutes(realtimeOneMinuteBars, sessions, targetMinutes);
        }

        var hourly = ChartSessionAggregator.AggregateToMinutes(realtimeOneMinuteBars, sessions, 60);
        return ChartSessionAggregator.AggregateToDays(hourly, sessions);
    }

    private static IReadOnlyList<PriceBar> NormalizeHistory(
        int targetMinutes,
        IReadOnlyList<PriceBar>? historyBars,
        MarketIndex? market,
        IReadOnlyList<MarketSession> sessions,
        bool hasSessions)
    {
        if (historyBars is null || historyBars.Count == 0) return Array.Empty<PriceBar>();

        if (targetMinutes == 0)
        {
            var byDate = new SortedDictionary<DateTime, PriceBar>();
            foreach (var bar in historyBars)
            {
                var date = bar.Time.Date;
                byDate[date] = bar with { Time = date };
            }

            return byDate.Values.ToList();
        }

        var byTicks = new SortedDictionary<long, PriceBar>();
        foreach (var bar in historyBars)
        {
            if (hasSessions && !IsInEffectiveSession(bar.Time, market!, sessions)) continue;
            byTicks[bar.Time.Ticks] = bar;
        }

        return byTicks.Values.ToList();
    }

    private static IReadOnlyList<PriceBar> AggregateWithoutSessions(
        IReadOnlyList<PriceBar> bars,
        int targetMinutes)
    {
        if (targetMinutes == 1)
        {
            var deduped = new SortedDictionary<long, PriceBar>();
            foreach (var bar in bars)
            {
                deduped[bar.Time.Ticks] = bar;
            }

            return deduped.Values.ToList();
        }

        var buckets = new SortedDictionary<DateTime, List<PriceBar>>();
        foreach (var bar in bars)
        {
            DateTime bucketStart;
            if (targetMinutes == 0)
            {
                bucketStart = bar.Time.Date;
            }
            else
            {
                var minuteOfDay = (int)(bar.Time - bar.Time.Date).TotalMinutes;
                bucketStart = bar.Time.Date.AddMinutes((minuteOfDay / targetMinutes) * targetMinutes);
            }

            if (!buckets.TryGetValue(bucketStart, out var items))
            {
                items = new List<PriceBar>();
                buckets[bucketStart] = items;
            }

            items.Add(bar);
        }

        var result = new List<PriceBar>(buckets.Count);
        foreach (var entry in buckets)
        {
            var items = entry.Value;
            items.Sort((a, b) => a.Time.Ticks.CompareTo(b.Time.Ticks));
            var first = items[0];
            var last = items[^1];
            var high = first.High;
            var low = first.Low;
            var volume = 0d;
            foreach (var item in items)
            {
                if (item.High > high) high = item.High;
                if (item.Low < low) low = item.Low;
                volume += item.Volume;
            }

            result.Add(new PriceBar(entry.Key, first.Open, high, low, last.Close, volume));
        }

        return result;
    }

    private static bool IsInEffectiveSession(
        DateTime time,
        MarketIndex market,
        IReadOnlyList<MarketSession> sessions)
    {
        if (market.EarlyCloses.Count == 0)
        {
            return FindSession(time, sessions) is not null;
        }

        var effective = MarketTimeService.SessionsForDate(market, DateOnly.FromDateTime(time));
        var timeOfDay = time.TimeOfDay;
        for (var i = 0; i < effective.Count; i++)
        {
            if (effective[i].Contains(timeOfDay)) return true;
        }

        return false;
    }

    private static MarketSession? FindSession(DateTime time, IReadOnlyList<MarketSession> sessions)
    {
        var timeOfDay = time.TimeOfDay;
        for (var i = 0; i < sessions.Count; i++)
        {
            if (sessions[i].Contains(timeOfDay)) return sessions[i];
        }

        return null;
    }

    private static string ResolveSource(
        ChartSourceBars? history,
        ChartSourceBars? realtimeOneMinute,
        bool historyPresent,
        bool overlayApplied)
    {
        if (!historyPresent) return realtimeOneMinute?.Source ?? string.Empty;

        var historySource = history!.Source;
        if (!overlayApplied || realtimeOneMinute is null) return historySource;

        var realtimeSource = realtimeOneMinute.Source;
        if (string.IsNullOrWhiteSpace(realtimeSource)
            || string.Equals(historySource, realtimeSource, StringComparison.Ordinal))
        {
            return historySource;
        }

        return historySource + " + " + realtimeSource;
    }
}
