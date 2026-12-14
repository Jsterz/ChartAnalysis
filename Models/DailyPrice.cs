namespace ChartAnalysis.Models;

/// <summary>
/// One daily OHLC session used by the heavyweight stock history chart.
/// </summary>
public sealed record DailyPrice(
    DateTime Date,
    double Open,
    double High,
    double Low,
    double Close,
    double Volume);
