using System.Net.Http;
using ChartAnalysis.Models;
using ChartAnalysis.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class StockQuoteServiceTests
{
    [TestMethod]
    public void ToYahooSymbol_MapsHongKongUsAndMainlandSymbols()
    {
        Assert.AreEqual("0700.HK", StockQuoteService.ToYahooSymbol("hk00700"));
        Assert.AreEqual("AAPL", StockQuoteService.ToYahooSymbol("usAAPL"));
        Assert.AreEqual("BRK-B", StockQuoteService.ToYahooSymbol("usBRK.B"));
        Assert.AreEqual("600519.SS", StockQuoteService.ToYahooSymbol("sh600519"));
        Assert.AreEqual("000001.SZ", StockQuoteService.ToYahooSymbol("sz000001"));
        Assert.IsNull(StockQuoteService.ToYahooSymbol("xx123"));
        Assert.IsNull(StockQuoteService.ToYahooSymbol(""));
    }

    [TestMethod]
    public void ToYahooSymbol_MapsGlobalConstituentPrefixesAndExceptions()
    {
        Assert.AreEqual("MC.PA", StockQuoteService.ToYahooSymbol("frMC"));
        Assert.AreEqual("MT.AS", StockQuoteService.ToYahooSymbol("frMT"));
        Assert.AreEqual("SAP.DE", StockQuoteService.ToYahooSymbol("deSAP"));
        Assert.AreEqual("AZN.L", StockQuoteService.ToYahooSymbol("ukAZN"));
        Assert.AreEqual("BT-A.L", StockQuoteService.ToYahooSymbol("ukBT.A"));
        Assert.AreEqual("SN.L", StockQuoteService.ToYahooSymbol("ukSN."));
        Assert.AreEqual("TW.L", StockQuoteService.ToYahooSymbol("ukTW."));
        Assert.AreEqual("UU.L", StockQuoteService.ToYahooSymbol("ukUU."));
        Assert.AreEqual("FLUT", StockQuoteService.ToYahooSymbol("ukFLTR"));
        Assert.AreEqual("CRH", StockQuoteService.ToYahooSymbol("ukCRH"));
        Assert.AreEqual("BA.L", StockQuoteService.ToYahooSymbol("ukBA"));
        Assert.AreEqual("BTRW.L", StockQuoteService.ToYahooSymbol("ukBTRW"));
        Assert.AreEqual("9983.T", StockQuoteService.ToYahooSymbol("jp9983"));
        Assert.AreEqual("005930.KS", StockQuoteService.ToYahooSymbol("kr005930"));
        Assert.AreEqual("086520.KQ", StockQuoteService.ToYahooSymbol("kr086520"));
        Assert.AreEqual("CBA.AX", StockQuoteService.ToYahooSymbol("auCBA"));
        Assert.AreEqual("RELIANCE.NS", StockQuoteService.ToYahooSymbol("inRELIANCE"));
        Assert.AreEqual("M&M.NS", StockQuoteService.ToYahooSymbol("inM_M"));
        Assert.AreEqual("TMCV.NS", StockQuoteService.ToYahooSymbol("inTMCV"));
    }

    [TestMethod]
    public void ToStooqSymbol_MapsUsAndHongKongSymbols()
    {
        Assert.AreEqual("aapl.us", StockQuoteService.ToStooqSymbol("usAAPL"));
        Assert.AreEqual("00700.hk", StockQuoteService.ToStooqSymbol("hk00700"));
        Assert.IsNull(StockQuoteService.ToStooqSymbol("sh600519"));
        Assert.IsNull(StockQuoteService.ToStooqSymbol(""));
    }

    [TestMethod]
    public async Task GetChangePercentsAsync_NoUsableSymbols_ReturnsEmptySnapshotWithoutNetwork()
    {
        var service = new StockQuoteService();

        var snapshot = await service.GetChangePercentsAsync(new[] { "", "  ", "bad symbol!" });

        Assert.IsNull(snapshot.AsOf);
        Assert.AreEqual(0, snapshot.ChangePercents.Count);
        Assert.AreEqual(0, snapshot.Errors.Count);
    }

    [TestMethod]
    public async Task GetDailyHistoryAsync_InvalidSymbol_ThrowsWithoutNetwork()
    {
        var service = new StockQuoteService();

        await Assert.ThrowsExceptionAsync<InvalidOperationException>(
            () => service.GetDailyHistoryAsync("bad symbol!"));
    }

    // ---------------------------------------------- daily history source chain

    private static DailyPrice Day(int day, double close) =>
        new(new DateTime(2026, 12, day), close, close, close, close, 100);

    private static StockQuoteService ServiceWithDailySources(
        IReadOnlyList<(string Name, Func<string, int, CancellationToken, Task<IReadOnlyList<DailyPrice>>> Fetch)> sources) =>
        new(
            sources,
            (_, _) => Task.FromResult<ChartQuote?>(null),
            (_, _) => Task.FromResult(new QuoteSnapshot(new Dictionary<string, double>(), null)));

    [TestMethod]
    public async Task GetDailyHistoryAsync_FirstSourceFailsSecondEmpty_ThirdWins()
    {
        var service = ServiceWithDailySources(new (string Name, Func<string, int, CancellationToken, Task<IReadOnlyList<DailyPrice>>> Fetch)[]
        {
            ("Broken", (_, _, _) => Task.FromException<IReadOnlyList<DailyPrice>>(
                new InvalidOperationException("boom"))),
            ("Empty", (_, _, _) => Task.FromResult<IReadOnlyList<DailyPrice>>(Array.Empty<DailyPrice>())),
            ("Backup", (_, _, _) => Task.FromResult<IReadOnlyList<DailyPrice>>(
                new[] { Day(30, 100), Day(31, 110) })),
        });

        var prices = await service.GetDailyHistoryAsync("hk00700", 30);

        Assert.AreEqual(2, prices.Count);
        Assert.AreEqual(110.0, prices[1].Close);
    }

    [TestMethod]
    public async Task GetDailyHistoryAsync_FirstSourceSucceeds_LaterSourcesNotCalled()
    {
        var laterCalled = false;
        var service = ServiceWithDailySources(new (string Name, Func<string, int, CancellationToken, Task<IReadOnlyList<DailyPrice>>> Fetch)[]
        {
            ("Primary", (_, _, _) => Task.FromResult<IReadOnlyList<DailyPrice>>(
                new[] { Day(30, 100), Day(31, 101) })),
            ("Later", (_, _, _) =>
            {
                laterCalled = true;
                return Task.FromResult<IReadOnlyList<DailyPrice>>(Array.Empty<DailyPrice>());
            }),
        });

        var prices = await service.GetDailyHistoryAsync("hk00700", 30);

        Assert.AreEqual(2, prices.Count);
        Assert.IsFalse(laterCalled);
    }

    [TestMethod]
    public async Task GetDailyHistoryAsync_AllSourcesFail_ThrowsNamingSources()
    {
        var service = ServiceWithDailySources(new (string Name, Func<string, int, CancellationToken, Task<IReadOnlyList<DailyPrice>>> Fetch)[]
        {
            ("Tencent", (_, _, _) => Task.FromException<IReadOnlyList<DailyPrice>>(
                new InvalidOperationException("waf"))),
        });

        var ex = await Assert.ThrowsExceptionAsync<InvalidOperationException>(
            () => service.GetDailyHistoryAsync("hk00700", 30));

        StringAssert.Contains(ex.Message, "Tencent");
    }

    [TestMethod]
    public void ToDailyPrices_OrdersFiltersAndTakesLast()
    {
        var bars = new[]
        {
            new PriceBar(new DateTime(2026, 12, 31), 110, 110, 110, 110, 5),
            new PriceBar(new DateTime(2026, 12, 29), 90, 90, 90, 90, 5),
            new PriceBar(new DateTime(2026, 12, 30), 100, 100, 100, double.NaN, 5),
        };

        var prices = StockQuoteService.ToDailyPrices(bars, 30);

        Assert.AreEqual(2, prices.Count);
        Assert.AreEqual(new DateTime(2026, 12, 29), prices[0].Date);
        Assert.AreEqual(110.0, prices[1].Close);

        var lastOnly = StockQuoteService.ToDailyPrices(bars, 1);
        Assert.AreEqual(1, lastOnly.Count);
        Assert.AreEqual(110.0, lastOnly[0].Close);
        Assert.AreEqual(0, StockQuoteService.ToDailyPrices(null, 30).Count);
    }

    // ---------------------------------------------- live quote fallback

    [TestMethod]
    public void ComputeChangePercent_UsesPriceAgainstPreviousClose()
    {
        Assert.AreEqual(
            (double?)10.0,
            StockQuoteService.ComputeChangePercent(new ChartQuote(110, 100, null, "Eastmoney")));
        Assert.IsNull(StockQuoteService.ComputeChangePercent(null));
        Assert.IsNull(StockQuoteService.ComputeChangePercent(new ChartQuote(110, null, null, "Eastmoney")));
        Assert.IsNull(StockQuoteService.ComputeChangePercent(new ChartQuote(110, 0, null, "Eastmoney")));
        Assert.IsNull(StockQuoteService.ComputeChangePercent(new ChartQuote(0, 100, null, "Eastmoney")));
    }

    private static StockQuoteService ServiceWithQuoteRoutes(
        Func<IReadOnlyList<string>, CancellationToken, Task<QuoteSnapshot>> batch,
        Func<string, CancellationToken, Task<ChartQuote?>> liveFallback) =>
        new(
            Array.Empty<(string Name, Func<string, int, CancellationToken, Task<IReadOnlyList<DailyPrice>>> Fetch)>(),
            liveFallback,
            batch);

    [TestMethod]
    public async Task GetChangePercentsAsync_BatchMissesSymbol_LiveFallbackFillsIt()
    {
        var service = ServiceWithQuoteRoutes(
            (_, _) => Task.FromResult(new QuoteSnapshot(
                new Dictionary<string, double> { ["hk00700"] = -0.62 },
                null)),
            (symbol, _) => Task.FromResult(symbol == "hk00005"
                ? new ChartQuote?(new ChartQuote(110, 100, null, "Eastmoney"))
                : null));

        var snapshot = await service.GetChangePercentsAsync(new[] { "hk00700", "hk00005", "usAAPL" });

        Assert.AreEqual(2, snapshot.ChangePercents.Count);
        Assert.AreEqual(-0.62, snapshot.ChangePercents["hk00700"]);
        Assert.AreEqual(10.0, snapshot.ChangePercents["hk00005"]);
    }

    [TestMethod]
    public async Task GetChangePercentsAsync_BatchThrows_LiveFallbackStillAnswers()
    {
        var service = ServiceWithQuoteRoutes(
            (_, _) => Task.FromException<QuoteSnapshot>(new HttpRequestException("down")),
            (_, _) => Task.FromResult<ChartQuote?>(new ChartQuote(90, 100, null, "Eastmoney")));

        var snapshot = await service.GetChangePercentsAsync(new[] { "hk00700" });

        Assert.AreEqual(1, snapshot.ChangePercents.Count);
        Assert.AreEqual(-10.0, snapshot.ChangePercents["hk00700"]);
    }
}
