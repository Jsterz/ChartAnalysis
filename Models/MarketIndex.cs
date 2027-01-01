namespace ChartAnalysis.Models;

/// <summary>
/// One continuous trading session, expressed in the exchange's local time.
/// </summary>
public readonly record struct MarketSession(TimeSpan Open, TimeSpan Close)
{
    public bool Contains(TimeSpan time) => time >= Open && time < Close;
}

/// <summary>
/// A single exchange-local date on which the market closes early (a half-day).
/// Sessions opening at or after <paramref name="Close"/> are cancelled and the
/// remaining sessions are truncated to end at that time.
/// </summary>
public readonly record struct MarketEarlyClose(DateOnly Date, TimeSpan Close);

/// <summary>
/// A market index the app can capture and analyze, together with its heavyweight
/// constituents and cash-market trading schedule.
/// </summary>
public sealed class MarketIndex
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string ShortName { get; init; } = string.Empty;

    /// <summary>Text used to auto-select a browser window or tab showing this index.</summary>
    public string WindowKeyword { get; init; } = string.Empty;

    /// <summary>Yahoo Finance chart symbol, e.g. "^HSI".</summary>
    public string ChartYahooSymbol { get; init; } = string.Empty;

    /// <summary>Quote-feed symbol used for the index's live quote, e.g. "hkHSI".</summary>
    public string ChartQuoteSymbol { get; init; } = string.Empty;

    public string MarketName { get; init; } = string.Empty;
    public string TimeZoneId { get; init; } = "UTC";
    public string TimeZoneAbbreviation { get; init; } = "UTC";
    public IReadOnlyList<MarketSession> Sessions { get; init; } = Array.Empty<MarketSession>();

    /// <summary>Exchange-local half-day early closes; empty when the index never closes early.</summary>
    public IReadOnlyList<MarketEarlyClose> EarlyCloses { get; init; } = Array.Empty<MarketEarlyClose>();

    /// <summary>Heavyweights sorted highest index weight first, with ranks already assigned.</summary>
    public IReadOnlyList<IndexConstituent> Heavyweights { get; init; } = Array.Empty<IndexConstituent>();

    public bool HasQuoteData => Heavyweights.Any(
        constituent => !string.IsNullOrWhiteSpace(constituent.QuoteSymbol));

    /// <summary>
    /// True when the configured live quote sources (Tencent's batch and per-symbol
    /// feed, Eastmoney's per-symbol quote) cover this index's market. When false
    /// the heavyweight list is filled from daily history only (Day % is the latest
    /// close against the previous close) and no live quote requests are attempted;
    /// the chart panes are unaffected (Yahoo Finance history covers every market).
    /// </summary>
    public bool SupportsLiveQuotes { get; init; } = true;

    public string DisplayName => string.Equals(Name, ShortName, StringComparison.OrdinalIgnoreCase)
        ? Name
        : $"{Name} ({ShortName})";

    public string SessionDescription
    {
        get
        {
            if (Sessions.Count == 0) return TimeZoneAbbreviation;

            var sessions = string.Join(
                " / ",
                Sessions.Select(session => $"{FormatTime(session.Open)}–{FormatTime(session.Close)}"));
            return $"{sessions} {TimeZoneAbbreviation}";
        }
    }

    public override string ToString() => DisplayName;

    private static string FormatTime(TimeSpan time) =>
        $"{time.Hours:00}:{time.Minutes:00}";
}
