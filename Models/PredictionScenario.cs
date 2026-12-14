namespace ChartAnalysis.Models;

/// <summary>
/// One major swing scenario shown in the prediction panel. Each scenario carries its own
/// probability and the next two price targets with the estimated chance of reaching them and
/// a short reason describing the chart feature each target is based on.
/// </summary>
public sealed class PredictionScenario
{
    public string Label { get; set; } = string.Empty;
    public decimal? Probability { get; set; }
    public string Target1 { get; set; } = string.Empty;
    public decimal? Target1Probability { get; set; }
    public string Target1Reason { get; set; } = string.Empty;
    public string Target2 { get; set; } = string.Empty;
    public decimal? Target2Probability { get; set; }
    public string Target2Reason { get; set; } = string.Empty;
}
