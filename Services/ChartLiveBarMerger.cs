using System;
using System.Collections.Generic;
using ChartAnalysis.Models;

namespace ChartAnalysis.Services;

/// <summary>
/// A referenced series of finer (or equal) bars used to supply wick range and volume for a bucket.
/// </summary>
public readonly record struct ChartReferenceSeries(int BarMinutes, IReadOnlyList<PriceBar> Bars);

/// <summary>
/// Applies the current shared price to a chart series as a live bar update. All methods are pure
/// and never mutate their inputs; the input series is returned unchanged when no update applies.
/// </summary>
public static class ChartLiveBarMerger
{
    /// <summary>
    /// Aligns <paramref name="series"/> with the latest <paramref name="shared"/> price. Appends a
    /// synthetic bar when the shared price belongs to a newer bucket, patches the newest bar when it
    /// falls inside the newest bucket, and returns the same series when nothing changes.
    /// </summary>
    public static ChartSeries AlignToSharedPrice(
        ChartSeries series,
        ChartSharedPrice shared,
        MarketIndex? market,
        IReadOnlyList<ChartReferenceSeries>? references = null)
    {
        ArgumentNullException.ThrowIfNull(series);

        var price = shared.Price;
        if (!double.IsFinite(price) || price <= 0) return series;

        var bars = series.Bars;
        if (bars is null || bars.Count == 0)
        {
            var time = shared.Time ?? DateTime.Now;
            var bar = new PriceBar(time, price, price, price, price, 0);
            return series.WithBars(new[] { bar }, series.PreviousClose);
        }

        var last = bars[bars.Count - 1];
        var target = ResolveTargetTime(series, shared, market, last.Time);

        if (target < last.Time) return series;

        if (target == last.Time)
        {
            return PatchBar(series, bars, bars.Count - 1, price, market, references);
        }

        // Never duplicate an existing timestamp (defensive for unsorted input series).
        for (var i = 0; i < bars.Count; i++)
        {
            if (bars[i].Time == target)
            {
                return PatchBar(series, bars, i, price, market, references);
            }
        }

        var found = TryGetReferenceRange(series, target, market, references, out var refOpen, out var refHigh, out var refLow, out var refVolume);
        var fallbackOpen = double.IsFinite(last.Close) && last.Close > 0 ? last.Close : price;
        var open = found && double.IsFinite(refOpen) && refOpen > 0 ? refOpen : fallbackOpen;
        var high = found ? Math.Max(open, Math.Max(price, refHigh)) : Math.Max(open, price);
        var low = found ? Math.Min(open, Math.Min(price, refLow)) : Math.Min(open, price);
        var volume = found ? refVolume : 0;
        var synthetic = new PriceBar(
            target,
            open,
            high,
            low,
            price,
            volume);

        var appended = new PriceBar[bars.Count + 1];
        for (var i = 0; i < bars.Count; i++)
        {
            appended[i] = bars[i];
        }

        appended[bars.Count] = synthetic;
        return series.WithBars(appended, series.PreviousClose);
    }

    private static ChartSeries PatchBar(
        ChartSeries series,
        IReadOnlyList<PriceBar> bars,
        int index,
        double price,
        MarketIndex? market,
        IReadOnlyList<ChartReferenceSeries>? references)
    {
        var existing = bars[index];
        var high = Math.Max(existing.High, price);
        var low = Math.Min(existing.Low, price);
        if (TryGetReferenceRange(series, existing.Time, market, references, out _, out var refHigh, out var refLow, out _))
        {
            high = Math.Max(high, refHigh);
            low = Math.Min(low, refLow);
        }
        if (existing.Close == price && existing.High == high && existing.Low == low)
        {
            return series;
        }

        var updated = new PriceBar[bars.Count];
        for (var i = 0; i < bars.Count; i++)
        {
            updated[i] = bars[i];
        }

        updated[index] = existing with { Close = price, High = high, Low = low };
        return series.WithBars(updated, series.PreviousClose);
    }

    private static DateTime ResolveTargetTime(
        ChartSeries series,
        ChartSharedPrice shared,
        MarketIndex? market,
        DateTime lastTime)
    {
        if (shared.Time is not { } time) return lastTime;
        return BucketStartForTime(series, time, market);
    }

    private static DateTime BucketStartForTime(ChartSeries series, DateTime time, MarketIndex? market)
    {
        var timeframeMinutes = ChartTimeframes.BarMinutes(series.Timeframe);
        if (timeframeMinutes == 0)
        {
            return time.Date;
        }

        if (timeframeMinutes == 60 || series.BarMinutes == 60)
        {
            return SessionHourBucketStart(time, market);
        }

        var barMinutes = series.BarMinutes > 0 ? series.BarMinutes : timeframeMinutes;
        if (barMinutes <= 0) return time;

        var minuteOfDay = (int)Math.Floor(time.TimeOfDay.TotalMinutes);
        var bucketMinutes = (minuteOfDay / barMinutes) * barMinutes;
        return time.Date.AddMinutes(bucketMinutes);
    }

    private static bool TryGetReferenceRange(
        ChartSeries series,
        DateTime bucket,
        MarketIndex? market,
        IReadOnlyList<ChartReferenceSeries>? references,
        out double open,
        out double high,
        out double low,
        out double volume)
    {
        open = double.NaN;
        high = 0;
        low = 0;
        volume = 0;
        if (references is null || references.Count == 0) return false;

        for (var r = 0; r < references.Count; r++)
        {
            var bars = references[r].Bars;
            if (bars is null || bars.Count == 0) continue;

            var matched = false;
            var earliestTime = DateTime.MaxValue;
            var earliestOpen = double.NaN;
            var rHigh = double.NegativeInfinity;
            var rLow = double.PositiveInfinity;
            var rVolume = 0d;

            for (var i = 0; i < bars.Count; i++)
            {
                var bar = bars[i];
                if (BucketStartForTime(series, bar.Time, market) != bucket) continue;
                if (!double.IsFinite(bar.High) || !double.IsFinite(bar.Low)) continue;

                if (!matched || bar.Time < earliestTime)
                {
                    earliestTime = bar.Time;
                    earliestOpen = bar.Open;
                }

                matched = true;
                if (bar.High > rHigh) rHigh = bar.High;
                if (bar.Low < rLow) rLow = bar.Low;
                if (double.IsFinite(bar.Volume) && bar.Volume >= 0) rVolume += bar.Volume;
            }

            if (!matched) continue;

            open = earliestOpen;
            high = rHigh;
            low = rLow;
            volume = rVolume;
            return true;
        }

        return false;
    }

    private static DateTime SessionHourBucketStart(DateTime time, MarketIndex? market)
    {
        var sessions = market?.Sessions;
        if (sessions is { Count: > 0 })
        {
            var timeOfDay = time.TimeOfDay;
            for (var i = 0; i < sessions.Count; i++)
            {
                if (!sessions[i].Contains(timeOfDay)) continue;

                var sessionOpen = time.Date + sessions[i].Open;
                var elapsedMinutes = (time - sessionOpen).TotalMinutes;
                var bucketIndex = (int)Math.Floor(elapsedMinutes / 60d);
                return sessionOpen.AddMinutes(bucketIndex * 60);
            }
        }

        return time.Date.AddHours(time.Hour);
    }
}
