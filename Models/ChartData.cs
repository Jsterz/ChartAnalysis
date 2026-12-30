namespace ChartAnalysis.Models;

/// <summary>Time windows offered by the index chart view.</summary>
public enum ChartTimeframe
{
    OneDay = 0,
    FiveDays = 1,
    OneMonth = 2,
    ThreeMonths = 3,
    SixMonths = 4,
    YearToDate = 5,
    OneYear = 6,
    FiveYears = 7,
    All = 8,
}

/// <summary>
/// Maps each <see cref="ChartTimeframe"/> to the labels and provider parameters used by
/// the chart view.
/// </summary>
public static class ChartTimeframes
{
    /// <summary>Every timeframe, in enum order.</summary>
    public static readonly IReadOnlyList<ChartTimeframe> All = new[]
    {
        ChartTimeframe.OneDay,
        ChartTimeframe.FiveDays,
        ChartTimeframe.OneMonth,
        ChartTimeframe.ThreeMonths,
        ChartTimeframe.SixMonths,
        ChartTimeframe.YearToDate,
        ChartTimeframe.OneYear,
        ChartTimeframe.FiveYears,
        ChartTimeframe.All,
    };

    /// <summary>
    /// Returns the load priority for <paramref name="timeframe"/>; lower numbers indicate
    /// shorter timeframes and are fetched first.
    /// </summary>
    public static int LoadPriority(ChartTimeframe timeframe) => timeframe switch
    {
        ChartTimeframe.OneDay => 0,
        ChartTimeframe.FiveDays => 1,
        ChartTimeframe.OneMonth => 2,
        ChartTimeframe.ThreeMonths => 3,
        ChartTimeframe.SixMonths => 4,
        ChartTimeframe.YearToDate => 5,
        ChartTimeframe.OneYear => 6,
        ChartTimeframe.FiveYears => 7,
        ChartTimeframe.All => 8,
        _ => 9,
    };

    /// <summary>
    /// Decides whether a live-refresh tick should reload the full series for
    /// <paramref name="timeframe"/>. Returns true when no series is loaded or its last full
    /// load time is unknown. Intraday panes (<see cref="ChartTimeframe.OneDay"/> and
    /// <see cref="ChartTimeframe.FiveDays"/>) reload every tick; the hourly pane
    /// (<see cref="ChartTimeframe.OneMonth"/>) reloads at most once per clock hour; daily and
    /// coarser timeframes reload at most once per local calendar day. In between, the live
    /// quote keeps the current bar fresh.
    /// </summary>
    public static bool ShouldReloadSeriesOnTick(
        ChartTimeframe timeframe,
        bool hasSeries,
        DateTime? lastFullLoadAtLocal,
        DateTime nowLocal)
    {
        if (!hasSeries || lastFullLoadAtLocal is null) return true;

        var last = lastFullLoadAtLocal.Value;
        return timeframe switch
        {
            ChartTimeframe.OneDay or ChartTimeframe.FiveDays => true,
            ChartTimeframe.OneMonth => last.Date != nowLocal.Date || last.Hour != nowLocal.Hour,
            _ => last.Date != nowLocal.Date,
        };
    }

    public static string Label(ChartTimeframe timeframe) => timeframe switch
    {
        ChartTimeframe.OneDay => "1D",
        ChartTimeframe.FiveDays => "5D",
        ChartTimeframe.OneMonth => "1M",
        ChartTimeframe.ThreeMonths => "3M",
        ChartTimeframe.SixMonths => "6M",
        ChartTimeframe.YearToDate => "YTD",
        ChartTimeframe.OneYear => "1Y",
        ChartTimeframe.FiveYears => "5Y",
        ChartTimeframe.All => "All",
        _ => "1D",
    };

    public static string YahooRange(ChartTimeframe timeframe) => timeframe switch
    {
        ChartTimeframe.OneDay => "1d",
        ChartTimeframe.FiveDays => "5d",
        ChartTimeframe.OneMonth => "1mo",
        ChartTimeframe.ThreeMonths => "3mo",
        ChartTimeframe.SixMonths => "6mo",
        ChartTimeframe.YearToDate => "ytd",
        ChartTimeframe.OneYear => "1y",
        ChartTimeframe.FiveYears => "5y",
        ChartTimeframe.All => "max",
        _ => "1d",
    };

    public static string YahooInterval(ChartTimeframe timeframe) => timeframe switch
    {
        ChartTimeframe.OneDay => "5m",
        ChartTimeframe.FiveDays => "15m",
        ChartTimeframe.OneMonth => "60m",
        ChartTimeframe.ThreeMonths => "1d",
        ChartTimeframe.SixMonths => "1d",
        ChartTimeframe.YearToDate => "1d",
        ChartTimeframe.OneYear => "1d",
        ChartTimeframe.FiveYears => "1wk",
        ChartTimeframe.All => "1mo",
        _ => "5m",
    };

    /// <summary>Minutes per bar for intraday timeframes; 0 for daily or coarser bars.</summary>
    public static int BarMinutes(ChartTimeframe timeframe) => timeframe switch
    {
        ChartTimeframe.OneDay => 5,
        ChartTimeframe.FiveDays => 15,
        _ => 0,
    };

    public static bool IsIntraday(ChartTimeframe timeframe) => BarMinutes(timeframe) > 0;

    public static string TencentPeriod(ChartTimeframe timeframe) => timeframe switch
    {
        ChartTimeframe.OneDay => "m5",
        ChartTimeframe.FiveDays => "m15",
        ChartTimeframe.OneMonth => "day",
        ChartTimeframe.ThreeMonths => "day",
        ChartTimeframe.SixMonths => "day",
        ChartTimeframe.YearToDate => "day",
        ChartTimeframe.OneYear => "day",
        ChartTimeframe.FiveYears => "week",
        ChartTimeframe.All => "month",
        _ => "m5",
    };

    public static int TencentBarCount(ChartTimeframe timeframe) => timeframe switch
    {
        ChartTimeframe.OneDay => 100,
        ChartTimeframe.FiveDays => 400,
        ChartTimeframe.OneMonth => 120,
        ChartTimeframe.ThreeMonths => 120,
        ChartTimeframe.SixMonths => 160,
        ChartTimeframe.YearToDate => 260,
        ChartTimeframe.OneYear => 320,
        ChartTimeframe.FiveYears => 640,
        ChartTimeframe.All => 320,
        _ => 100,
    };

    /// <summary>Parses a label ("1D", "YTD", "All") or enum name; falls back to <see cref="ChartTimeframe.OneDay"/>.</summary>
    public static ChartTimeframe Parse(string? label)
    {
        if (string.IsNullOrWhiteSpace(label)) return ChartTimeframe.OneDay;

        var trimmed = label.Trim();
        foreach (var timeframe in All)
        {
            if (string.Equals(Label(timeframe), trimmed, StringComparison.OrdinalIgnoreCase)
                || string.Equals(timeframe.ToString(), trimmed, StringComparison.OrdinalIgnoreCase))
            {
                return timeframe;
            }
        }

        return ChartTimeframe.OneDay;
    }
}

/// <summary>One OHLCV bar of a price series.</summary>
public readonly record struct PriceBar(
    DateTime Time,
    double Open,
    double High,
    double Low,
    double Close,
    double Volume);

/// <summary>A latest-price snapshot for a symbol, optionally with the prior session close.</summary>
public readonly record struct ChartQuote(
    double Price,
    double? PreviousClose,
    DateTime? Time,
    string Source);

/// <summary>
/// Provider symbols for one instrument shown in the chart view. <see cref="EastmoneySymbol"/>
/// is the Eastmoney secid (for example <c>100.HSI</c> or <c>116.00700</c>), or blank when the
/// instrument has no Eastmoney mapping.
/// </summary>
public sealed record ChartSymbol(
    string Key,
    string DisplayName,
    string YahooSymbol,
    string TencentSymbol,
    string StooqSymbol,
    string EastmoneySymbol = "");

/// <summary>Which indicator overlays and panels are enabled for a chart render.</summary>
public readonly record struct ChartRenderOptions(
    bool ShowMovingAverages,
    bool ShowRsi,
    bool ShowMacd);

/// <summary>An immutable price series plus the metadata needed to render it.</summary>
public sealed class ChartSeries
{
    public ChartSeries(
        string symbol,
        string displayName,
        ChartTimeframe timeframe,
        IReadOnlyList<PriceBar> bars,
        string source,
        DateTime fetchedAtUtc,
        bool isIntraday,
        int barMinutes,
        double? previousClose = null)
    {
        Symbol = symbol;
        DisplayName = displayName;
        Timeframe = timeframe;
        Bars = bars;
        Source = source;
        FetchedAtUtc = fetchedAtUtc;
        IsIntraday = isIntraday;
        BarMinutes = barMinutes;
        PreviousClose = previousClose;
    }

    public string Symbol { get; }
    public string DisplayName { get; }
    public ChartTimeframe Timeframe { get; }
    public IReadOnlyList<PriceBar> Bars { get; }
    public string Source { get; }
    public DateTime FetchedAtUtc { get; }
    public bool IsIntraday { get; }
    public int BarMinutes { get; }
    public double? PreviousClose { get; }

    public ChartSeries WithBars(IReadOnlyList<PriceBar> bars, double? previousClose = null) =>
        new(Symbol, DisplayName, Timeframe, bars, Source, FetchedAtUtc, IsIntraday, BarMinutes, previousClose);

    public ChartSeries WithDisplayName(string displayName) =>
        new(Symbol, displayName, Timeframe, Bars, Source, FetchedAtUtc, IsIntraday, BarMinutes, PreviousClose);
}

/// <summary>A price series and its computed indicator series, ready to draw.</summary>
public sealed class ChartRenderData
{
    public ChartRenderData(
        ChartSeries series,
        ChartRenderOptions options,
        IReadOnlyList<double?> ema5,
        IReadOnlyList<double?> ema20,
        IReadOnlyList<double?> ema50,
        IReadOnlyList<double?> ema200,
        IReadOnlyList<double?> rsi14,
        IReadOnlyList<double?> macd,
        IReadOnlyList<double?> macdSignal,
        IReadOnlyList<double?> macdHistogram)
    {
        Series = series;
        Options = options;
        Ema5 = ema5;
        Ema20 = ema20;
        Ema50 = ema50;
        Ema200 = ema200;
        Rsi14 = rsi14;
        Macd = macd;
        MacdSignal = macdSignal;
        MacdHistogram = macdHistogram;
    }

    public ChartSeries Series { get; }
    public ChartRenderOptions Options { get; }
    public IReadOnlyList<PriceBar> Bars => Series.Bars;
    public IReadOnlyList<double?> Ema5 { get; }
    public IReadOnlyList<double?> Ema20 { get; }
    public IReadOnlyList<double?> Ema50 { get; }
    public IReadOnlyList<double?> Ema200 { get; }
    public IReadOnlyList<double?> Rsi14 { get; }
    public IReadOnlyList<double?> Macd { get; }
    public IReadOnlyList<double?> MacdSignal { get; }
    public IReadOnlyList<double?> MacdHistogram { get; }
}
