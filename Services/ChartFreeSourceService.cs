using System.Net.Http;
using ChartAnalysis.Models;

namespace ChartAnalysis.Services;

/// <summary>
/// Keyless daily and hourly history fetcher. Daily history tries Yahoo Finance first and
/// falls back to Stooq when the symbol has a Stooq mapping; hourly history comes from Yahoo
/// Finance only. Every failure returns null; caller cancellation is rethrown.
/// </summary>
public sealed class ChartFreeSourceService
{
    private const string YahooBaseUrl = "https://query1.finance.yahoo.com/v8/finance/chart/";
    private const string StooqBaseUrl = "https://stooq.com/q/d/l/?s=";

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        client.DefaultRequestHeaders.TryAddWithoutValidation(
            "User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/122.0 Safari/537.36");
        return client;
    }

    /// <summary>
    /// Loads daily history for the daily timeframes (<see cref="ChartTimeframe.ThreeMonths"/>,
    /// <see cref="ChartTimeframe.SixMonths"/>, <see cref="ChartTimeframe.YearToDate"/>,
    /// <see cref="ChartTimeframe.OneYear"/>, <see cref="ChartTimeframe.FiveYears"/>,
    /// <see cref="ChartTimeframe.All"/>). Yahoo Finance is tried first when the symbol has a
    /// Yahoo mapping; Stooq is tried when Yahoo fails or yields fewer than two bars and the
    /// symbol has a Stooq mapping. Returns null for non-daily timeframes, blank symbols, or
    /// when both sources fail.
    /// </summary>
    public async Task<ChartSourceBars?> GetDailyAsync(
        ChartSymbol symbol,
        ChartTimeframe timeframe,
        CancellationToken cancellationToken = default) =>
        await GetYahooDailyAsync(symbol, timeframe, cancellationToken)
        ?? await GetStooqDailyAsync(symbol, cancellationToken);

    /// <summary>
    /// Loads daily history from Yahoo Finance for the daily timeframes when the symbol has a
    /// Yahoo mapping. Returns null for non-daily timeframes, blank symbols, or any failure.
    /// </summary>
    public async Task<ChartSourceBars?> GetYahooDailyAsync(
        ChartSymbol symbol,
        ChartTimeframe timeframe,
        CancellationToken cancellationToken = default)
    {
        if (!TryGetYahooRange(timeframe, out _)) return null;
        if (symbol is null || string.IsNullOrWhiteSpace(symbol.Key)) return null;
        if (string.IsNullOrWhiteSpace(symbol.YahooSymbol)) return null;

        var url = BuildYahooDailyUrl(symbol, timeframe);
        var json = await TryGetStringAsync(url, cancellationToken);
        var bars = json is null ? null : ChartParsers.ParseYahooChart(json, daily: true);
        return bars is { Count: >= 2 }
            ? new ChartSourceBars("Yahoo Finance", bars, false)
            : null;
    }

    /// <summary>
    /// Loads daily history from Stooq when the symbol has a Stooq mapping. Returns null for
    /// blank symbols or any failure.
    /// </summary>
    public async Task<ChartSourceBars?> GetStooqDailyAsync(
        ChartSymbol symbol,
        CancellationToken cancellationToken = default)
    {
        if (symbol is null || string.IsNullOrWhiteSpace(symbol.Key)) return null;
        if (string.IsNullOrWhiteSpace(symbol.StooqSymbol)) return null;

        var url = BuildStooqDailyUrl(symbol);
        var csv = await TryGetStringAsync(url, cancellationToken);
        var bars = csv is null ? null : ChartParsers.ParseStooqDaily(csv);
        return bars is { Count: >= 2 }
            ? new ChartSourceBars("Stooq", bars, false)
            : null;
    }

    /// <summary>
    /// Loads five-minute history (Yahoo Finance 5-minute bars over the last month) when the
    /// symbol has a Yahoo mapping. Returns null on blank symbols or any failure.
    /// </summary>
    public async Task<ChartSourceBars?> GetYahooFiveMinuteAsync(
        ChartSymbol symbol,
        CancellationToken cancellationToken = default)
    {
        if (symbol is null || string.IsNullOrWhiteSpace(symbol.Key)) return null;
        if (string.IsNullOrWhiteSpace(symbol.YahooSymbol)) return null;

        var url = BuildYahooFiveMinuteUrl(symbol);
        var json = await TryGetStringAsync(url, cancellationToken);
        var bars = json is null ? null : ChartParsers.ParseYahooChart(json, daily: false);
        return bars is { Count: >= 2 }
            ? new ChartSourceBars("Yahoo Finance", bars, false)
            : null;
    }

    /// <summary>
    /// Loads one-minute history (Yahoo Finance 1-minute bars over the last seven days) when the
    /// symbol has a Yahoo mapping. Returns null on blank symbols or any failure.
    /// </summary>
    public async Task<ChartSourceBars?> GetYahooOneMinuteAsync(
        ChartSymbol symbol,
        CancellationToken cancellationToken = default)
    {
        if (symbol is null || string.IsNullOrWhiteSpace(symbol.Key)) return null;
        if (string.IsNullOrWhiteSpace(symbol.YahooSymbol)) return null;

        var url = BuildYahooOneMinuteUrl(symbol);
        var json = await TryGetStringAsync(url, cancellationToken);
        var bars = json is null ? null : ChartParsers.ParseYahooChart(json, daily: false);
        return bars is { Count: >= 2 }
            ? new ChartSourceBars("Yahoo Finance", bars, false)
            : null;
    }

    /// <summary>
    /// Loads hourly history (Yahoo Finance 60-minute bars over the last month) when the
    /// symbol has a Yahoo mapping. Returns null on blank symbols or any failure.
    /// </summary>
    public async Task<ChartSourceBars?> GetHourlyAsync(
        ChartSymbol symbol,
        CancellationToken cancellationToken = default)
    {
        if (symbol is null || string.IsNullOrWhiteSpace(symbol.Key)) return null;
        if (string.IsNullOrWhiteSpace(symbol.YahooSymbol)) return null;

        var url = BuildYahooHourlyUrl(symbol);
        var json = await TryGetStringAsync(url, cancellationToken);
        var bars = json is null ? null : ChartParsers.ParseYahooChart(json, daily: false);
        return bars is { Count: >= 2 }
            ? new ChartSourceBars("Yahoo Finance", bars, false)
            : null;
    }

    internal static bool TryGetYahooRange(ChartTimeframe timeframe, out string range)
    {
        range = timeframe switch
        {
            ChartTimeframe.ThreeMonths => "3mo",
            ChartTimeframe.SixMonths => "6mo",
            ChartTimeframe.YearToDate => "ytd",
            ChartTimeframe.OneYear => "1y",
            ChartTimeframe.FiveYears => "5y",
            ChartTimeframe.All => "max",
            _ => "",
        };
        return range.Length > 0;
    }

    internal static string BuildYahooDailyUrl(ChartSymbol symbol, ChartTimeframe timeframe)
    {
        if (symbol is null
            || string.IsNullOrWhiteSpace(symbol.YahooSymbol)
            || !TryGetYahooRange(timeframe, out var range))
        {
            return "";
        }

        return BuildYahooChartUrl(symbol.YahooSymbol, "1d", range);
    }

    internal static string BuildYahooHourlyUrl(ChartSymbol symbol)
    {
        if (symbol is null || string.IsNullOrWhiteSpace(symbol.YahooSymbol)) return "";
        return BuildYahooChartUrl(symbol.YahooSymbol, "60m", "1mo");
    }

    internal static string BuildYahooFiveMinuteUrl(ChartSymbol symbol)
    {
        if (symbol is null || string.IsNullOrWhiteSpace(symbol.YahooSymbol)) return "";
        return BuildYahooChartUrl(symbol.YahooSymbol, "5m", "1mo");
    }

    internal static string BuildYahooOneMinuteUrl(ChartSymbol symbol)
    {
        if (symbol is null || string.IsNullOrWhiteSpace(symbol.YahooSymbol)) return "";
        return BuildYahooChartUrl(symbol.YahooSymbol, "1m", "7d");
    }

    internal static string BuildYahooChartUrl(string yahooSymbol, string interval, string range) =>
        YahooBaseUrl
        + Uri.EscapeDataString(yahooSymbol)
        + "?interval=" + interval
        + "&range=" + range
        + "&includePrePost=false";

    internal static string BuildStooqDailyUrl(ChartSymbol symbol)
    {
        if (symbol is null || string.IsNullOrWhiteSpace(symbol.StooqSymbol)) return "";
        return StooqBaseUrl + Uri.EscapeDataString(symbol.StooqSymbol) + "&i=d";
    }

    private static async Task<string?> TryGetStringAsync(string url, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("Accept", "application/json,text/plain,*/*");
            using var response = await Http.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadAsStringAsync(cancellationToken);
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
}
