namespace ChartAnalysis.Models;

/// <summary>
/// One rung of the structured price ladder parsed from the AI response: a meaningful
/// price level above or below the current price with the estimated chance of reaching
/// it and the chart feature it is based on. Empty until the response supplies a value.
/// </summary>
public sealed class PriceLadderLevel
{
    public decimal? Price { get; set; }
    public string Label { get; set; } = string.Empty;

    /// <summary>
    /// Which side of the current price the level sits on. Values used by the app are
    /// the lowercase strings "resistance" (above) and "support" (below).
    /// </summary>
    public string Side { get; set; } = string.Empty;

    public decimal? Probability { get; set; }

    /// <summary>Optional price target associated with this level, as returned by the AI.</summary>
    public decimal? TargetPrice { get; set; }

    /// <summary>Optional acceptable pullback percentage after reaching this level (0-100).</summary>
    public double? PullbackPercent { get; set; }

    public string Reason { get; set; } = string.Empty;
}
