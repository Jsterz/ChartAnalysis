using ChartAnalysis.Models;
using ChartAnalysis.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class EastmoneyHistoryServiceTests
{
    [TestMethod]
    public void BuildUrl_Hsi_DailyHourlyAndFiveMinute_UseExpectedKltAndLmt()
    {
        var symbol = ChartSymbolResolver.Resolve("hkHSI");

        Assert.AreEqual(
            "https://push2his.eastmoney.com/api/qt/stock/kline/get?secid=100.HSI&klt=101&fqt=0&lmt=250&end=20500101&fields1=f1,f2,f3,f4,f5,f6&fields2=f51,f52,f53,f54,f55,f56,f57,f58",
            EastmoneyHistoryService.BuildUrl(symbol, "101", 250));
        Assert.AreEqual(
            "https://push2his.eastmoney.com/api/qt/stock/kline/get?secid=100.HSI&klt=60&fqt=0&lmt=240&end=20500101&fields1=f1,f2,f3,f4,f5,f6&fields2=f51,f52,f53,f54,f55,f56,f57,f58",
            EastmoneyHistoryService.BuildUrl(symbol, "60", 240));
        Assert.AreEqual(
            "https://push2his.eastmoney.com/api/qt/stock/kline/get?secid=100.HSI&klt=5&fqt=0&lmt=400&end=20500101&fields1=f1,f2,f3,f4,f5,f6&fields2=f51,f52,f53,f54,f55,f56,f57,f58",
            EastmoneyHistoryService.BuildUrl(symbol, "5", 400));
    }

    [TestMethod]
    public void BuildUrl_BlankEastmoneySymbol_ReturnsEmpty()
    {
        var symbol = new ChartSymbol("test", "Test", "", "", "", "");

        Assert.AreEqual("", EastmoneyHistoryService.BuildUrl(symbol, "101", 250));
        Assert.AreEqual("", EastmoneyHistoryService.BuildUrl(null!, "101", 250));
    }

    [TestMethod]
    public async Task GetDailyAsync_BlankSymbolOrBlankEastmoneySymbol_ReturnsNull()
    {
        var service = new EastmoneyHistoryService();
        var blank = ChartSymbolResolver.Resolve("");
        var noEastmoney = new ChartSymbol("test", "Test", "", "", "", "");

        Assert.IsNull(await service.GetDailyAsync(blank));
        Assert.IsNull(await service.GetDailyAsync(noEastmoney));
    }

    [TestMethod]
    public void BuildUrl_OneMinuteHistory_UsesKlt1AndLmt1000()
    {
        var symbol = ChartSymbolResolver.Resolve("hkHSI");

        Assert.AreEqual(
            "https://push2his.eastmoney.com/api/qt/stock/kline/get?secid=100.HSI&klt=1&fqt=0&lmt=1000&end=20500101&fields1=f1,f2,f3,f4,f5,f6&fields2=f51,f52,f53,f54,f55,f56,f57,f58",
            EastmoneyHistoryService.BuildUrl(symbol, "1", 1000));
    }

    [TestMethod]
    public async Task GetOneMinuteAsync_RequestsKlt1Lmt1000()
    {
        var requests = new List<string>();
        var service = new EastmoneyHistoryService((url, _) =>
        {
            requests.Add(url);
            return Task.FromResult<string?>(null);
        });
        var hsi = ChartSymbolResolver.Resolve("hkHSI");

        await service.GetOneMinuteAsync(hsi);

        Assert.IsTrue(requests.Count >= 1);
        StringAssert.Contains(requests[0], "klt=1");
        StringAssert.Contains(requests[0], "fqt=0");
        StringAssert.Contains(requests[0], "lmt=1000");
    }

    [TestMethod]
    public void BuildUrl_FiveMinuteHistory_UsesKlt5AndLmt2000()
    {
        var symbol = ChartSymbolResolver.Resolve("hkHSI");

        Assert.AreEqual(
            "https://push2his.eastmoney.com/api/qt/stock/kline/get?secid=100.HSI&klt=5&fqt=0&lmt=2000&end=20500101&fields1=f1,f2,f3,f4,f5,f6&fields2=f51,f52,f53,f54,f55,f56,f57,f58",
            EastmoneyHistoryService.BuildUrl(symbol, "5", 2000));
    }

    [TestMethod]
    public void GetFiveMinuteHistoryAsync_DefaultLimit_Is2000()
    {
        var method = typeof(EastmoneyHistoryService).GetMethod(
            nameof(EastmoneyHistoryService.GetFiveMinuteHistoryAsync));

        Assert.IsNotNull(method);
        var parameters = method!.GetParameters();
        Assert.AreEqual(3, parameters.Length);
        Assert.AreEqual(2000, (int)parameters[1].DefaultValue!);
    }

    [TestMethod]
    public async Task GetFiveMinuteHistoryAsync_BlankOrInvalidInputs_ReturnsNull()
    {
        var service = new EastmoneyHistoryService();
        var hsi = ChartSymbolResolver.Resolve("hkHSI");
        var noEastmoney = new ChartSymbol("test", "Test", "", "", "", "");

        Assert.IsNull(await service.GetFiveMinuteHistoryAsync(null!));
        Assert.IsNull(await service.GetFiveMinuteHistoryAsync(noEastmoney));
        Assert.IsNull(await service.GetFiveMinuteHistoryAsync(hsi, 0));
    }

    private const string FiveMinuteHsiKlineJson = """
        {
          "rc": 0,
          "data": {
            "code": "100.HSI",
            "preKPrice": 22496.09,
            "klines": [
              "2026-12-30 09:30,22550.00,22577.87,22585.10,22540.00,800,18000000.00,0.12",
              "2026-12-30 09:35,22560.00,22555.00,22570.00,22550.00,900,19000000.00,0.10"
            ]
          }
        }
        """;

    [TestMethod]
    public async Task GetFiveMinuteHistoryAsync_Hsi_RequestsKlt5LmtLimitAndParsesOneDayBars()
    {
        var requests = new List<string>();
        var service = new EastmoneyHistoryService((url, _) =>
        {
            requests.Add(url);
            return Task.FromResult<string?>(FiveMinuteHsiKlineJson);
        });
        var hsi = ChartSymbolResolver.Resolve("hkHSI");

        var result = await service.GetFiveMinuteHistoryAsync(hsi, 2000);

        Assert.AreEqual(1, requests.Count);
        StringAssert.Contains(requests[0], "secid=100.HSI");
        StringAssert.Contains(requests[0], "klt=5");
        StringAssert.Contains(requests[0], "lmt=2000");
        StringAssert.Contains(requests[0], "fields1=f1,f2,f3,f4,f5,f6");
        StringAssert.Contains(requests[0], "fields2=f51,f52,f53,f54,f55,f56,f57,f58");

        Assert.IsNotNull(result);
        Assert.AreEqual("Eastmoney", result!.Source);
        Assert.IsFalse(result.IsRealtime);
        Assert.AreEqual(22496.09, result.PreviousClose);
        Assert.AreEqual(2, result.Bars.Count);
        Assert.AreEqual(new DateTime(2026, 12, 30, 9, 30, 0), result.Bars[0].Time);
        Assert.AreEqual(22550.00, result.Bars[0].Open);
        Assert.AreEqual(22585.10, result.Bars[0].High);
        Assert.AreEqual(22540.00, result.Bars[0].Low);
        Assert.AreEqual(22577.87, result.Bars[0].Close);
        Assert.AreEqual(800d, result.Bars[0].Volume);
        Assert.AreEqual(new DateTime(2026, 12, 30, 9, 35, 0), result.Bars[1].Time);
        Assert.AreEqual(22560.00, result.Bars[1].Open);
        Assert.AreEqual(22555.00, result.Bars[1].Close);

        // A non-default limit is forwarded through FetchAsync as lmt=limit.
        requests.Clear();
        await service.GetFiveMinuteHistoryAsync(hsi, 1500);
        Assert.AreEqual(1, requests.Count);
        StringAssert.Contains(requests[0], "klt=5");
        StringAssert.Contains(requests[0], "lmt=1500");
    }

    [TestMethod]
    public async Task GetFiveMinuteHistoryAsync_FirstAttemptNull_RetriesOnceAndParses()
    {
        var requests = new List<string>();
        var service = new EastmoneyHistoryService((url, _) =>
        {
            requests.Add(url);
            return Task.FromResult<string?>(requests.Count == 1 ? null : FiveMinuteHsiKlineJson);
        });
        var hsi = ChartSymbolResolver.Resolve("hkHSI");

        var result = await service.GetFiveMinuteHistoryAsync(hsi, 2000);

        Assert.AreEqual(2, requests.Count);
        Assert.AreEqual(requests[0], requests[1]);
        Assert.IsNotNull(result);
        Assert.AreEqual(2, result!.Bars.Count);
    }

    [TestMethod]
    public async Task GetFiveMinuteHistoryAsync_CancelledToken_ThrowsAndSkipsFetchAndRetry()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var hsi = ChartSymbolResolver.Resolve("hkHSI");

        // Pre-cancelled token: cancellation propagates before any request is issued, even though
        // the delegate would have returned null.
        var requests = new List<string>();
        var noFetchService = new EastmoneyHistoryService((url, _) =>
        {
            requests.Add(url);
            return Task.FromResult<string?>(null);
        });

        await Assert.ThrowsExceptionAsync<OperationCanceledException>(
            () => noFetchService.GetFiveMinuteHistoryAsync(hsi, 2000, cts.Token));
        Assert.AreEqual(0, requests.Count);

        // Delegate-driven cancellation is propagated rather than converted into null.
        var cancelService = new EastmoneyHistoryService((_, token) =>
            Task.FromException<string?>(new OperationCanceledException(token)));
        await Assert.ThrowsExceptionAsync<OperationCanceledException>(
            () => cancelService.GetFiveMinuteHistoryAsync(hsi, 2000, cts.Token));

        // Cancellation raised during the first attempt suppresses the retry and propagates.
        using var midway = new CancellationTokenSource();
        var retryRequests = new List<string>();
        var midwayService = new EastmoneyHistoryService((url, _) =>
        {
            retryRequests.Add(url);
            midway.Cancel();
            return Task.FromResult<string?>(null);
        });
        await Assert.ThrowsExceptionAsync<OperationCanceledException>(
            () => midwayService.GetFiveMinuteHistoryAsync(hsi, 2000, midway.Token));
        Assert.AreEqual(1, retryRequests.Count);
    }
}
