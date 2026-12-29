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
                    "");
            }
        }

        return new ChartSymbol(
            symbol,
            symbol,
            StockQuoteService.ToYahooSymbol(symbol) ?? "",
            symbol,
            StockQuoteService.ToStooqSymbol(symbol) ?? "");
    }
}
