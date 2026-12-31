using System;
using System.Collections.Generic;

namespace ChartAnalysis.Models;

/// <summary>
/// One chart data source in the app's compiled-in source catalog.
/// </summary>
public sealed record ChartSourceInfo(
    string Name,
    string Access,
    string HsiSymbol,
    string Intervals,
    string Volume,
    string Timing,
    bool Wired);

/// <summary>
/// Catalog of chart data sources for Hong Kong / HSI charts: the four keyless sources the
/// app is wired to (Yahoo Finance, Stooq, Eastmoney, Tencent Finance) followed by keyless
/// reference sources and free-API-key providers that are documented but not wired.
/// </summary>
public static class ChartSourceCatalog
{
    public const string HsiVolumeNote =
        "HSI is a calculated index, not a traded security, so there is no HKEX cash share volume. "
        + "Aggregate constituent volume/turnover comes from Eastmoney, AKShare, Tencent and Infoway; "
        + "Dukascopy's HKGIDXHKD volume is CFD/tick volume, not HKEX cash share volume.";

    private static readonly ChartSourceInfo[] Sources =
    {
        new("Yahoo Finance", "Keyless", "^HSI",
            "1m, 5m, 15m, 30m, 60m, daily, weekly, monthly",
            "No HSI volume; index level only",
            "Real-time (delayed for some intervals)", true),
        new("Stooq", "Keyless", "^hsi",
            "Daily",
            "No HSI volume; index close only",
            "Daily EOD", true),
        new("Tencent Finance", "Keyless", "hkHSI",
            "1m, 5m, 15m, 60m, daily",
            "Returns HSI volume/turnover on quotes and some klines",
            "Real-time", true),
        new("Sina Finance", "Keyless", "rt_hkHSI",
            "1m, 5m, 15m, 30m, 60m, daily",
            "Returns HSI volume/turnover",
            "Real-time", false),
        new("Eastmoney", "Keyless", "100.HSI",
            "1m, 5m, 15m, 30m, 60m, daily, weekly, monthly",
            "Returns HSI aggregate constituent volume/turnover",
            "Real-time", true),
        new("AKShare / AKTools", "Keyless", "wraps Eastmoney/Sina",
            "1m, 5m, 15m, 30m, 60m, daily",
            "Aggregate constituent volume/turnover via Eastmoney/Sina",
            "Real-time to delayed (wrapper)", false),
        new("Dukascopy Bank", "Keyless", "HKGIDXHKD",
            "Tick, 1m, 5m, 15m, 30m, 1h, daily",
            "CFD/tick volume only, not HKEX cash share volume",
            "Delayed", false),
        new("Hang Seng Indexes Company", "Keyless", "HSI",
            "Daily",
            "No share volume; index factsheet turnover only",
            "Daily EOD", false),
        new("TradingView", "Keyless", "—",
            "1m, 5m, 15m, 30m, 1h, 4h, daily, weekly, monthly",
            "May show constituent-derived volume; no official HKEX cash volume",
            "Real-time", false),
        new("DefeatBeta / OpenBB", "Keyless", "—",
            "1m, 5m, 15m, 30m, 1h, daily",
            "Volume depends on the underlying provider",
            "Delayed", false),
        new("Investing.com", "Keyless", "—",
            "1m, 5m, 15m, 30m, 1h, daily, weekly, monthly",
            "Volume not reliable for HSI",
            "Real-time (delayed for some intervals)", false),
        new("MarketWatch / WSJ", "Keyless", "—",
            "1m, 5m, 15m, 30m, 1h, daily",
            "No reliable HSI volume",
            "Delayed", false),
        new("iTick", "Free API key", "—",
            "1m, 5m, 15m, 30m, 1h, 2h, 4h",
            "Volume availability varies by plan",
            "Real-time", false),
        new("Infoway", "Free API key", "HSI.HK",
            "1m, 5m, 15m, 30m, 1h, 2h, 4h",
            "Returns HSI aggregate constituent volume/turnover",
            "Real-time", false),
        new("AllTick", "Free API key", "HK50",
            "1m, 5m, 15m, 30m, 1h, daily",
            "Varies by symbol; HK50 CFD volume only",
            "Real-time", false),
        new("Alpha Vantage", "Free API key", "—",
            "1m, 5m, 15m, 30m, 60m, daily, weekly, monthly",
            "No HSI volume",
            "Real-time to delayed", false),
        new("Twelve Data", "Free API key", "—",
            "1m, 5m, 15m, 30m, 1h, daily, weekly, monthly",
            "No HSI volume; index level only",
            "Real-time to delayed", false),
        new("Finnhub", "Free API key", "—",
            "1m, 5m, 15m, 30m, 60m, daily, weekly, monthly",
            "No HSI volume",
            "Real-time to delayed", false),
        new("EODHD", "Free API key", "HSI.INDX",
            "1m, 5m, 1h, daily, weekly, monthly",
            "No HSI volume",
            "Delayed to daily EOD", false),
        new("Marketstack", "Free API key", "HSI",
            "Daily, intraday by plan",
            "No HSI volume",
            "Daily EOD (intraday by plan)", false),
        new("Financial Modeling Prep", "Free API key", "^HSI",
            "1m, 5m, 15m, 30m, 1h, daily",
            "No HSI volume",
            "Real-time to delayed", false),
        new("TickDB", "Free API key", "—",
            "1m, 3m, 5m, 15m, 30m, 1h+",
            "Varies by symbol; no official HKEX cash volume",
            "Real-time", false),
    };

    public static IReadOnlyList<ChartSourceInfo> All { get; } = Array.AsReadOnly(Sources);

    public static ChartSourceInfo? Find(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        var trimmed = name.Trim();
        foreach (var source in Sources)
        {
            if (string.Equals(source.Name, trimmed, StringComparison.OrdinalIgnoreCase))
            {
                return source;
            }
        }

        return null;
    }
}
