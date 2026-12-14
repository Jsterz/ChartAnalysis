namespace ChartAnalysis.Models;

/// <summary>
/// A timeframe label in the analysis details. The swing decision timeframe is highlighted.
/// </summary>
public sealed class TimeframeDisplayItem
{
    public string Text { get; set; } = string.Empty;
    public bool IsDecision { get; set; }
}
