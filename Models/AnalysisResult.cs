using System.Text.Json.Serialization;

namespace ChartAnalysis.Models;

public sealed class AnalysisResult
{
    public string Trend { get; set; } = "Unknown";
    public string TrendConfidence { get; set; } = string.Empty;
    public string ReversalSignal { get; set; } = "None";
    public string ReversalProbability { get; set; } = string.Empty;
    public decimal? CurrentPrice { get; set; }

    // Bull/bear probability split for the verdict panel, exactly as the provider returned
    // it (0-100 percentages). Null when the response omits them.
    public decimal? BullProbability { get; set; }
    public decimal? BearProbability { get; set; }

    public List<string> PossibleSignals { get; set; } = new();
    public string SignalBias { get; set; } = string.Empty;
    public List<string> VisibleTimeframes { get; set; } = new();
    public string DecisionTimeframe { get; set; } = string.Empty;
    public string ReversalTimeframe { get; set; } = string.Empty;
    public string SwingHorizon { get; set; } = string.Empty;
    public string Timeframe { get; set; } = string.Empty;
    public string DataQuality { get; set; } = string.Empty;

    public List<string> Indicators { get; set; } = new();
    public List<string> SupportLevels { get; set; } = new();
    public List<string> ResistanceLevels { get; set; } = new();

    // Structured price ladder parsed from the AI response: the nearest meaningful levels
    // above and below the current price with their own probabilities. Empty when the
    // response only carries the legacy support/resistance strings.
    public List<PriceLadderLevel> PriceLadder { get; set; } = new();

    public List<string> Evidence { get; set; } = new();
    public string NewsContext { get; set; } = string.Empty;

    // The single most market-moving supplied news item for the captured chart, or null
    // when the response contains no relevant news highlight.
    public NewsHighlight? NewsHighlight { get; set; }

    // Swing prediction: each scenario is labelled as a reversal or continuation setup on the
    // bull or bear side, carries its own probability, and exposes its next two targets with
    // the estimated chance of reaching them.
    public List<PredictionScenario> Predictions { get; set; } = new();

    public string Rationale { get; set; } = string.Empty;
    public string Recommendation { get; set; } = string.Empty;
    public string RiskNote { get; set; } = string.Empty;

    [JsonIgnore]
    public string RawJson { get; set; } = string.Empty;

    [JsonIgnore]
    public string TrendNormalized
    {
        get
        {
            var value = Trend?.ToLowerInvariant() ?? string.Empty;
            if (value.Contains("bull")) return "Bullish";
            if (value.Contains("bear")) return "Bearish";
            if (value.Contains("side") || value.Contains("range") || value.Contains("neutral")) return "Sideways";
            return string.IsNullOrWhiteSpace(Trend) ? "Unknown" : Trend!;
        }
    }

    [JsonIgnore]
    public string ReversalNormalized
    {
        get
        {
            var value = ReversalSignal?.ToLowerInvariant() ?? string.Empty;
            if (value.Contains("bull")) return "Bullish reversal";
            if (value.Contains("bear")) return "Bearish reversal";
            if (value.Contains("high") || value.Contains("warning") || value.Contains("watch")) return "Reversal warning";
            if (value.Contains("none") || value.Contains("no reversal")) return "No reversal signal";
            return string.IsNullOrWhiteSpace(ReversalSignal) ? "Unknown" : ReversalSignal!;
        }
    }

    [JsonIgnore]
    public string Summary => string.IsNullOrWhiteSpace(Rationale)
        ? (string.IsNullOrWhiteSpace(Recommendation) ? "No summary returned." : Recommendation)
        : Rationale;
}
