using ChartAnalysis.Models;

namespace ChartAnalysis.Services;

/// <summary>
/// Pure helpers for incremental chart-series refreshes: how much history to request, provider
/// date windows, and timestamp-based merging of an existing series with a fetched delta.
/// </summary>
public static class ChartSeriesDelta
{
    public const int OverlapBars = 2;

    public static TimeSpan BarSpan(ChartTimeframe timeframe) => timeframe switch
    {
        ChartTimeframe.OneDay => TimeSpan.FromMinutes(5),
        ChartTimeframe.FiveDays => TimeSpan.FromMinutes(15),
        ChartTimeframe.OneMonth => TimeSpan.FromMinutes(60),
        ChartTimeframe.ThreeMonths or ChartTimeframe.SixMonths or ChartTimeframe.YearToDate or ChartTimeframe.OneYear => TimeSpan.FromDays(1),
        ChartTimeframe.FiveYears => TimeSpan.FromDays(7),
        ChartTimeframe.All => TimeSpan.FromDays(30),
        _ => TimeSpan.FromMinutes(5),
    };

    public static int MaxBars(ChartTimeframe timeframe) => ChartTimeframes.TencentBarCount(timeframe);

    public static int RequestBarCount(ChartTimeframe timeframe, DateTime lastBarTimeLocal, DateTime nowLocal)
    {
        var elapsed = nowLocal - lastBarTimeLocal;
        if (elapsed < TimeSpan.Zero) elapsed = TimeSpan.Zero;

        var span = BarSpan(timeframe);
        var missingBars = (int)Math.Ceiling(elapsed.TotalMinutes / span.TotalMinutes);
        var requested = Math.Max(OverlapBars + 1, missingBars + OverlapBars);
        return Math.Min(requested, MaxBars(timeframe));
    }

    public static DateTime YahooPeriod1Utc(
        ChartTimeframe timeframe,
        DateTime lastBarTimeLocal,
        DateTime nowLocal,
        DateTime nowUtc)
    {
        var elapsed = nowLocal - lastBarTimeLocal;
        if (elapsed < TimeSpan.Zero) elapsed = TimeSpan.Zero;

        return nowUtc - elapsed - (BarSpan(timeframe) * OverlapBars);
    }

    public static DateTime StooqFromDate(DateTime lastBarTimeLocal) => lastBarTimeLocal.Date.AddDays(-1);

    public static DateTime StooqToDate(DateTime nowLocal) => nowLocal.Date.AddDays(1);

    public static ChartSeries Merge(ChartSeries existing, ChartSeries fetched)
    {
        ArgumentNullException.ThrowIfNull(existing);
        ArgumentNullException.ThrowIfNull(fetched);

        if (!string.Equals(existing.Symbol, fetched.Symbol, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"Cannot merge series with different symbols: '{existing.Symbol}' and '{fetched.Symbol}'.",
                nameof(fetched));
        }

        if (existing.Timeframe != fetched.Timeframe)
        {
            throw new ArgumentException(
                $"Cannot merge series with different timeframes: {existing.Timeframe} and {fetched.Timeframe}.",
                nameof(fetched));
        }

        var byTime = new Dictionary<long, PriceBar>(existing.Bars.Count + fetched.Bars.Count);
        foreach (var bar in existing.Bars)
        {
            byTime[bar.Time.Ticks] = bar;
        }

        foreach (var bar in fetched.Bars)
        {
            byTime[bar.Time.Ticks] = bar;
        }

        var merged = byTime.Values.OrderBy(bar => bar.Time).ToList();
        var maxBars = MaxBars(existing.Timeframe);
        if (merged.Count > maxBars)
        {
            merged.RemoveRange(0, merged.Count - maxBars);
        }

        return new ChartSeries(
            existing.Symbol,
            existing.DisplayName,
            existing.Timeframe,
            merged,
            existing.Source,
            DateTime.UtcNow,
            existing.IsIntraday,
            existing.BarMinutes,
            existing.PreviousClose ?? fetched.PreviousClose);
    }

    public static bool HasNewOrChangedBars(ChartSeries before, ChartSeries after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);

        if (before.Bars.Count != after.Bars.Count) return true;

        for (var i = 0; i < before.Bars.Count; i++)
        {
            if (!before.Bars[i].Equals(after.Bars[i])) return true;
        }

        return false;
    }
}
