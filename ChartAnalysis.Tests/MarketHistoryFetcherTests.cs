using ChartAnalysis.Models;
using ChartAnalysis.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class MarketHistoryFetcherTests
{
    [TestMethod]
    public void SourceOrder_Daily_ReturnsYahooStooqEastmoneyTencent()
    {
        CollectionAssert.AreEqual(
            new[] { "Yahoo Finance", "Stooq", "Eastmoney", "Tencent" },
            new List<string>(MarketHistoryFetcher.SourceOrder("1d")));
    }

    [TestMethod]
    public void SourceOrder_Hourly_PutsEastmoneyFirst()
    {
        CollectionAssert.AreEqual(
            new[] { "Eastmoney", "Yahoo Finance", "Tencent" },
            new List<string>(MarketHistoryFetcher.SourceOrder("60m")));
    }

    [TestMethod]
    public void SourceOrder_FiveMinute_ReturnsEastmoneyTencentYahoo()
    {
        CollectionAssert.AreEqual(
            new[] { "Eastmoney", "Tencent", "Yahoo Finance" },
            new List<string>(MarketHistoryFetcher.SourceOrder("5m")));
    }

    [TestMethod]
    public void SourceOrder_UnsupportedOrBlankInterval_ReturnsEmpty()
    {
        Assert.AreEqual(0, MarketHistoryFetcher.SourceOrder("1m").Count);
        Assert.AreEqual(0, MarketHistoryFetcher.SourceOrder("").Count);
        Assert.AreEqual(0, MarketHistoryFetcher.SourceOrder("   ").Count);
        Assert.AreEqual(0, MarketHistoryFetcher.SourceOrder(null!).Count);
    }

    [TestMethod]
    public async Task FetchCandidatesAsync_BlankSymbol_ReturnsEmptyWithoutNetwork()
    {
        var fetcher = new MarketHistoryFetcher();

        var result = await fetcher.FetchCandidatesAsync(
            ChartSymbolResolver.Resolve(""),
            "60m",
            null);

        Assert.AreEqual(0, result.Count);
    }

    [TestMethod]
    public async Task FetchCandidatesAsync_UnsupportedInterval_ReturnsEmpty()
    {
        var hsi = ChartSymbolResolver.Resolve("hkHSI");

        var result = await new MarketHistoryFetcher().FetchCandidatesAsync(hsi, "1h", null);

        Assert.AreEqual(0, result.Count);
    }

    [TestMethod]
    public async Task FetchCandidatesAsync_HourlyWithEastmoneyFiveMinuteFailure_UsesTencentMinuteFallback()
    {
        var symbol = new ChartSymbol("hkHSI", "Hang Seng Index", "", "hkHSI", "", "100.HSI");
        var eastmoney = new EastmoneyHistoryService((_, _) => Task.FromResult<string?>("{}"));
        var tencentJson = TencentHistoryServiceTests.BuildMinuteQueryJson(120);
        var tencent = new TencentHistoryService((url, _) => Task.FromResult<string?>(
            url.Contains("day/query", StringComparison.Ordinal) ? tencentJson : "{}"));
        var fetcher = new MarketHistoryFetcher(
            freeSource: null,
            eastmoney: eastmoney,
            tencent: tencent);

        var result = await fetcher.FetchCandidatesAsync(symbol, "60m", null);

        Assert.AreEqual(1, result.Count);
        Assert.AreEqual("Tencent 1m→60m", result[0].Source);
        Assert.AreEqual(3, result[0].Bars.Count);
        Assert.IsTrue(result[0].Bars.Any(bar => bar.Volume > 0));
        Assert.AreEqual(
            result[0].Bars.Count,
            result[0].Bars.Select(bar => bar.Time).Distinct().Count());
    }
}
