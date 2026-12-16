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
    public void ParseStooqCsv_ParsesValidRowsAndSkipsInvalidOnes()
    {
        const string csv = """
            Date,Open,High,Low,Close,Volume
            2026-12-10,100,105,99,104,1000000
            2026-12-11,104,108,103,107.5,1200000
            bad-row,1,2,3,4,5
            2026-12-12,100,105,99,not-a-number,0
            """;

        var prices = StockQuoteService.ParseStooqCsv(csv);

        Assert.AreEqual(2, prices.Count);
        Assert.AreEqual(new DateTime(2026, 12, 10), prices[0].Date);
        Assert.AreEqual(104d, prices[0].Close);
        Assert.AreEqual(new DateTime(2026, 12, 11), prices[1].Date);
        Assert.AreEqual(107.5d, prices[1].Close);
        Assert.AreEqual(1200000d, prices[1].Volume);
    }

    [TestMethod]
    public async Task GetDailyHistoryAsync_InvalidSymbol_ThrowsWithoutNetwork()
    {
        var service = new StockQuoteService();

        await Assert.ThrowsExceptionAsync<InvalidOperationException>(
            () => service.GetDailyHistoryAsync("bad symbol!"));
    }
}
