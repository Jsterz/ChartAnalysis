using ChartAnalysis.Models;

namespace ChartAnalysis.Services;

/// <summary>
/// Stitches lower-timeframe intraday bars (typically 5-minute) into full 60-minute OHLCV candles.
/// Buckets are anchored at each trading session's open when a market schedule is available and
/// otherwise fall back to clock-hour buckets.
/// </summary>
public static class ChartHourlyStitcher
{
    private const int TargetMinutes = 60;

    /// <summary>
    /// Sorts and deduplicates <paramref name="lowerBars"/> by <see cref="PriceBar.Time"/> ticks
    /// (the last bar wins for a duplicate timestamp) and aggregates them into 60-minute candles.
    /// Returns an empty list when fewer than two distinct bars remain. With a market schedule the
    /// buckets are session-anchored (<see cref="ChartSessionAggregator.AggregateToMinutes"/>);
    /// without one, the detected base granularity must be intraday and no coarser than 60 minutes
    /// (<see cref="ChartBarAggregator.DetectBarMinutes"/>): 60-minute bars pass through via
    /// <see cref="ChartBarAggregator.NormalizeToBarMinutes"/>, finer bars it cannot normalise are
    /// aggregated into clock-hour buckets, and undetectable (e.g. daily) or coarser series return
    /// an empty list.
    /// </summary>
    public static IReadOnlyList<PriceBar> Stitch(IReadOnlyList<PriceBar> lowerBars, MarketIndex? market)
    {
        if (lowerBars is null || lowerBars.Count == 0) return Array.Empty<PriceBar>();

        var byTicks = new Dictionary<long, PriceBar>();
        foreach (var bar in lowerBars)
        {
            byTicks[bar.Time.Ticks] = bar;
        }

        if (byTicks.Count < 2) return Array.Empty<PriceBar>();

        var bars = byTicks.Values
            .OrderBy(bar => bar.Time.Ticks)
            .ToList();

        if (market?.Sessions is { Count: > 0 } sessions)
        {
            return ChartSessionAggregator.AggregateToMinutes(bars, sessions, TargetMinutes);
        }

        var baseMinutes = ChartBarAggregator.DetectBarMinutes(bars);
        if (baseMinutes is null || baseMinutes.Value > TargetMinutes)
        {
            return Array.Empty<PriceBar>();
        }

        var normalized = ChartBarAggregator.NormalizeToBarMinutes(bars, TargetMinutes);
        return normalized ?? AggregateClockHours(bars);
    }

    /// <summary>
    /// Maps <paramref name="time"/> to the 60-minute bucket start used by <see cref="Stitch"/>:
    /// when a session in <paramref name="market"/> contains the time, elapsed minutes from the
    /// session open are floored to 60 minutes; otherwise the clock time is floored to the hour.
    /// </summary>
    public static DateTime SessionBucketStart(DateTime time, MarketIndex? market)
    {
        if (market?.Sessions is { Count: > 0 } sessions)
        {
            var timeOfDay = time.TimeOfDay;
            for (var i = 0; i < sessions.Count; i++)
            {
                var session = sessions[i];
                if (!session.Contains(timeOfDay)) continue;

                var sessionOpen = time.Date + session.Open;
                var elapsedMinutes = (time - sessionOpen).TotalMinutes;
                var bucketIndex = (int)Math.Floor(elapsedMinutes / TargetMinutes);
                return sessionOpen.AddMinutes(bucketIndex * TargetMinutes);
            }
        }

        return time.Date.AddHours(time.Hour);
    }

    /// <summary>
    /// Aggregates already-sorted bars into clock-hour buckets (open = first open, high = max,
    /// low = min, close = last close). Non-finite and non-positive volumes are ignored.
    /// </summary>
    private static IReadOnlyList<PriceBar> AggregateClockHours(IReadOnlyList<PriceBar> sortedBars)
    {
        var result = new List<PriceBar>();
        DateTime? bucketStart = null;
        double open = 0;
        double high = 0;
        double low = 0;
        double close = 0;
        double volume = 0;

        foreach (var bar in sortedBars)
        {
            var start = bar.Time.Date.AddHours(bar.Time.Hour);
            if (bucketStart is null || bucketStart.Value != start)
            {
                if (bucketStart is not null)
                {
                    result.Add(new PriceBar(bucketStart.Value, open, high, low, close, volume));
                }

                bucketStart = start;
                open = bar.Open;
                high = bar.High;
                low = bar.Low;
                close = bar.Close;
                volume = 0;
            }
            else
            {
                if (bar.High > high) high = bar.High;
                if (bar.Low < low) low = bar.Low;
                close = bar.Close;
            }

            if (HasPositiveVolume(bar.Volume)) volume += bar.Volume;
        }

        if (bucketStart is not null)
        {
            result.Add(new PriceBar(bucketStart.Value, open, high, low, close, volume));
        }

        return result;
    }

    private static bool HasPositiveVolume(double volume) => double.IsFinite(volume) && volume > 0;
}
