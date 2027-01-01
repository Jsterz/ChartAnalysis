using ChartAnalysis.Models;

namespace ChartAnalysis.Services;

/// <summary>
/// Maps a quote-feed symbol (for example <c>hkHSI</c> or <c>hk00700</c>) to the provider
/// symbols and display name used by the chart view. Catalog indices resolve to their
/// Yahoo index symbol and index name; everything else is treated as a stock and mapped
/// through the same helpers as <see cref="StockQuoteService"/>.
/// </summary>
public static class ChartSymbolResolver
{
    public static ChartSymbol Resolve(string quoteSymbol)
    {
        var symbol = (quoteSymbol ?? string.Empty).Trim();
        if (symbol.Length == 0)
        {
            return new ChartSymbol("", "", "", "", "");
        }

        foreach (var index in IndexCatalog.All)
        {
            if (!string.IsNullOrEmpty(index.ChartQuoteSymbol)
                && string.Equals(index.ChartQuoteSymbol, symbol, StringComparison.OrdinalIgnoreCase))
            {
                return new ChartSymbol(
                    index.ChartQuoteSymbol,
                    index.Name,
                    index.ChartYahooSymbol,
                    index.ChartQuoteSymbol,
                    "",
                    ToEastmoneySymbol(index.ChartQuoteSymbol));
            }
        }

        return new ChartSymbol(
            symbol,
            symbol,
            StockQuoteService.ToYahooSymbol(symbol) ?? "",
            symbol,
            StockQuoteService.ToStooqSymbol(symbol) ?? "",
            ToEastmoneySymbol(symbol));
    }

    /// <summary>
    /// Maps a quote-feed symbol to its Eastmoney secid (for example <c>hkHSI</c> to
    /// <c>100.HSI</c>, <c>hk00700</c> to <c>116.00700</c>, <c>sh600519</c> to <c>1.600519</c>
    /// and <c>sz000001</c> to <c>0.000001</c>). Catalog index quote keys map to their
    /// global index secid (for example <c>usDJI</c> to <c>100.DJIA</c>). Returns an empty
    /// string when unsupported.
    /// </summary>
    internal static string ToEastmoneySymbol(string? quoteSymbol)
    {
        var symbol = (quoteSymbol ?? string.Empty).Trim();
        if (symbol.Length == 0) return "";

        var indexSecId = symbol.ToLowerInvariant() switch
        {
            "hkhsi" => "100.HSI",
            "sh000001" => "1.000001",
            "frcac40" => "100.FCHI",
            "dedax" => "100.GDAXI",
            "usdji" => "100.DJIA",
            "ukftse100" => "100.FTSE",
            "krkospi" => "100.KS11",
            "usndx" => "100.NDX",
            "jpn225" => "100.N225",
            "usinx" => "100.SPX",
            "auasx200" => "100.AS51",
            "insensex" => "100.SENSEX",
            _ => null,
        };
        if (indexSecId is not null) return indexSecId;

        if (symbol.StartsWith("hk", StringComparison.OrdinalIgnoreCase))
        {
            var digits = symbol.Substring(2);
            if (digits.Length == 5 && AllDigits(digits)) return "116." + digits;
        }

        if (symbol.StartsWith("sh", StringComparison.OrdinalIgnoreCase))
        {
            var digits = symbol.Substring(2);
            if (digits.Length == 6 && AllDigits(digits)) return "1." + digits;
        }

        if (symbol.StartsWith("sz", StringComparison.OrdinalIgnoreCase))
        {
            var digits = symbol.Substring(2);
            if (digits.Length == 6 && AllDigits(digits)) return "0." + digits;
        }

        return "";
    }

    private static bool AllDigits(string value)
    {
        foreach (var c in value)
        {
            if (c < '0' || c > '9') return false;
        }

        return true;
    }
}
