using System.Net.Http;
using System.Text;
using ChartAnalysis.Models;

namespace ChartAnalysis.Services;

/// <summary>
/// Fetches multi-source chart series (Yahoo Finance, Tencent, Stooq) and live Tencent
/// quotes for the chart view, and merges live quotes into an existing series.
/// </summary>
public sealed class ChartDataService
{
    private static readonly HttpClient Http = CreateClient();
    private static readonly TimeSpan SourceTimeout = TimeSpan.FromSeconds(5);

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        client.DefaultRequestHeaders.TryAddWithoutValidation(
            "User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) ChartAnalysis/1.0");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Referer", "https://finance.qq.com/");
        return client;
    }

    /// <summary>
    /// Loads a chart series for the requested symbol and timeframe, trying Yahoo Finance,
    /// Tencent and Stooq in order. Returns null when the symbol key is blank or every
    /// eligible source fails or yields fewer than two bars.
    /// </summary>
    public async Task<ChartSeries?> GetSeriesAsync(
        ChartSymbol symbol,
        ChartTimeframe timeframe,
        CancellationToken cancellationToken = default)
    {
        if (symbol is null || string.IsNullOrWhiteSpace(symbol.Key)) return null;

        if (!string.IsNullOrWhiteSpace(symbol.YahooSymbol))
        {
            var yahoo = await TrySourceAsync(
                token => FetchYahooSeriesAsync(symbol, timeframe, token),
                cancellationToken);
            if (yahoo is not null) return yahoo;
        }

        if (!string.IsNullOrWhiteSpace(symbol.TencentSymbol))
        {
            var tencent = await TrySourceAsync(
                token => FetchTencentSeriesAsync(symbol, timeframe, token),
                cancellationToken);
            if (tencent is not null) return tencent;
        }

        if (!string.IsNullOrWhiteSpace(symbol.StooqSymbol)
            && !ChartTimeframes.IsIntraday(timeframe))
        {
            var stooq = await TrySourceAsync(
                token => FetchStooqSeriesAsync(symbol, timeframe, token),
                cancellationToken);
            if (stooq is not null) return stooq;
        }

        return null;
    }

    /// <summary>
    /// Fetches the latest Tencent quote for the symbol. Returns null when the Tencent
    /// symbol is blank or the request/parse fails; caller cancellation is rethrown.
    /// </summary>
    public async Task<ChartQuote?> GetLiveQuoteAsync(
        ChartSymbol symbol,
        CancellationToken cancellationToken = default)
    {
        if (symbol is null || string.IsNullOrWhiteSpace(symbol.TencentSymbol)) return null;

        try
        {
            using var response = await Http.GetAsync(
                BuildTencentQuoteUrl(symbol),
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);
            response.EnsureSuccessStatusCode();
            var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
            var text = Encoding.Latin1.GetString(bytes);
            return ChartParsers.ParseTencentQuote(text, symbol.TencentSymbol);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Merges a live quote into a series, returning a new <see cref="ChartSeries"/>.
    /// The last bar's close is replaced and its range extended; intraday series append a
    /// new bar when the quote time is at or past the next bar boundary. Older bars are
    /// never dropped.
    /// </summary>
    public static ChartSeries ApplyLiveQuote(ChartSeries series, ChartQuote quote)
    {
        ArgumentNullException.ThrowIfNull(series);

        var previousClose = series.PreviousClose ?? quote.PreviousClose;
        var price = quote.Price;
        var bars = new List<PriceBar>(series.Bars);

        if (bars.Count == 0)
        {
            bars.Add(new PriceBar(
                quote.Time ?? DateTime.Now,
                price,
                price,
                price,
                price,
                0d));
        }
        else
        {
            var last = bars[^1];
            bars[^1] = last with
            {
                Close = price,
                High = Math.Max(last.High, price),
                Low = Math.Min(last.Low, price),
            };

            if (series.BarMinutes > 0
                && quote.Time is { } quoteTime
                && quoteTime >= last.Time.AddMinutes(series.BarMinutes))
            {
                bars.Add(new PriceBar(quoteTime, price, price, price, price, 0d));
            }
        }

        return new ChartSeries(
            series.Symbol,
            series.DisplayName,
            series.Timeframe,
            bars,
            series.Source,
            DateTime.UtcNow,
            series.IsIntraday,
            series.BarMinutes,
            previousClose);
    }

    internal static string BuildYahooUrl(ChartSymbol symbol, ChartTimeframe timeframe) =>
        "https://query1.finance.yahoo.com/v8/finance/chart/"
        + Uri.EscapeDataString(symbol.YahooSymbol)
        + "?interval=" + ChartTimeframes.YahooInterval(timeframe)
        + "&range=" + ChartTimeframes.YahooRange(timeframe)
        + "&includePrePost=false";

    internal static string BuildTencentKlineUrl(ChartSymbol symbol, ChartTimeframe timeframe)
    {
        var period = ChartTimeframes.TencentPeriod(timeframe);
        var count = ChartTimeframes.TencentBarCount(timeframe);
        return ChartTimeframes.IsIntraday(timeframe)
            ? "https://ifzq.gtimg.cn/appstock/app/kline/mkline?param="
              + symbol.TencentSymbol + "," + period + ",," + count
            : "https://web.ifzq.gtimg.cn/appstock/app/fqkline/get?param="
              + symbol.TencentSymbol + "," + period + ",,," + count + ",qfq";
    }

    internal static string BuildTencentQuoteUrl(ChartSymbol symbol) =>
        "https://qt.gtimg.cn/q=" + symbol.TencentSymbol;

    internal static string BuildStooqUrl(ChartSymbol symbol) =>
        "https://stooq.com/q/d/l/?s=" + Uri.EscapeDataString(symbol.StooqSymbol) + "&i=d";

    private static async Task<ChartSeries?> TrySourceAsync(
        Func<CancellationToken, Task<ChartSeries?>> fetch,
        CancellationToken cancellationToken)
    {
        using var sourceCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        sourceCts.CancelAfter(SourceTimeout);
        try
        {
            return await fetch(sourceCts.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private static async Task<ChartSeries?> FetchYahooSeriesAsync(
        ChartSymbol symbol,
        ChartTimeframe timeframe,
        CancellationToken cancellationToken)
    {
        using var response = await Http.GetAsync(
            BuildYahooUrl(symbol, timeframe),
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStringAsync(cancellationToken);
        var series = ChartParsers.ParseYahooChart(json, symbol, timeframe, DateTime.UtcNow);
        return series is not null && series.Bars.Count >= 2 ? series : null;
    }

    private static async Task<ChartSeries?> FetchTencentSeriesAsync(
        ChartSymbol symbol,
        ChartTimeframe timeframe,
        CancellationToken cancellationToken)
    {
        using var response = await Http.GetAsync(
            BuildTencentKlineUrl(symbol, timeframe),
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStringAsync(cancellationToken);
        var bars = ChartParsers.ParseTencentKline(
            json,
            symbol.TencentSymbol,
            ChartTimeframes.TencentPeriod(timeframe));
        if (bars.Count < 2) return null;

        return new ChartSeries(
            symbol.Key,
            symbol.DisplayName,
            timeframe,
            bars,
            "Tencent",
            DateTime.UtcNow,
            ChartTimeframes.IsIntraday(timeframe),
            ChartTimeframes.BarMinutes(timeframe));
    }

    private static async Task<ChartSeries?> FetchStooqSeriesAsync(
        ChartSymbol symbol,
        ChartTimeframe timeframe,
        CancellationToken cancellationToken)
    {
        using var response = await Http.GetAsync(
            BuildStooqUrl(symbol),
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        response.EnsureSuccessStatusCode();
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        var bars = StockQuoteService.ParseStooqCsv(text)
            .OrderBy(price => price.Date)
            .Select(price => new PriceBar(
                price.Date,
                price.Open,
                price.High,
                price.Low,
                price.Close,
                price.Volume))
            .TakeLast(ChartTimeframes.TencentBarCount(timeframe))
            .ToList();
        if (bars.Count < 2) return null;

        return new ChartSeries(
            symbol.Key,
            symbol.DisplayName,
            timeframe,
            bars,
            "Stooq",
            DateTime.UtcNow,
            ChartTimeframes.IsIntraday(timeframe),
            ChartTimeframes.BarMinutes(timeframe),
            null);
    }
}
