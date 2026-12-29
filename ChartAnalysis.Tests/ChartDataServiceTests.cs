using ChartAnalysis.Models;
using ChartAnalysis.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class ChartDataServiceTests
{
    private static readonly PriceBar[] TwoFiveMinuteBars =
    {
        new(new DateTime(2026, 1, 5, 10, 0, 0), 19900, 19950, 19890, 19920, 400),
        new(new DateTime(2026, 1, 5, 10, 5, 0), 19920, 19960, 19910, 19940, 500),
    };

    [TestMethod]
    public void BuildUrls_IndexOneDay_UsesIntradayEndpoints()
    {
        var symbol = ChartSymbolResolver.Resolve("hkHSI");

        Assert.AreEqual(
            "https://query1.finance.yahoo.com/v8/finance/chart/%5EHSI?interval=5m&range=1d&includePrePost=false",
            ChartDataService.BuildYahooUrl(symbol, ChartTimeframe.OneDay));
        Assert.AreEqual(
            "https://ifzq.gtimg.cn/appstock/app/kline/mkline?param=hkHSI,m5,,100",
            ChartDataService.BuildTencentKlineUrl(symbol, ChartTimeframe.OneDay));
        Assert.AreEqual(
            "https://qt.gtimg.cn/q=hkHSI",
            ChartDataService.BuildTencentQuoteUrl(symbol));
    }

    [TestMethod]
    public void BuildUrls_HkStockOneYear_UsesDailyFqklineAndStooq()
    {
        var symbol = ChartSymbolResolver.Resolve("hk00700");

        Assert.AreEqual(
            "https://query1.finance.yahoo.com/v8/finance/chart/0700.HK?interval=1d&range=1y&includePrePost=false",
            ChartDataService.BuildYahooUrl(symbol, ChartTimeframe.OneYear));
        Assert.AreEqual(
            "https://web.ifzq.gtimg.cn/appstock/app/fqkline/get?param=hk00700,day,,,320,qfq",
            ChartDataService.BuildTencentKlineUrl(symbol, ChartTimeframe.OneYear));
        Assert.AreEqual(
            "https://qt.gtimg.cn/q=hk00700",
            ChartDataService.BuildTencentQuoteUrl(symbol));
        Assert.AreEqual(
            "https://stooq.com/q/d/l/?s=00700.hk&i=d",
            ChartDataService.BuildStooqUrl(symbol));
    }

    [TestMethod]
    public void BuildUrls_UsStockOneDay_UsesIntradayEndpointsAndStooq()
    {
        var symbol = ChartSymbolResolver.Resolve("usAAPL");

        Assert.AreEqual(
            "https://query1.finance.yahoo.com/v8/finance/chart/AAPL?interval=5m&range=1d&includePrePost=false",
            ChartDataService.BuildYahooUrl(symbol, ChartTimeframe.OneDay));
        Assert.AreEqual(
            "https://ifzq.gtimg.cn/appstock/app/kline/mkline?param=usAAPL,m5,,100",
            ChartDataService.BuildTencentKlineUrl(symbol, ChartTimeframe.OneDay));
        Assert.AreEqual(
            "https://stooq.com/q/d/l/?s=aapl.us&i=d",
            ChartDataService.BuildStooqUrl(symbol));
    }

    [TestMethod]
    public void BuildUrls_ShStockOneDay_UsesIntradayEndpoints()
    {
        var symbol = ChartSymbolResolver.Resolve("sh600519");

        Assert.AreEqual(
            "https://query1.finance.yahoo.com/v8/finance/chart/600519.SS?interval=5m&range=1d&includePrePost=false",
            ChartDataService.BuildYahooUrl(symbol, ChartTimeframe.OneDay));
        Assert.AreEqual(
            "https://ifzq.gtimg.cn/appstock/app/kline/mkline?param=sh600519,m5,,100",
            ChartDataService.BuildTencentKlineUrl(symbol, ChartTimeframe.OneDay));
        Assert.AreEqual(
            "https://qt.gtimg.cn/q=sh600519",
            ChartDataService.BuildTencentQuoteUrl(symbol));
    }

    [TestMethod]
    public void ApplyLiveQuote_SameFiveMinuteBar_UpdatesCloseAndRangeWithoutAppending()
    {
        var series = CreateSeries(ChartTimeframe.OneDay, TwoFiveMinuteBars, 19880);
        var quote = new ChartQuote(19990, 19800, new DateTime(2026, 1, 5, 10, 8, 0), "Tencent");

        var updated = ChartDataService.ApplyLiveQuote(series, quote);

        Assert.AreEqual("hkHSI", updated.Symbol);
        Assert.AreEqual("Hang Seng Index", updated.DisplayName);
        Assert.AreEqual(ChartTimeframe.OneDay, updated.Timeframe);
        Assert.AreEqual("Yahoo Finance", updated.Source);
        Assert.IsTrue(updated.IsIntraday);
        Assert.AreEqual(5, updated.BarMinutes);
        Assert.IsTrue(updated.FetchedAtUtc > series.FetchedAtUtc);
        Assert.AreEqual(19880d, updated.PreviousClose, "existing PreviousClose is kept");

        Assert.AreEqual(2, updated.Bars.Count);
        Assert.AreEqual(TwoFiveMinuteBars[0], updated.Bars[0]);
        var last = updated.Bars[1];
        Assert.AreEqual(new DateTime(2026, 1, 5, 10, 5, 0), last.Time);
        Assert.AreEqual(19920d, last.Open);
        Assert.AreEqual(19990d, last.Close);
        Assert.AreEqual(19990d, last.High, "high extended to the quote price");
        Assert.AreEqual(19910d, last.Low);
        Assert.AreEqual(500d, last.Volume);

        var lowerQuote = new ChartQuote(19850, 19800, new DateTime(2026, 1, 5, 10, 7, 0), "Tencent");
        var lowerUpdated = ChartDataService.ApplyLiveQuote(series, lowerQuote);
        Assert.AreEqual(2, lowerUpdated.Bars.Count);
        var lowerLast = lowerUpdated.Bars[1];
        Assert.AreEqual(19850d, lowerLast.Close);
        Assert.AreEqual(19960d, lowerLast.High);
        Assert.AreEqual(19850d, lowerLast.Low, "low extended to the quote price");

        // The source series must not be mutated.
        Assert.AreEqual(19940d, series.Bars[1].Close);
        Assert.AreEqual(19960d, series.Bars[1].High);
        Assert.AreEqual(19910d, series.Bars[1].Low);
        Assert.AreEqual(19880d, series.PreviousClose);
    }

    [TestMethod]
    public void ApplyLiveQuote_QuoteAtNextFiveMinuteBoundary_AppendsBarWithQuoteTime()
    {
        var series = CreateSeries(ChartTimeframe.OneDay, TwoFiveMinuteBars, 19880);
        var quoteTime = new DateTime(2026, 1, 5, 10, 10, 0);
        var quote = new ChartQuote(19990, 19800, quoteTime, "Tencent");

        var updated = ChartDataService.ApplyLiveQuote(series, quote);

        Assert.AreEqual(3, updated.Bars.Count);
        Assert.AreEqual(TwoFiveMinuteBars[0], updated.Bars[0]);
        Assert.AreEqual(new DateTime(2026, 1, 5, 10, 5, 0), updated.Bars[1].Time);

        var appended = updated.Bars[2];
        Assert.AreEqual(quoteTime, appended.Time);
        Assert.AreEqual(19990d, appended.Open);
        Assert.AreEqual(19990d, appended.High);
        Assert.AreEqual(19990d, appended.Low);
        Assert.AreEqual(19990d, appended.Close);
        Assert.AreEqual(0d, appended.Volume);
    }

    [TestMethod]
    public void ApplyLiveQuote_QuoteInsideCurrentBar_DoesNotAppend()
    {
        var series = CreateSeries(ChartTimeframe.OneDay, TwoFiveMinuteBars, 19880);
        var quote = new ChartQuote(19990, 19800, new DateTime(2026, 1, 5, 10, 9, 59), "Tencent");

        var updated = ChartDataService.ApplyLiveQuote(series, quote);

        Assert.AreEqual(2, updated.Bars.Count);
    }

    [TestMethod]
    public void ApplyLiveQuote_DailySeries_NeverAppends()
    {
        var dailyBars = new[]
        {
            new PriceBar(new DateTime(2026, 1, 2), 100, 102, 99, 101, 1000),
            new PriceBar(new DateTime(2026, 1, 5), 101, 103, 100, 102, 1200),
        };
        var series = CreateSeries(ChartTimeframe.ThreeMonths, dailyBars, 100.5);
        var quote = new ChartQuote(105, 101, new DateTime(2026, 1, 6, 15, 0, 0), "Tencent");

        var updated = ChartDataService.ApplyLiveQuote(series, quote);

        Assert.IsFalse(updated.IsIntraday);
        Assert.AreEqual(0, updated.BarMinutes);
        Assert.AreEqual(2, updated.Bars.Count);
        var last = updated.Bars[1];
        Assert.AreEqual(new DateTime(2026, 1, 5), last.Time);
        Assert.AreEqual(105d, last.Close);
        Assert.AreEqual(105d, last.High);
        Assert.AreEqual(100d, last.Low);
        Assert.AreEqual(100.5d, updated.PreviousClose);
    }

    [TestMethod]
    public void ApplyLiveQuote_NullPreviousClose_IsFilledFromQuote()
    {
        var series = CreateSeries(ChartTimeframe.OneDay, TwoFiveMinuteBars, null);
        var quote = new ChartQuote(19990, 19800, new DateTime(2026, 1, 5, 10, 8, 0), "Tencent");

        var updated = ChartDataService.ApplyLiveQuote(series, quote);

        Assert.IsNull(series.PreviousClose);
        Assert.AreEqual(19800d, updated.PreviousClose);
    }

    [TestMethod]
    public void ApplyLiveQuote_EmptySeries_CreatesSingleBarAtQuoteTime()
    {
        var series = CreateSeries(ChartTimeframe.OneDay, Array.Empty<PriceBar>(), null);
        var quoteTime = new DateTime(2026, 1, 5, 10, 0, 0);
        var quote = new ChartQuote(50, 49, quoteTime, "Tencent");

        var updated = ChartDataService.ApplyLiveQuote(series, quote);

        Assert.AreEqual(1, updated.Bars.Count);
        var bar = updated.Bars[0];
        Assert.AreEqual(quoteTime, bar.Time);
        Assert.AreEqual(50d, bar.Open);
        Assert.AreEqual(50d, bar.High);
        Assert.AreEqual(50d, bar.Low);
        Assert.AreEqual(50d, bar.Close);
        Assert.AreEqual(0d, bar.Volume);
        Assert.AreEqual(49d, updated.PreviousClose);
        Assert.AreEqual(5, updated.BarMinutes);
        Assert.IsTrue(updated.IsIntraday);
    }

    [TestMethod]
    public void ApplyLiveQuote_EmptySeriesWithoutQuoteTime_UsesNow()
    {
        var series = CreateSeries(ChartTimeframe.OneDay, Array.Empty<PriceBar>(), null);
        var before = DateTime.Now;
        var updated = ChartDataService.ApplyLiveQuote(
            series,
            new ChartQuote(50, null, null, "Tencent"));
        var after = DateTime.Now;

        Assert.AreEqual(1, updated.Bars.Count);
        Assert.IsTrue(updated.Bars[0].Time >= before && updated.Bars[0].Time <= after);
        Assert.IsNull(updated.PreviousClose);
    }

    [TestMethod]
    public async Task GetSeriesAsync_BlankKey_ReturnsNull()
    {
        var service = new ChartDataService();
        var blank = new ChartSymbol("   ", "Blank", "^HSI", "hkHSI", "00700.hk");

        Assert.IsNull(await service.GetSeriesAsync(blank, ChartTimeframe.OneDay));
    }

    [TestMethod]
    public async Task GetSeriesAsync_NoProviderSymbols_ReturnsNull()
    {
        var service = new ChartDataService();
        var noProviders = new ChartSymbol("hkHSI", "Hang Seng Index", "", "", "");

        Assert.IsNull(await service.GetSeriesAsync(noProviders, ChartTimeframe.OneDay));
    }

    [TestMethod]
    public async Task GetLiveQuoteAsync_BlankTencentSymbol_ReturnsNull()
    {
        var service = new ChartDataService();
        var noTencent = new ChartSymbol("hkHSI", "Hang Seng Index", "^HSI", "", "");

        Assert.IsNull(await service.GetLiveQuoteAsync(noTencent));
    }

    private static ChartSeries CreateSeries(
        ChartTimeframe timeframe,
        IReadOnlyList<PriceBar> bars,
        double? previousClose) =>
        new(
            "hkHSI",
            "Hang Seng Index",
            timeframe,
            bars,
            "Yahoo Finance",
            new DateTime(2026, 1, 5, 2, 0, 0, DateTimeKind.Utc),
            ChartTimeframes.IsIntraday(timeframe),
            ChartTimeframes.BarMinutes(timeframe),
            previousClose);
}
