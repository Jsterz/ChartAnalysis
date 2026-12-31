using ChartAnalysis.Models;

namespace ChartAnalysis.Services;

/// <summary>
/// Pure helpers for choosing the primary one-minute source and filling sparse
/// one-minute series with bars from donor sources without overwriting existing timestamps.
/// </summary>
public static class ChartOneMinuteMerger
{
    public const int MaxOneMinuteBars = 1000;

    public static ChartSourceBars? SelectPrimary(IReadOnlyList<ChartSourceBars?> sources)
    {
        if (sources is null)
        {
            return null;
        }

        ChartSourceBars? best = null;
        DateTime bestLast = default;
        foreach (var source in sources)
        {
            if (source is null || source.Bars is null || source.Bars.Count == 0)
            {
                continue;
            }

            var last = source.Bars[^1].Time;
            if (best is null || last > bestLast)
            {
                best = source;
                bestLast = last;
            }
        }

        return best;
    }

    public static ChartSourceBars Merge(
        ChartSourceBars primary,
        IReadOnlyList<ChartSourceBars?>? donors,
        int maxBars = MaxOneMinuteBars)
    {
        ArgumentNullException.ThrowIfNull(primary);
        if (maxBars <= 0)
        {
            maxBars = MaxOneMinuteBars;
        }

        var byTicks = new Dictionary<long, PriceBar>();

        if (primary.Bars is not null)
        {
            foreach (var bar in primary.Bars)
            {
                byTicks[bar.Time.Ticks] = bar;
            }
        }

        var labels = new List<string>();
        AddLabel(labels, primary.Source);

        if (donors is not null)
        {
            foreach (var donor in donors)
            {
                if (donor?.Bars is null || donor.Bars.Count == 0)
                {
                    continue;
                }

                var contributed = false;
                foreach (var bar in donor.Bars)
                {
                    var ticks = bar.Time.Ticks;
                    if (byTicks.ContainsKey(ticks) || !IsValid(bar))
                    {
                        continue;
                    }

                    byTicks[ticks] = bar;
                    contributed = true;
                }

                if (contributed)
                {
                    AddLabel(labels, donor.Source);
                }
            }
        }

        var bars = byTicks.Values
            .OrderBy(bar => bar.Time)
            .ToList();

        if (bars.Count > maxBars)
        {
            bars.RemoveRange(0, bars.Count - maxBars);
        }

        var label = string.Join(" + ", labels);
        return new ChartSourceBars(label, bars, primary.IsRealtime, primary.PreviousClose);
    }

    private static bool IsValid(PriceBar bar)
    {
        return IsPositiveFinite(bar.Open)
            && IsPositiveFinite(bar.High)
            && IsPositiveFinite(bar.Low)
            && IsPositiveFinite(bar.Close)
            && bar.High >= bar.Low;
    }

    private static bool IsPositiveFinite(double value)
    {
        return double.IsFinite(value) && value > 0;
    }

    private static void AddLabel(List<string> labels, string? source)
    {
        var trimmed = source?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return;
        }

        if (labels.Any(existing => string.Equals(existing, trimmed, StringComparison.Ordinal)))
        {
            return;
        }

        labels.Add(trimmed);
    }
}
