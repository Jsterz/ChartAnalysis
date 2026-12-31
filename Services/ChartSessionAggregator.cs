using ChartAnalysis.Models;

namespace ChartAnalysis.Services;

/// <summary>
/// Session-aware OHLCV aggregation. Unlike <see cref="ChartBarAggregator"/>, buckets are anchored
/// at each trading session's open so intraday bars never cross a session boundary (for example
/// the HSI lunch break). All methods are pure and never mutate their inputs.
/// </summary>
public static class ChartSessionAggregator
{
    private static readonly int[] SupportedTargetMinutes = { 1, 5, 10, 15, 30, 60 };

    /// <summary>
    /// Aggregates <paramref name="bars"/> into <paramref name="targetMinutes"/> buckets anchored at
    /// each session's open. Bars outside every session are dropped. Returns an empty list when
    /// <paramref name="targetMinutes"/> is unsupported, <paramref name="sessions"/> is empty, or
    /// no bar falls inside a session. Partial trailing buckets are kept.
    /// </summary>
    public static IReadOnlyList<PriceBar> AggregateToMinutes(
        IReadOnlyList<PriceBar> bars,
        IReadOnlyList<MarketSession> sessions,
        int targetMinutes)
    {
        if (bars is null || bars.Count == 0) return Array.Empty<PriceBar>();
        if (sessions is null || sessions.Count == 0) return Array.Empty<PriceBar>();
        if (Array.IndexOf(SupportedTargetMinutes, targetMinutes) < 0) return Array.Empty<PriceBar>();

        var buckets = new SortedDictionary<DateTime, List<PriceBar>>();
        foreach (var bar in bars)
        {
            var session = FindSession(bar.Time, sessions);
            if (session is null) continue;

            var sessionOpen = bar.Time.Date + session.Value.Open;
            var elapsedMinutes = (bar.Time - sessionOpen).TotalMinutes;
            var bucketIndex = (int)Math.Floor(elapsedMinutes / targetMinutes);
            var bucketStart = sessionOpen.AddMinutes(bucketIndex * targetMinutes);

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
            result.Add(AggregateBucket(entry.Key, entry.Value));
        }

        return result;
    }

    /// <summary>
    /// Aggregates session bars into one OHLCV bar per calendar day, stamped at midnight. Bars
    /// outside every session are dropped. Returns an empty list when <paramref name="sessions"/>
    /// is empty.
    /// </summary>
    public static IReadOnlyList<PriceBar> AggregateToDays(
        IReadOnlyList<PriceBar> bars,
        IReadOnlyList<MarketSession> sessions)
    {
        if (bars is null || bars.Count == 0) return Array.Empty<PriceBar>();
        if (sessions is null || sessions.Count == 0) return Array.Empty<PriceBar>();

        var days = new SortedDictionary<DateTime, List<PriceBar>>();
        foreach (var bar in bars)
        {
            if (FindSession(bar.Time, sessions) is null) continue;

            var date = bar.Time.Date;
            if (!days.TryGetValue(date, out var items))
            {
                items = new List<PriceBar>();
                days[date] = items;
            }

            items.Add(bar);
        }

        var result = new List<PriceBar>(days.Count);
        foreach (var entry in days)
        {
            result.Add(AggregateBucket(entry.Key, entry.Value));
        }

        return result;
    }

    /// <summary>
    /// Merges <paramref name="realtime"/> over <paramref name="historical"/>. The result is ordered
    /// by <see cref="PriceBar.Time"/>; a realtime bar replaces any historical bar with the same
    /// <see cref="DateTime.Ticks"/>, and realtime-only times are appended in order.
    /// </summary>
    public static IReadOnlyList<PriceBar> MergeOverlay(
        IReadOnlyList<PriceBar> historical,
        IReadOnlyList<PriceBar> realtime)
    {
        var byTicks = new Dictionary<long, PriceBar>();
        if (historical is not null)
        {
            foreach (var bar in historical)
            {
                byTicks[bar.Time.Ticks] = bar;
            }
        }

        if (realtime is not null)
        {
            foreach (var bar in realtime)
            {
                byTicks[bar.Time.Ticks] = bar;
            }
        }

        if (byTicks.Count == 0) return Array.Empty<PriceBar>();

        return byTicks.Values
            .OrderBy(bar => bar.Time.Ticks)
            .ToList();
    }

    /// <summary>
    /// Merges daily <paramref name="realtime"/> bars over <paramref name="historical"/> bars. The
    /// result is ordered by <see cref="PriceBar.Time"/>; realtime-only times are appended in order,
    /// history-only bars are kept unchanged, and when both have a bar at the same
    /// <see cref="DateTime.Ticks"/> the history open and realtime close are kept while high, low
    /// and volume are unioned (ignoring non-finite values).
    /// </summary>
    public static IReadOnlyList<PriceBar> MergeDailyOverlay(
        IReadOnlyList<PriceBar> historical,
        IReadOnlyList<PriceBar> realtime)
    {
        var historicalByTicks = new Dictionary<long, PriceBar>();
        if (historical is not null)
        {
            foreach (var bar in historical)
            {
                historicalByTicks[bar.Time.Ticks] = bar;
            }
        }

        var merged = new Dictionary<long, PriceBar>(historicalByTicks);
        if (realtime is not null)
        {
            foreach (var bar in realtime)
            {
                var ticks = bar.Time.Ticks;
                if (historicalByTicks.TryGetValue(ticks, out var historyBar))
                {
                    var time = historyBar.Time;
                    var high = UnionFiniteMax(historyBar.High, bar.High);
                    var low = UnionFiniteMin(historyBar.Low, bar.Low);
                    var volume = UnionFiniteMax(historyBar.Volume, bar.Volume);
                    merged[ticks] = new PriceBar(time, historyBar.Open, high, low, bar.Close, volume);
                }
                else
                {
                    merged[ticks] = bar;
                }
            }
        }

        if (merged.Count == 0) return Array.Empty<PriceBar>();

        return merged.Values
            .OrderBy(bar => bar.Time.Ticks)
            .ToList();
    }

    private static double UnionFiniteMax(double historyValue, double realtimeValue)
    {
        var historyFinite = double.IsFinite(historyValue);
        var realtimeFinite = double.IsFinite(realtimeValue);
        if (historyFinite && realtimeFinite) return Math.Max(historyValue, realtimeValue);
        if (realtimeFinite) return realtimeValue;
        return historyValue;
    }

    private static double UnionFiniteMin(double historyValue, double realtimeValue)
    {
        var historyFinite = double.IsFinite(historyValue);
        var realtimeFinite = double.IsFinite(realtimeValue);
        if (historyFinite && realtimeFinite) return Math.Min(historyValue, realtimeValue);
        if (realtimeFinite) return realtimeValue;
        return historyValue;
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

    private static PriceBar AggregateBucket(DateTime bucketStart, List<PriceBar> items)
    {
        // Aggregate in chronological order so open/close reflect first/last even for unsorted input.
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

        return new PriceBar(bucketStart, first.Open, high, low, last.Close, volume);
    }
}
