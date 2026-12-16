namespace ChartAnalysis.Models;

/// <summary>
/// The single most market-moving news item the AI highlights for the captured chart,
/// copied from the supplied news context rather than invented. All fields stay empty
/// until the response supplies them.
/// </summary>
public sealed class NewsHighlight
{
    public string Headline { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;

    /// <summary>e.g. "2 hours ago"; empty when the supplied item has no age.</summary>
    public string Age { get; set; } = string.Empty;

    public string Summary { get; set; } = string.Empty;
}
