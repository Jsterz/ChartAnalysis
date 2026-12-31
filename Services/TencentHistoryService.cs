using System.Net.Http;
using ChartAnalysis.Models;

namespace ChartAnalysis.Services;

/// <summary>
/// Tencent daily, hourly and five-minute history fetcher. Every failure returns null;
/// caller cancellation is rethrown. Five-minute history falls back to the multi-day
/// real-time minute feed when the minute-kline endpoint yields fewer than two bars.
/// </summary>
public sealed class TencentHistoryService
{
    private static readonly HttpClient Http = CreateClient();

    private readonly Func<string, CancellationToken, Task<string?>> _getStringAsync;

    public TencentHistoryService() : this(TryGetStringAsync)
    {
    }

    internal TencentHistoryService(Func<string, CancellationToken, Task<string?>> getStringAsync)
    {
        _getStringAsync = getStringAsync ?? TryGetStringAsync;
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        client.DefaultRequestHeaders.TryAddWithoutValidation(
            "User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) ChartAnalysis/1.0");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Referer", "https://finance.qq.com/");
        return client;
    }

    /// <summary>
    /// Loads daily history (one year) from Tencent. Returns null for blank symbols,
    /// blank Tencent symbols, failures, or fewer than two bars.
    /// </summary>
    public async Task<ChartSourceBars?> GetDailyAsync(
        ChartSymbol symbol,
        CancellationToken ct = default)
    {
        if (!IsUsable(symbol)) return null;

        var json = await _getStringAsync(
            ChartDataService.BuildTencentKlineUrl(symbol, ChartTimeframe.OneYear),
            ct);
        var bars = json is null
            ? null
            : ChartParsers.ParseTencentKline(json, symbol.TencentSymbol, "day");
        return bars is { Count: >= 2 } ? new ChartSourceBars("Tencent", bars, false) : null;
    }

    /// <summary>
    /// Loads hourly history (one month, 60-minute bars) from Tencent. Falls back to stitching
    /// the multi-day real-time minute feed into 60-minute bars when the minute-kline endpoint
    /// yields fewer than two bars. Returns null for blank symbols, blank Tencent symbols,
    /// failures, or non-candle series.
    /// </summary>
    public async Task<ChartSourceBars?> GetHourlyAsync(
        ChartSymbol symbol,
        CancellationToken ct = default,
        MarketIndex? market = null)
    {
        if (!IsUsable(symbol)) return null;

        var json = await _getStringAsync(
            ChartDataService.BuildTencentKlineUrl(symbol, ChartTimeframe.OneMonth),
            ct);
        var bars = json is null
            ? null
            : ChartParsers.ParseTencentKline(json, symbol.TencentSymbol, "m60");
        if (bars is { Count: >= 2 })
        {
            return new ChartSourceBars("Tencent", bars, false);
        }

        var minuteJson = await _getStringAsync(
            ChartDataService.BuildTencentMinuteUrl(symbol),
            ct);
        if (minuteJson is null) return null;

        var minuteBars = ChartParsers.ParseTencentMinuteBars(
            minuteJson, symbol.TencentSymbol, 1);
        var stitched = ChartHourlyStitcher.Stitch(minuteBars, market)
            .TakeLast(ChartTimeframes.TencentBarCount(ChartTimeframe.OneMonth))
            .ToList();
        if (stitched.Count < 2 || !ChartParsers.HasCandleRange(stitched)) return null;

        return new ChartSourceBars("Tencent", stitched, false, DerivedFrom: "1m");
    }

    /// <summary>
    /// Loads five-minute history for one day from Tencent. Falls back to the multi-day
    /// real-time minute feed when the minute-kline endpoint yields fewer than two bars.
    /// Returns null for blank symbols, blank Tencent symbols, failures, or non-candle series.
    /// </summary>
    public async Task<ChartSourceBars?> GetFiveMinuteAsync(
        ChartSymbol symbol,
        CancellationToken ct = default)
    {
        if (!IsUsable(symbol)) return null;

        var json = await _getStringAsync(
            ChartDataService.BuildTencentKlineUrl(symbol, ChartTimeframe.OneDay),
            ct);
        var klineBars = json is null
            ? null
            : ChartParsers.ParseTencentKline(json, symbol.TencentSymbol, "m5");
        if (klineBars is { Count: >= 2 })
        {
            return new ChartSourceBars("Tencent", klineBars, false);
        }

        // The minute-kline endpoint returns no rows for some instruments (e.g. HSI 5min);
        // the multi-day minute feed still carries real-time 1-minute points that aggregate
        // into the requested intraday bars.
        var minuteJson = await _getStringAsync(
            ChartDataService.BuildTencentMinuteUrl(symbol),
            ct);
        if (minuteJson is null) return null;

        var bars = ChartParsers.ParseTencentMinuteBars(minuteJson, symbol.TencentSymbol, 5)
            .TakeLast(ChartTimeframes.TencentBarCount(ChartTimeframe.OneDay))
            .ToList();
        if (bars.Count < 2 || !ChartParsers.HasCandleRange(bars)) return null;

        return new ChartSourceBars("Tencent", bars, false);
    }

    internal static string PeriodKey(string interval) => interval switch
    {
        "1d" => "day",
        "60m" => "m60",
        "5m" => "m5",
        _ => "",
    };

    private static bool IsUsable(ChartSymbol? symbol) =>
        symbol is not null
        && !string.IsNullOrWhiteSpace(symbol.Key)
        && !string.IsNullOrWhiteSpace(symbol.TencentSymbol);

    private static async Task<string?> TryGetStringAsync(string url, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("Accept", "application/json,text/plain,*/*");
            using var response = await Http.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                ct);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadAsStringAsync(ct);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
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
