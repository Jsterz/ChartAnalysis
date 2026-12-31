using ChartAnalysis.Models;

namespace ChartAnalysis.Services;

/// <summary>
/// Detects the base granularity of an intraday price series and aggregates finer bars into
/// 5, 10, 15 or 30-minute OHLCV buckets without merging across dates.
/// </summary>
public static class ChartBarAggregator
{
    /// <summary>
    /// Returns the smallest positive whole-minute gap between consecutive bars that share the
    /// same <see cref="PriceBar.Time"/>.Date, or null when the series is missing, has fewer than
    /// two bars, or has no same-day gap (for example daily bars).
    /// </summary>
    public static int? DetectBarMinutes(IReadOnlyList<PriceBar>? bars)
    {
        if (bars is null || bars.Count < 2) return null;

        int? smallest = null;
        for (var i = 1; i < bars.Count; i++)
        {
            var previous = bars[i - 1].Time;
            var current = bars[i].Time;
            if (current.Date != previous.Date) continue;

            var gapMinutes = (current - previous).TotalMinutes;
            if (gapMinutes <= 0 || gapMinutes != Math.Floor(gapMinutes)) continue;

            var gap = (int)gapMinutes;
            if (smallest is null || gap < smallest.Value) smallest = gap;
        }

        return smallest;
    }

    /// <summary>
    /// Aggregates <paramref name="bars"/> into <paramref name="targetMinutes"/> buckets
    /// (5, 10, 15 or 30). Returns the original list when the base already matches the target,
    /// and null when the input is missing, the target is unsupported, the base granularity
    /// cannot be detected, or the base is coarser than or does not divide the target.
    /// </summary>
    public static IReadOnlyList<PriceBar>? AggregateToMinutes(
        IReadOnlyList<PriceBar>? bars,
        int targetMinutes)
    {
        if (bars is null || bars.Count == 0) return null;
        if (targetMinutes is not (5 or 10 or 15 or 30)) return null;

        var baseMinutes = DetectBarMinutes(bars);
        if (baseMinutes is null) return null;
        if (baseMinutes.Value == targetMinutes) return bars;
        if (baseMinutes.Value > targetMinutes || targetMinutes % baseMinutes.Value != 0) return null;

        var buckets = new SortedDictionary<(DateTime Date, int Bucket), List<PriceBar>>();
        foreach (var bar in bars)
        {
            var minuteOfDay = (int)(bar.Time - bar.Time.Date).TotalMinutes;
            var bucket = minuteOfDay / targetMinutes;
            var key = (bar.Time.Date, bucket);
            if (!buckets.TryGetValue(key, out var items))
            {
                items = new List<PriceBar>();
                buckets[key] = items;
            }

            items.Add(bar);
        }

        var result = new List<PriceBar>(buckets.Count);
        foreach (var entry in buckets)
        {
            var date = entry.Key.Date;
            var bucket = entry.Key.Bucket;
            var items = entry.Value;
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

            result.Add(new PriceBar(
                date.AddMinutes(bucket * targetMinutes),
                first.Open,
                high,
                low,
                last.Close,
                volume));
        }

        return result;
    }

    /// <summary>
    /// Normalizes <paramref name="bars"/> to <paramref name="targetMinutes"/>: returns the same
    /// list when the base matches, aggregates finer bars, and returns null for invalid targets,
    /// coarser bars, or an undetectable base granularity.
    /// </summary>
    public static IReadOnlyList<PriceBar>? NormalizeToBarMinutes(
        IReadOnlyList<PriceBar>? bars,
        int targetMinutes)
    {
        if (bars is null || bars.Count == 0 || targetMinutes <= 0) return null;

        var baseMinutes = DetectBarMinutes(bars);
        if (baseMinutes is null) return null;
        if (baseMinutes.Value == targetMinutes) return bars;
        if (baseMinutes.Value < targetMinutes) return AggregateToMinutes(bars, targetMinutes);
        return null;
    }
}
