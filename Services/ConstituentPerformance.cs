namespace ChartAnalysis.Services;

/// <summary>
/// Computes weekly and monthly percentage changes for an index constituent
/// from its ascending daily closing prices.
/// </summary>
public static class ConstituentPerformance
{
    private const int WeeklySessions = 6;
    private const int MonthlySessions = 22;

    /// <summary>
    /// Computes the weekly (five sessions back) and monthly (21 sessions back)
    /// percentage change from <paramref name="closes"/>, oldest first.
    /// Non-finite values are ignored. A change is null when there are too few
    /// closes or the baseline close is not positive.
    /// </summary>
    public static (double? Weekly, double? Monthly) Compute(IReadOnlyList<double>? closes)
    {
        if (closes is null || closes.Count == 0) return (null, null);

        var finite = new List<double>(closes.Count);
        foreach (var close in closes)
        {
            if (double.IsFinite(close)) finite.Add(close);
        }
        if (finite.Count == 0) return (null, null);

        var latest = finite[^1];
        return (ChangeOver(finite, WeeklySessions, latest), ChangeOver(finite, MonthlySessions, latest));
    }

    private static double? ChangeOver(IReadOnlyList<double> closes, int offset, double latest)
    {
        if (closes.Count < offset) return null;
        var baseline = closes[^offset];
        if (baseline <= 0) return null;
        return (latest - baseline) / baseline * 100;
    }
}
