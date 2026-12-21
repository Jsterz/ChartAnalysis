namespace ChartAnalysis.Models;

/// <summary>
/// One row of the price-ladder card: a meaningful level above or below the current price
/// with its estimated chance of being reached, or the highlighted current-price row the
/// ladder is centred on. Built by <see cref="ChartAnalysis.Services.AnalysisDashboardFactory"/>
/// so the card and the text report always quote the same rows.
/// </summary>
public sealed class PriceLadderDisplayItem
{
    public decimal Price { get; init; }

    /// <summary>The price formatted with the invariant <c>N2</c> pattern, e.g. "22,354.21".</summary>
    public string PriceText { get; init; } = string.Empty;

    /// <summary>
    /// The level's caption: the ladder label returned by the AI, a "Resistance"/"Support"
    /// fallback derived from the row's own side, or "PRICE NOW" on the current row.
    /// </summary>
    public string LabelText { get; init; } = string.Empty;

    /// <summary>The reach probability as display text (e.g. "45%"), or blank when none was returned.</summary>
    public string ProbabilityText { get; init; } = string.Empty;

    /// <summary>The probability shown beside the target price as parenthesized text (e.g. "(45%)"), or blank.</summary>
    public string ProbabilityDisplayText =>
        string.IsNullOrWhiteSpace(ProbabilityText) ? string.Empty : $"({ProbabilityText})";

    /// <summary>The acceptable pullback as parenthesized display text (e.g. "(20%)"), or blank.</summary>
    public string PullbackText { get; init; } = string.Empty;

    /// <summary>The target price formatted like <see cref="PriceText"/>, or blank when none was returned.</summary>
    public string TargetPriceText { get; init; } = string.Empty;

    /// <summary>
    /// Which side of the current price the row sits on: "resistance", "support", or
    /// "current" for the inserted current-price row. Empty when the side is unknown.
    /// </summary>
    public string Side { get; init; } = string.Empty;

    /// <summary>True only for the inserted current-price row.</summary>
    public bool IsCurrent { get; init; }
}
