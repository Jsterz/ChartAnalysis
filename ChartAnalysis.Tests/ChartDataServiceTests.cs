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
        Assert.AreEqual(
            "https://ifzq.gtimg.cn/appstock/app/day/query?code=hkHSI",
            ChartDataService.BuildTencentMinuteUrl(symbol));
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
    public void BuildEastmoneyUrls_IndexIntradayTimeframes_UseExpectedKltAndLmt()
    {
        var symbol = ChartSymbolResolver.Resolve("hkHSI");

        Assert.AreEqual(
            "https://push2his.eastmoney.com/api/qt/stock/kline/get?secid=100.HSI&klt=5&fqt=0&lmt=100&end=20500101&fields1=f1,f2,f3,f4,f5,f6&fields2=f51,f52,f53,f54,f55,f56,f57,f58",
            ChartDataService.BuildEastmoneyKlineUrl(symbol, ChartTimeframe.OneDay));
        Assert.AreEqual(
            "https://push2his.eastmoney.com/api/qt/stock/kline/get?secid=100.HSI&klt=15&fqt=0&lmt=400&end=20500101&fields1=f1,f2,f3,f4,f5,f6&fields2=f51,f52,f53,f54,f55,f56,f57,f58",
            ChartDataService.BuildEastmoneyKlineUrl(symbol, ChartTimeframe.FiveDays));
        Assert.AreEqual(
            "https://push2his.eastmoney.com/api/qt/stock/kline/get?secid=100.HSI&klt=60&fqt=0&lmt=120&end=20500101&fields1=f1,f2,f3,f4,f5,f6&fields2=f51,f52,f53,f54,f55,f56,f57,f58",
            ChartDataService.BuildEastmoneyKlineUrl(symbol, ChartTimeframe.OneMonth));
        Assert.AreEqual(
            "https://push2.eastmoney.com/api/qt/stock/get?secid=100.HSI&fltt=2&fields=f43,f44,f45,f46,f57,f58,f60,f86,f169,f170",
            ChartDataService.BuildEastmoneyQuoteUrl(symbol));
        Assert.AreEqual(
            "",
            ChartDataService.BuildEastmoneyKlineUrl(symbol, ChartTimeframe.OneYear));
    }

    [TestMethod]
    public void BuildEastmoneyUrls_StockAndUnsupportedSymbols_UseExpectedSecidOrBlank()
    {
        var hk = ChartSymbolResolver.Resolve("hk00700");
        var sh = ChartSymbolResolver.Resolve("sh600519");
        var us = ChartSymbolResolver.Resolve("usAAPL");
        var blank = ChartSymbolResolver.Resolve("");

        Assert.IsTrue(ChartDataService.BuildEastmoneyKlineUrl(hk, ChartTimeframe.OneDay)
            .Contains("secid=116.00700&klt=5"));
        Assert.IsTrue(ChartDataService.BuildEastmoneyKlineUrl(sh, ChartTimeframe.OneDay)
            .Contains("secid=1.600519&klt=5"));
        Assert.AreEqual("", ChartDataService.BuildEastmoneyKlineUrl(us, ChartTimeframe.OneDay));
        Assert.AreEqual("", ChartDataService.BuildEastmoneyKlineUrl(blank, ChartTimeframe.OneDay));
        Assert.AreEqual("", ChartDataService.BuildEastmoneyQuoteUrl(us));
        Assert.AreEqual("", ChartDataService.BuildEastmoneyQuoteUrl(blank));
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

    [TestMethod]
    public void BuildSourceOrder_HsiOneDay_UsesEastmoneyTencentOnlyAndStickyOverride()
    {
        var hsi = ChartSymbolResolver.Resolve("hkHSI");

        // The 5min pane keeps the full Eastmoney series and never falls back to the
        // one-session Yahoo 5m response.
        CollectionAssert.AreEqual(
            new[] { "Eastmoney", "Tencent" },
            ChartDataService.BuildSourceOrder(hsi, ChartTimeframe.OneDay, null).ToArray());
        CollectionAssert.AreEqual(
            new[] { "Tencent", "Eastmoney" },
            ChartDataService.BuildSourceOrder(hsi, ChartTimeframe.OneDay, "Tencent").ToArray());
        CollectionAssert.AreEqual(
            new[] { "Eastmoney", "Tencent" },
            ChartDataService.BuildSourceOrder(hsi, ChartTimeframe.OneDay, "Yahoo Finance").ToArray());
    }

    [TestMethod]
    public void BuildSourceOrder_HsiOneDay_MatchesProbeDecisionAndHkStockUnchanged()
    {
        var hsi = ChartSymbolResolver.Resolve("hkHSI");

        // docs/HSI_SOURCE_PROBE.md Decision: Eastmoney is primary for both 5min and 60min HSI.
        CollectionAssert.AreEqual(
            new[] { "Eastmoney", "Tencent" },
            ChartDataService.BuildSourceOrder(hsi, ChartTimeframe.OneDay, null).ToArray());

        var stock = ChartSymbolResolver.Resolve("hk00700");
        CollectionAssert.AreEqual(
            new[] { "Eastmoney", "Tencent" },
            ChartDataService.BuildSourceOrder(stock, ChartTimeframe.OneDay, null).ToArray());
    }

    [TestMethod]
    public void BuildSourceOrder_HsiThreeMonths_DropsStooqWithoutMapping()
    {
        var hsi = ChartSymbolResolver.Resolve("hkHSI");

        // HSI is an index with a blank StooqSymbol, so Stooq is dropped by the blank-symbol rule.
        CollectionAssert.AreEqual(
            new[] { "Yahoo Finance", "Tencent" },
            ChartDataService.BuildSourceOrder(hsi, ChartTimeframe.ThreeMonths, null).ToArray());
    }

    [TestMethod]
    public void BuildSourceOrder_HkStockThreeMonths_UsesYahooTencentStooq()
    {
        var stock = ChartSymbolResolver.Resolve("hk00700");

        CollectionAssert.AreEqual(
            new[] { "Yahoo Finance", "Tencent", "Stooq" },
            ChartDataService.BuildSourceOrder(stock, ChartTimeframe.ThreeMonths, null).ToArray());
    }

    [TestMethod]
    public void BuildSourceOrder_UsStockOneDay_WithoutEastmoneyMapping_DropsStooq()
    {
        var stock = ChartSymbolResolver.Resolve("usAAPL");

        CollectionAssert.AreEqual(
            new[] { "Yahoo Finance", "Tencent" },
            ChartDataService.BuildSourceOrder(stock, ChartTimeframe.OneDay, null).ToArray());
    }

    [TestMethod]
    public void NextStickySource_OnlyStickyCapableSuccessesWithSwapRule()
    {
        Assert.AreEqual("Eastmoney", ChartDataService.NextStickySource(null, 0, "Eastmoney"));
        Assert.AreEqual("Tencent", ChartDataService.NextStickySource("", 0, "Tencent"));
        Assert.AreEqual("Eastmoney", ChartDataService.NextStickySource("Eastmoney", 0, "Eastmoney"));
        Assert.AreEqual("Eastmoney", ChartDataService.NextStickySource("Eastmoney", 1, "Tencent"));
        Assert.AreEqual("Tencent", ChartDataService.NextStickySource("Eastmoney", 2, "Tencent"));
        Assert.AreEqual("Eastmoney", ChartDataService.NextStickySource("Eastmoney", 5, "Yahoo Finance"));
        Assert.IsNull(ChartDataService.NextStickySource(null, 0, "Yahoo Finance"));
        Assert.AreEqual("Tencent", ChartDataService.NextStickySource("Tencent", 0, "Stooq"));
    }

    [TestMethod]
    public void NextFailureCount_OnlyIncrementsWhenAttemptingCurrentStickySource()
    {
        Assert.AreEqual(1, ChartDataService.NextFailureCount("Eastmoney", 0, "Eastmoney"));
        Assert.AreEqual(2, ChartDataService.NextFailureCount("Eastmoney", 1, "Eastmoney"));
        Assert.AreEqual(1, ChartDataService.NextFailureCount("Eastmoney", 1, "Tencent"));
        Assert.AreEqual(0, ChartDataService.NextFailureCount(null, 0, "Eastmoney"));
    }

    [TestMethod]
    public void ShouldRetryCandidate_OnlyRetriesFirstRankedSource()
    {
        Assert.IsTrue(ChartDataService.ShouldRetryCandidate(0));
        Assert.IsFalse(ChartDataService.ShouldRetryCandidate(1));
        Assert.IsFalse(ChartDataService.ShouldRetryCandidate(2));
    }

    [TestMethod]
    public void ShouldRetryCandidate_NegativeIndex_IsNotRetried()
    {
        Assert.IsFalse(ChartDataService.ShouldRetryCandidate(-1));
    }

    [TestMethod]
    public void CanApplyLiveQuote_RequiresMatchingSource()
    {
        var bars = TwoFiveMinuteBars;
        var eastmoneySeries = CreateSeries(ChartTimeframe.OneDay, bars, null, "Eastmoney");
        var tencentSeries = CreateSeries(ChartTimeframe.OneDay, bars, null, "Tencent");
        var yahooSeries = CreateSeries(ChartTimeframe.OneDay, bars, null, "Yahoo Finance");
        var yahooDailySeries = CreateSeries(ChartTimeframe.ThreeMonths, bars, null, "Yahoo Finance");

        Assert.IsTrue(ChartDataService.CanApplyLiveQuote(
            eastmoneySeries, new ChartQuote(19990, 19800, null, "Eastmoney")));
        Assert.IsTrue(ChartDataService.CanApplyLiveQuote(
            tencentSeries, new ChartQuote(19990, 19800, null, "Tencent")));
        Assert.IsFalse(ChartDataService.CanApplyLiveQuote(
            yahooSeries, new ChartQuote(19990, 19800, null, "Eastmoney")));
        Assert.IsTrue(ChartDataService.CanApplyLiveQuote(
            yahooDailySeries, new ChartQuote(19990, 19800, null, "Eastmoney")));
    }

    [TestMethod]
    public void CanApplyLiveQuote_DailyYahooSeries_AcceptsEastmoneyQuote()
    {
        var dailySeries = CreateSeries(ChartTimeframe.ThreeMonths, TwoFiveMinuteBars, null, "Yahoo Finance");

        Assert.IsTrue(ChartDataService.CanApplyLiveQuote(
            dailySeries, new ChartQuote(19990, 19800, null, "Eastmoney")));
    }

    private static ChartSeries CreateSeries(
        ChartTimeframe timeframe,
        IReadOnlyList<PriceBar> bars,
        double? previousClose,
        string source = "Yahoo Finance") =>
        new(
            "hkHSI",
            "Hang Seng Index",
            timeframe,
            bars,
            source,
            new DateTime(2026, 1, 5, 2, 0, 0, DateTimeKind.Utc),
            ChartTimeframes.IsIntraday(timeframe),
            ChartTimeframes.BarMinutes(timeframe),
            previousClose);
}
