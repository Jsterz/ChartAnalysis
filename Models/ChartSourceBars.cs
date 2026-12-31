namespace ChartAnalysis.Models;

/// <summary>
/// The bars returned by one chart source, together with the source label and whether the
/// series is a real-time (live-session) result rather than a delayed or historical one.
/// <paramref name="DerivedFrom"/> names the lower timeframe the bars were aggregated from
/// (for example "5m" or "1m"), or is null when the bars were fetched natively at the
/// requested interval.
/// </summary>
public sealed record ChartSourceBars(
    string Source,
    IReadOnlyList<PriceBar> Bars,
    bool IsRealtime,
    double? PreviousClose = null,
    string? DerivedFrom = null);
