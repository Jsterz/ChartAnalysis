using System.Globalization;
using System.Net.Http;
using ChartAnalysis.Models;

namespace ChartAnalysis.Services;

/// <summary>
/// Keyless Eastmoney historical kline fetcher for daily, hourly, five-minute and
/// one-minute bars. Every failure returns null; caller cancellation is rethrown.
/// </summary>
public sealed class EastmoneyHistoryService
{
    private const string KlineBaseUrl = "https://push2his.eastmoney.com/api/qt/stock/kline/get?secid=";

    private static readonly HttpClient Http = CreateClient();

    private readonly Func<string, CancellationToken, Task<string?>> _getStringAsync;

    public EastmoneyHistoryService() : this(TryGetStringAsync)
    {
    }

    internal EastmoneyHistoryService(Func<string, CancellationToken, Task<string?>> getStringAsync)
    {
        _getStringAsync = getStringAsync ?? TryGetStringAsync;
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        client.DefaultRequestHeaders.TryAddWithoutValidation(
            "User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) ChartAnalysis/1.0");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Referer", "https://quote.eastmoney.com/");
        return client;
    }

    public Task<ChartSourceBars?> GetDailyAsync(ChartSymbol symbol, CancellationToken ct = default) =>
        FetchAsync(symbol, "101", 250, ChartTimeframe.OneYear, ct);

    public Task<ChartSourceBars?> GetHourlyAsync(ChartSymbol symbol, CancellationToken ct = default) =>
        FetchAsync(symbol, "60", 240, ChartTimeframe.OneMonth, ct);

    public Task<ChartSourceBars?> GetFiveMinuteAsync(ChartSymbol symbol, CancellationToken ct = default) =>
        FetchAsync(symbol, "5", 400, ChartTimeframe.OneDay, ct);

    public Task<ChartSourceBars?> GetFiveMinuteHistoryAsync(
        ChartSymbol symbol,
        int limit = 2000,
        CancellationToken ct = default) =>
        FetchAsync(symbol, "5", limit, ChartTimeframe.OneDay, ct);

    public Task<ChartSourceBars?> GetOneMinuteAsync(ChartSymbol symbol, CancellationToken ct = default) =>
        FetchAsync(symbol, "1", 1000, ChartTimeframe.OneMinute, ct);

    internal static string BuildUrl(ChartSymbol symbol, string klt, int lmt)
    {
        if (symbol is null
            || string.IsNullOrWhiteSpace(symbol.EastmoneySymbol)
            || string.IsNullOrWhiteSpace(klt)
            || lmt <= 0)
        {
            return "";
        }

        return KlineBaseUrl
            + Uri.EscapeDataString(symbol.EastmoneySymbol)
            + "&klt=" + klt
            + "&fqt=0&lmt=" + lmt.ToString(CultureInfo.InvariantCulture)
            + "&end=20500101&fields1=f1,f2,f3,f4,f5,f6"
            + "&fields2=f51,f52,f53,f54,f55,f56,f57,f58";
    }

    private async Task<ChartSourceBars?> FetchAsync(
        ChartSymbol symbol,
        string klt,
        int lmt,
        ChartTimeframe timeframe,
        CancellationToken ct)
    {
        if (symbol is null || string.IsNullOrWhiteSpace(symbol.Key)) return null;

        var url = BuildUrl(symbol, klt, lmt);
        if (url.Length == 0) return null;

        ct.ThrowIfCancellationRequested();

        var json = await _getStringAsync(url, ct);
        ct.ThrowIfCancellationRequested();
        if (json is null)
        {
            await Task.Delay(250, ct);
            json = await _getStringAsync(url, ct);
            ct.ThrowIfCancellationRequested();
        }

        if (json is null) return null;

        var series = ChartParsers.ParseEastmoneyKline(json, symbol, timeframe, DateTime.UtcNow);
        if (series is null || series.Bars.Count < 2) return null;

        return new ChartSourceBars("Eastmoney", series.Bars, false, series.PreviousClose);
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
