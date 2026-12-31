using ChartAnalysis.Models;
using ChartAnalysis.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class ChartFreeSourceServiceTests
{
    private static readonly ChartFreeSourceService Service = new();

    [TestMethod]
    public void BuildYahooDailyUrl_HsiThreeMonths()
    {
        var hsi = ChartSymbolResolver.Resolve("hkHSI");
        Assert.AreEqual(
            "https://query1.finance.yahoo.com/v8/finance/chart/%5EHSI?interval=1d&range=3mo&includePrePost=false",
            ChartFreeSourceService.BuildYahooDailyUrl(hsi, ChartTimeframe.ThreeMonths));
    }

    [TestMethod]
    public void BuildYahooDailyUrl_HkStockOneYear()
    {
        var hk = ChartSymbolResolver.Resolve("hk00700");
        Assert.AreEqual("0700.HK", hk.YahooSymbol);
        Assert.AreEqual(
            "https://query1.finance.yahoo.com/v8/finance/chart/0700.HK?interval=1d&range=1y&includePrePost=false",
            ChartFreeSourceService.BuildYahooDailyUrl(hk, ChartTimeframe.OneYear));
    }

    [TestMethod]
    public void BuildYahooDailyUrl_UsStockAll()
    {
        var us = ChartSymbolResolver.Resolve("usAAPL");
        Assert.AreEqual("AAPL", us.YahooSymbol);
        Assert.AreEqual(
            "https://query1.finance.yahoo.com/v8/finance/chart/AAPL?interval=1d&range=max&includePrePost=false",
            ChartFreeSourceService.BuildYahooDailyUrl(us, ChartTimeframe.All));
    }

    [TestMethod]
    public void BuildYahooHourlyUrl_UsesSixtyMinuteOneMonthRange()
    {
        var hk = ChartSymbolResolver.Resolve("hk00700");
        Assert.AreEqual(
            "https://query1.finance.yahoo.com/v8/finance/chart/0700.HK?interval=60m&range=1mo&includePrePost=false",
            ChartFreeSourceService.BuildYahooHourlyUrl(hk));
    }

    [TestMethod]
    public void BuildYahooFiveMinuteUrl_Hsi()
    {
        var hsi = ChartSymbolResolver.Resolve("hkHSI");
        Assert.AreEqual(
            "https://query1.finance.yahoo.com/v8/finance/chart/%5EHSI?interval=5m&range=1mo&includePrePost=false",
            ChartFreeSourceService.BuildYahooFiveMinuteUrl(hsi));
    }

    [TestMethod]
    public void BuildYahooFiveMinuteUrl_NoYahooMapping_ReturnsEmpty()
    {
        var noYahoo = new ChartSymbol("noYahoo", "No Yahoo", "", "", "00700.hk");
        Assert.AreEqual("", ChartFreeSourceService.BuildYahooFiveMinuteUrl(noYahoo));
        Assert.AreEqual("", ChartFreeSourceService.BuildYahooFiveMinuteUrl(new ChartSymbol("blank", "Blank", "", "", "")));
    }

    [TestMethod]
    public void BuildYahooOneMinuteUrl_Hsi()
    {
        var hsi = ChartSymbolResolver.Resolve("hkHSI");
        Assert.AreEqual(
            "https://query1.finance.yahoo.com/v8/finance/chart/%5EHSI?interval=1m&range=7d&includePrePost=false",
            ChartFreeSourceService.BuildYahooOneMinuteUrl(hsi));
    }

    [TestMethod]
    public void BuildYahooOneMinuteUrl_NoYahooMapping_ReturnsEmpty()
    {
        var noYahoo = new ChartSymbol("noYahoo", "No Yahoo", "", "", "00700.hk");
        Assert.AreEqual("", ChartFreeSourceService.BuildYahooOneMinuteUrl(noYahoo));
        Assert.AreEqual("", ChartFreeSourceService.BuildYahooOneMinuteUrl(new ChartSymbol("blank", "Blank", "", "", "")));
    }

    [TestMethod]
    public async Task GetYahooOneMinuteAsync_BlankSymbol_ReturnsNull()
    {
        var blank = new ChartSymbol("blank", "Blank", "", "", "");
        Assert.IsNull(await Service.GetYahooOneMinuteAsync(blank));

        var noYahoo = new ChartSymbol("noYahoo", "No Yahoo", "", "", "00700.hk");
        Assert.IsNull(await Service.GetYahooOneMinuteAsync(noYahoo));

        var emptyKey = new ChartSymbol("", "Empty", "^HSI", "hkHSI", "00700.hk");
        Assert.IsNull(await Service.GetYahooOneMinuteAsync(emptyKey));
    }

    [TestMethod]
    public async Task GetYahooFiveMinuteAsync_BlankSymbol_ReturnsNull()
    {
        var blank = new ChartSymbol("blank", "Blank", "", "", "");
        Assert.IsNull(await Service.GetYahooFiveMinuteAsync(blank));

        var noYahoo = new ChartSymbol("noYahoo", "No Yahoo", "", "", "00700.hk");
        Assert.IsNull(await Service.GetYahooFiveMinuteAsync(noYahoo));

        var emptyKey = new ChartSymbol("", "Empty", "^HSI", "hkHSI", "00700.hk");
        Assert.IsNull(await Service.GetYahooFiveMinuteAsync(emptyKey));
    }

    [TestMethod]
    public void BuildStooqDailyUrl_HkStock()
    {
        var hk = ChartSymbolResolver.Resolve("hk00700");
        Assert.AreEqual("00700.hk", hk.StooqSymbol);
        Assert.AreEqual(
            "https://stooq.com/q/d/l/?s=00700.hk&i=d",
            ChartFreeSourceService.BuildStooqDailyUrl(hk));
    }

    [TestMethod]
    public async Task GetDailyAsync_NonDailyTimeframe_ReturnsNull()
    {
        var hk = ChartSymbolResolver.Resolve("hk00700");
        Assert.IsNull(await Service.GetDailyAsync(hk, ChartTimeframe.OneMonth));
        Assert.IsNull(await Service.GetDailyAsync(hk, ChartTimeframe.OneDay));
        Assert.IsNull(await Service.GetDailyAsync(hk, ChartTimeframe.FiveDays));
        Assert.IsNull(await Service.GetDailyAsync(hk, ChartTimeframe.OneMinute));
    }

    [TestMethod]
    public async Task BlankSymbols_ReturnNullWithoutRequest()
    {
        var blank = new ChartSymbol("blank", "Blank", "", "", "");
        Assert.IsNull(await Service.GetDailyAsync(blank, ChartTimeframe.ThreeMonths));
        Assert.IsNull(await Service.GetHourlyAsync(blank));

        var emptyKey = new ChartSymbol("", "Empty", "^HSI", "hkHSI", "00700.hk");
        Assert.IsNull(await Service.GetDailyAsync(emptyKey, ChartTimeframe.ThreeMonths));
        Assert.IsNull(await Service.GetHourlyAsync(emptyKey));
    }
}
