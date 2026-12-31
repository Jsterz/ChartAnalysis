using System.Diagnostics;
using System.Globalization;
using System.Net.Http;
using System.Text;
using ChartAnalysis.Models;
using ChartAnalysis.Services;

namespace ChartAnalysis.Tests;

/// <summary>
/// Live-network diagnostic for the HSI chart sources. Invoked only via
/// <c>dotnet run --project ChartAnalysis.Tests -- probe-hsi</c>; never by MSTest or the
/// default check run.
/// </summary>
internal static class HsiSourceProbe
{
    private const string EastmoneyReferer = "https://quote.eastmoney.com/";
    private static readonly TimeSpan PerRequestTimeout = TimeSpan.FromSeconds(8);

    public static async Task<int> RunAsync()
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        http.DefaultRequestHeaders.TryAddWithoutValidation(
            "User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) ChartAnalysis/1.0");

        var symbol = ChartSymbolResolver.Resolve("hkHSI");
        var hktZone = ResolveHktZone();
        var nowHkt = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, hktZone);

        Console.WriteLine(
            $"HSI source probe | local {DateTime.Now:yyyy-MM-dd HH:mm:ss} | "
            + $"HKT {nowHkt:yyyy-MM-dd HH:mm:ss} ({hktZone.Id}) | "
            + $"Key={symbol.Key} YahooSymbol={symbol.YahooSymbol} "
            + $"TencentSymbol={symbol.TencentSymbol} EastmoneySymbol={symbol.EastmoneySymbol}");
        Console.WriteLine();

        var market = IndexCatalog.DefaultIndex;
        Console.WriteLine("Series probes:");
        Console.WriteLine("tf     | source               | status |    ms |  bars | vol bars | first               | last                |       age | close");
        var anyTwoBars = false;
        var timeframes = new[]
        {
            (Timeframe: ChartTimeframe.OneDay, Label: "5min"),
            (Timeframe: ChartTimeframe.OneMonth, Label: "60min"),
        };

        foreach (var (timeframe, label) in timeframes)
        {
            var tf = timeframe;
            var eastmoneyBars = await ProbeSeriesAsync(label, "Eastmoney", async ct =>
            {
                var json = await GetStringAsync(
                    http,
                    ChartDataService.BuildEastmoneyKlineUrl(symbol, tf),
                    EastmoneyReferer,
                    ct);
                return ChartParsers.ParseEastmoneyKline(json, symbol, tf, DateTime.UtcNow)?.Bars;
            }, nowHkt);
            anyTwoBars |= eastmoneyBars >= 2;

            var tencentBars = await ProbeSeriesAsync(label, "Tencent", async ct =>
            {
                var json = await GetStringAsync(
                    http,
                    ChartDataService.BuildTencentKlineUrl(symbol, tf),
                    null,
                    ct);
                return ChartParsers.ParseTencentKline(
                    json,
                    symbol.TencentSymbol,
                    ChartTimeframes.TencentPeriod(tf));
            }, nowHkt);
            anyTwoBars |= tencentBars >= 2;
        }

        var eastmoneyStitchedBars = await ProbeSeriesAsync("60min", "Eastmoney 5m>60m", async ct =>
        {
            var json = await GetStringAsync(
                http,
                ChartDataService.BuildEastmoneyKlineUrl(symbol, ChartTimeframe.OneDay, lmtOverride: 2000),
                EastmoneyReferer,
                ct);
            var bars = ChartParsers.ParseEastmoneyKline(json, symbol, ChartTimeframe.OneDay, DateTime.UtcNow)?.Bars;
            return bars is null ? null : ChartHourlyStitcher.Stitch(bars, market);
        }, nowHkt);
        anyTwoBars |= eastmoneyStitchedBars >= 2;

        var yahooBars = await ProbeSeriesAsync("60min", "Yahoo Finance", async ct =>
        {
            var json = await GetStringAsync(
                http,
                ChartFreeSourceService.BuildYahooHourlyUrl(symbol),
                null,
                ct);
            return ChartParsers.ParseYahooChart(json, daily: false);
        }, nowHkt);
        anyTwoBars |= yahooBars >= 2;

        var tencentDayQueryBars = await ProbeSeriesAsync("60min", "Tencent day/query", async ct =>
        {
            var json = await GetStringAsync(
                http,
                ChartDataService.BuildTencentMinuteUrl(symbol),
                null,
                ct);
            var minuteBars = ChartParsers.ParseTencentMinuteBars(json, symbol.TencentSymbol, 1);
            return ChartHourlyStitcher.Stitch(minuteBars, market)
                .TakeLast(ChartTimeframes.TencentBarCount(ChartTimeframe.OneMonth))
                .ToList();
        }, nowHkt);
        anyTwoBars |= tencentDayQueryBars >= 2;

        Console.WriteLine("bar times are exchange local time as returned by each parser");
        Console.WriteLine();

        Console.WriteLine("Quote probes:");
        await ProbeQuoteAsync("Eastmoney", async ct =>
        {
            var json = await GetStringAsync(
                http,
                ChartDataService.BuildEastmoneyQuoteUrl(symbol),
                EastmoneyReferer,
                ct);
            return ChartParsers.ParseEastmoneyQuote(json);
        });

        await ProbeQuoteAsync("Tencent", async ct =>
        {
            var bytes = await GetBytesAsync(http, ChartDataService.BuildTencentQuoteUrl(symbol), null, ct);
            var text = Encoding.Latin1.GetString(bytes);
            return ChartParsers.ParseTencentQuote(text, symbol.TencentSymbol);
        });

        await ProbeRawAsync(
            http,
            "Sina",
            "https://hq.sinajs.cn/list=hkHSI",
            "https://finance.sina.com.cn",
            bodyPreview: true);

        await ProbeRawAsync(
            http,
            "Eastmoney 1m trends",
            "https://push2.eastmoney.com/api/qt/stock/trends2/get?secid=100.HSI&fields1=f1,f2,f3,f4,f5,f6,f7,f8&fields2=f51,f52,f53,f54,f55,f56,f57,f58&ndays=1&iscr=0",
            EastmoneyReferer,
            bodyPreview: false);

        return anyTwoBars ? 0 : 1;
    }

    private static async Task<int> ProbeSeriesAsync(
        string timeframeLabel,
        string source,
        Func<CancellationToken, Task<IReadOnlyList<PriceBar>?>> fetch,
        DateTime nowHkt)
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            using var cts = new CancellationTokenSource(PerRequestTimeout);
            var bars = await fetch(cts.Token);
            stopwatch.Stop();
            if (bars is null || bars.Count == 0)
            {
                PrintSeriesFailure(
                    timeframeLabel,
                    source,
                    stopwatch.ElapsedMilliseconds,
                    bars is null ? "parser returned null" : "parser returned 0 bars");
                return 0;
            }

            var first = bars[0];
            var last = bars[^1];
            var ageMinutes = (nowHkt - last.Time).TotalMinutes;
            var volumeBars = CountVolumeBars(bars);
            Console.WriteLine(string.Format(
                CultureInfo.InvariantCulture,
                "{0,-6} | {1,-20} | ok   | {2,5} ms | {3,5} | {4,5} | {5:yyyy-MM-dd HH:mm:ss} | {6:yyyy-MM-dd HH:mm:ss} | {7,9:F1} min | {8:F2}",
                timeframeLabel,
                source,
                stopwatch.ElapsedMilliseconds,
                bars.Count,
                volumeBars,
                first.Time,
                last.Time,
                ageMinutes,
                last.Close));
            return bars.Count;
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            PrintSeriesFailure(
                timeframeLabel,
                source,
                stopwatch.ElapsedMilliseconds,
                Describe(ex));
            return 0;
        }
    }

    private static void PrintSeriesFailure(
        string timeframeLabel,
        string source,
        long elapsedMs,
        string error) =>
        Console.WriteLine(string.Format(
            CultureInfo.InvariantCulture,
            "{0,-6} | {1,-20} | FAIL | {2,5} ms | {3,5} | {4,5} | {5}",
            timeframeLabel,
            source,
            elapsedMs,
            0,
            0,
            error));

    private static int CountVolumeBars(IReadOnlyList<PriceBar> bars)
    {
        var count = 0;
        foreach (var bar in bars)
        {
            if (double.IsFinite(bar.Volume) && bar.Volume > 0)
            {
                count++;
            }
        }

        return count;
    }

    private static async Task ProbeQuoteAsync(
        string source,
        Func<CancellationToken, Task<ChartQuote?>> fetch)
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            using var cts = new CancellationTokenSource(PerRequestTimeout);
            var quote = await fetch(cts.Token);
            stopwatch.Stop();
            if (quote is null)
            {
                Console.WriteLine(string.Format(
                    CultureInfo.InvariantCulture,
                    "{0,-14} | FAIL | {1,5} ms | parser returned null",
                    source,
                    stopwatch.ElapsedMilliseconds));
                return;
            }

            var value = quote.Value;
            var time = value.Time.HasValue
                ? value.Time.Value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
                : "(none)";
            var previousClose = value.PreviousClose.HasValue
                ? value.PreviousClose.Value.ToString("F2", CultureInfo.InvariantCulture)
                : "(none)";
            Console.WriteLine(string.Format(
                CultureInfo.InvariantCulture,
                "{0,-14} | ok   | {1,5} ms | {2:F2} | {3} | {4}",
                source,
                stopwatch.ElapsedMilliseconds,
                value.Price,
                time,
                previousClose));
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            Console.WriteLine(string.Format(
                CultureInfo.InvariantCulture,
                "{0,-14} | FAIL | {1,5} ms | {2}",
                source,
                stopwatch.ElapsedMilliseconds,
                Describe(ex)));
        }
    }

    private static async Task ProbeRawAsync(
        HttpClient http,
        string label,
        string url,
        string? referer,
        bool bodyPreview)
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            using var cts = new CancellationTokenSource(PerRequestTimeout);
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (!string.IsNullOrEmpty(referer))
            {
                request.Headers.TryAddWithoutValidation("Referer", referer);
            }

            using var response = await http.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cts.Token);
            var bytes = await response.Content.ReadAsByteArrayAsync(cts.Token);
            var body = Encoding.Latin1.GetString(bytes);
            stopwatch.Stop();
            var status = (int)response.StatusCode;
            if (bodyPreview)
            {
                var preview = body.Replace("\r", " ").Replace("\n", " ");
                if (preview.Length > 160) preview = preview.Substring(0, 160);
                Console.WriteLine(string.Format(
                    CultureInfo.InvariantCulture,
                    "{0,-20} | HTTP {1} | {2,5} ms | {3}",
                    label,
                    status,
                    stopwatch.ElapsedMilliseconds,
                    preview));
            }
            else
            {
                Console.WriteLine(string.Format(
                    CultureInfo.InvariantCulture,
                    "{0,-20} | HTTP {1} | {2,5} ms | body length {3}",
                    label,
                    status,
                    stopwatch.ElapsedMilliseconds,
                    body.Length));
            }
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            Console.WriteLine(string.Format(
                CultureInfo.InvariantCulture,
                "{0,-20} | FAIL | {1,5} ms | {2}",
                label,
                stopwatch.ElapsedMilliseconds,
                Describe(ex)));
        }
    }

    private static string Describe(Exception ex)
    {
        var text = $"{ex.GetType().Name}: {ex.Message}";
        return ex.InnerException is { } inner ? $"{text} ({inner.GetType().Name}: {inner.Message})" : text;
    }

    private static async Task<string> GetStringAsync(
        HttpClient http,
        string url,
        string? referer,
        CancellationToken cancellationToken)
    {
        var bytes = await GetBytesAsync(http, url, referer, cancellationToken);
        return Encoding.UTF8.GetString(bytes);
    }

    private static async Task<byte[]> GetBytesAsync(
        HttpClient http,
        string url,
        string? referer,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (!string.IsNullOrEmpty(referer))
        {
            request.Headers.TryAddWithoutValidation("Referer", referer);
        }

        using var response = await http.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsByteArrayAsync(cancellationToken);
    }

    private static TimeZoneInfo ResolveHktZone()
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById("China Standard Time");
        }
        catch
        {
            return TimeZoneInfo.CreateCustomTimeZone(
                "HKT (UTC+8)",
                TimeSpan.FromHours(8),
                "Hong Kong Time",
                "Hong Kong Time");
        }
    }
}
