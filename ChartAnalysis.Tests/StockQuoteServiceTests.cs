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
}
