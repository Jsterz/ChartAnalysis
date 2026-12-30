using ChartAnalysis.Models;
using ChartAnalysis.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class ChartDataServiceIncrementalTests
{
    private static PriceBar Bar(int day, double close) =>
        new(new DateTime(2026, 12, 1, 10, 0, 0).AddDays(day - 1), close - 1, close + 1, close - 2, close, 100);

    private static ChartSeries Series(
        string symbol,
        ChartTimeframe timeframe,
        string source,
        int barCount,
        double? previousClose = null)
    {
        var bars = Enumerable.Range(1, barCount).Select(day => Bar(day, 100 + day)).ToList();
        return new ChartSeries(
            symbol,
            symbol,
            timeframe,
            bars,
            source,
            new DateTime(2026, 12, 29, 0, 0, 0, DateTimeKind.Utc),
            isIntraday: ChartTimeframes.IsIntraday(timeframe),
            barMinutes: ChartTimeframes.BarMinutes(timeframe),
            previousClose: previousClose);
    }

    [TestMethod]
    public void CanUpdateIncrementally_ForceFullRefresh_ReturnsFalse()
    {
        var symbol = ChartSymbolResolver.Resolve("hk00700");
        var known = Series(symbol.Key, ChartTimeframe.OneYear, "Yahoo Finance", 2);

        Assert.IsFalse(ChartDataService.CanUpdateIncrementally(
            known,
            symbol,
            ChartTimeframe.OneYear,
            forceFullRefresh: true));
    }

    [TestMethod]
    public void CanUpdateIncrementally_NullKnown_ReturnsFalse()
    {
        var symbol = ChartSymbolResolver.Resolve("hk00700");

        Assert.IsFalse(ChartDataService.CanUpdateIncrementally(
            null,
            symbol,
            ChartTimeframe.OneYear,
            forceFullRefresh: false));
    }

    [TestMethod]
    public void CanUpdateIncrementally_SymbolKeyMismatch_ReturnsFalse()
    {
        var symbol = ChartSymbolResolver.Resolve("hk00700");
        var known = Series("hkHSI", ChartTimeframe.OneYear, "Yahoo Finance", 2);

        Assert.IsFalse(ChartDataService.CanUpdateIncrementally(
            known,
            symbol,
            ChartTimeframe.OneYear,
            forceFullRefresh: false));
    }

    [TestMethod]
    public void CanUpdateIncrementally_TimeframeMismatch_ReturnsFalse()
    {
        var symbol = ChartSymbolResolver.Resolve("hk00700");
        var known = Series(symbol.Key, ChartTimeframe.SixMonths, "Yahoo Finance", 2);

        Assert.IsFalse(ChartDataService.CanUpdateIncrementally(
            known,
            symbol,
            ChartTimeframe.OneYear,
            forceFullRefresh: false));
    }

    [TestMethod]
    public void CanUpdateIncrementally_FewerThanTwoKnownBars_ReturnsFalse()
    {
        var symbol = ChartSymbolResolver.Resolve("hk00700");

        Assert.IsFalse(ChartDataService.CanUpdateIncrementally(
            Series(symbol.Key, ChartTimeframe.OneYear, "Yahoo Finance", 0),
            symbol,
            ChartTimeframe.OneYear,
            forceFullRefresh: false));
        Assert.IsFalse(ChartDataService.CanUpdateIncrementally(
            Series(symbol.Key, ChartTimeframe.OneYear, "Yahoo Finance", 1),
            symbol,
            ChartTimeframe.OneYear,
            forceFullRefresh: false));
    }

    [TestMethod]
    public void CanUpdateIncrementally_BlankSource_ReturnsFalse()
    {
        var symbol = ChartSymbolResolver.Resolve("hk00700");

        Assert.IsFalse(ChartDataService.CanUpdateIncrementally(
            Series(symbol.Key, ChartTimeframe.OneYear, "", 2),
            symbol,
            ChartTimeframe.OneYear,
            forceFullRefresh: false));
        Assert.IsFalse(ChartDataService.CanUpdateIncrementally(
            Series(symbol.Key, ChartTimeframe.OneYear, "   ", 2),
            symbol,
            ChartTimeframe.OneYear,
            forceFullRefresh: false));
    }

    [TestMethod]
    public void CanUpdateIncrementally_SourceUnavailableForSymbolOrTimeframe_ReturnsFalse()
    {
        var stock = ChartSymbolResolver.Resolve("hk00700");
        var hsi = ChartSymbolResolver.Resolve("hkHSI");
        var noProviders = new ChartSymbol("usTEST", "Test", "", "", "", "");

        // Stooq has no intraday support even when the symbol has a Stooq mapping.
        Assert.IsFalse(ChartDataService.CanUpdateIncrementally(
            Series(stock.Key, ChartTimeframe.OneDay, "Stooq", 2),
            stock,
            ChartTimeframe.OneDay,
            forceFullRefresh: false));
        // Index symbols have no Stooq mapping.
        Assert.IsFalse(ChartDataService.CanUpdateIncrementally(
            Series(hsi.Key, ChartTimeframe.OneYear, "Stooq", 2),
            hsi,
            ChartTimeframe.OneYear,
            forceFullRefresh: false));
        // A symbol with blank provider mappings cannot refresh from any source.
        Assert.IsFalse(ChartDataService.CanUpdateIncrementally(
            Series(noProviders.Key, ChartTimeframe.OneYear, "Yahoo Finance", 2),
            noProviders,
            ChartTimeframe.OneYear,
            forceFullRefresh: false));
        Assert.IsFalse(ChartDataService.CanUpdateIncrementally(
            Series(noProviders.Key, ChartTimeframe.OneYear, "Tencent", 2),
            noProviders,
            ChartTimeframe.OneYear,
            forceFullRefresh: false));
        Assert.IsFalse(ChartDataService.CanUpdateIncrementally(
            Series(noProviders.Key, ChartTimeframe.OneYear, "Eastmoney", 2),
            noProviders,
            ChartTimeframe.OneYear,
            forceFullRefresh: false));
        // Eastmoney only serves the intraday 5min/15min and hourly 60min timeframes.
        Assert.IsFalse(ChartDataService.CanUpdateIncrementally(
            Series(stock.Key, ChartTimeframe.OneYear, "Eastmoney", 2),
            stock,
            ChartTimeframe.OneYear,
            forceFullRefresh: false));
        Assert.IsFalse(ChartDataService.CanUpdateIncrementally(
            Series(stock.Key, ChartTimeframe.ThreeMonths, "Eastmoney", 2),
            stock,
            ChartTimeframe.ThreeMonths,
            forceFullRefresh: false));
        // Unknown source names are never incrementally refreshable.
        Assert.IsFalse(ChartDataService.CanUpdateIncrementally(
            Series(stock.Key, ChartTimeframe.OneYear, "Unknown", 2),
            stock,
            ChartTimeframe.OneYear,
            forceFullRefresh: false));
    }

    [TestMethod]
    public void CanUpdateIncrementally_MatchingKnownSeries_ReturnsTrue()
    {
        var stock = ChartSymbolResolver.Resolve("hk00700");
        var hsi = ChartSymbolResolver.Resolve("hkHSI");

        Assert.IsTrue(ChartDataService.CanUpdateIncrementally(
            Series(stock.Key, ChartTimeframe.OneYear, "Yahoo Finance", 2),
            stock,
            ChartTimeframe.OneYear,
            forceFullRefresh: false));
        Assert.IsTrue(ChartDataService.CanUpdateIncrementally(
            Series(hsi.Key, ChartTimeframe.OneDay, "Tencent", 2),
            hsi,
            ChartTimeframe.OneDay,
            forceFullRefresh: false));
        Assert.IsTrue(ChartDataService.CanUpdateIncrementally(
            Series(stock.Key, ChartTimeframe.OneMonth, "Eastmoney", 2),
            stock,
            ChartTimeframe.OneMonth,
            forceFullRefresh: false));
        Assert.IsTrue(ChartDataService.CanUpdateIncrementally(
            Series(stock.Key, ChartTimeframe.FiveDays, "Eastmoney", 2),
            stock,
            ChartTimeframe.FiveDays,
            forceFullRefresh: false));
        Assert.IsTrue(ChartDataService.CanUpdateIncrementally(
            Series(stock.Key, ChartTimeframe.OneYear, "Stooq", 2),
            stock,
            ChartTimeframe.OneYear,
            forceFullRefresh: false));
    }

    [TestMethod]
    public async Task GetSeriesUpdateAsync_NotIncremental_FallsBackToFullFailover()
    {
        // No provider mappings: the full failover has no candidates and returns null
        // without touching the network, proving the non-incremental path never issues a
        // delta request from the known series' source.
        var symbol = new ChartSymbol("usTEST", "Test", "", "", "", "");
        var service = new ChartDataService();
        var known = Series(symbol.Key, ChartTimeframe.OneYear, "Yahoo Finance", 2);

        Assert.IsNull(await service.GetSeriesUpdateAsync(symbol, ChartTimeframe.OneYear, known: null));
        Assert.IsNull(await service.GetSeriesUpdateAsync(symbol, ChartTimeframe.OneYear, known));
        Assert.IsNull(await service.GetSeriesUpdateAsync(
            symbol,
            ChartTimeframe.OneYear,
            known,
            forceFullRefresh: true));

        // Blank symbol keys short-circuit to null as well.
        var blank = ChartSymbolResolver.Resolve("");
        Assert.IsNull(await service.GetSeriesUpdateAsync(blank, ChartTimeframe.OneYear, known));
    }

    [TestMethod]
    public void BuildEastmoneyKlineUrl_LmtOverride_ReplacesPerTimeframeLmt()
    {
        var hsi = ChartSymbolResolver.Resolve("hkHSI");

        Assert.AreEqual(
            "https://push2his.eastmoney.com/api/qt/stock/kline/get?secid=100.HSI&klt=5&fqt=0&lmt=12&end=20500101&fields1=f1,f2,f3,f4,f5,f6&fields2=f51,f52,f53,f54,f55,f56,f57,f58",
            ChartDataService.BuildEastmoneyKlineUrl(hsi, ChartTimeframe.OneDay, 12));
        Assert.AreEqual(
            "https://push2his.eastmoney.com/api/qt/stock/kline/get?secid=100.HSI&klt=15&fqt=0&lmt=7&end=20500101&fields1=f1,f2,f3,f4,f5,f6&fields2=f51,f52,f53,f54,f55,f56,f57,f58",
            ChartDataService.BuildEastmoneyKlineUrl(hsi, ChartTimeframe.FiveDays, 7));
    }

    [TestMethod]
    public void BuildEastmoneyKlineUrl_NonPositiveOverride_KeepsExistingFullUrl()
    {
        var hsi = ChartSymbolResolver.Resolve("hkHSI");

        Assert.AreEqual(
            "https://push2his.eastmoney.com/api/qt/stock/kline/get?secid=100.HSI&klt=5&fqt=0&lmt=100&end=20500101&fields1=f1,f2,f3,f4,f5,f6&fields2=f51,f52,f53,f54,f55,f56,f57,f58",
            ChartDataService.BuildEastmoneyKlineUrl(hsi, ChartTimeframe.OneDay));
        Assert.AreEqual(
            ChartDataService.BuildEastmoneyKlineUrl(hsi, ChartTimeframe.OneDay),
            ChartDataService.BuildEastmoneyKlineUrl(hsi, ChartTimeframe.OneDay, 0));
        Assert.AreEqual(
            ChartDataService.BuildEastmoneyKlineUrl(hsi, ChartTimeframe.OneDay),
            ChartDataService.BuildEastmoneyKlineUrl(hsi, ChartTimeframe.OneDay, -5));
    }

    [TestMethod]
    public void BuildTencentKlineUrl_CountOverride_AppliesToMklineAndFqkline()
    {
        var hsi = ChartSymbolResolver.Resolve("hkHSI");
        var stock = ChartSymbolResolver.Resolve("hk00700");

        Assert.AreEqual(
            "https://ifzq.gtimg.cn/appstock/app/kline/mkline?param=hkHSI,m5,,7",
            ChartDataService.BuildTencentKlineUrl(hsi, ChartTimeframe.OneDay, 7));
        Assert.AreEqual(
            "https://web.ifzq.gtimg.cn/appstock/app/fqkline/get?param=hk00700,day,,,15,qfq",
            ChartDataService.BuildTencentKlineUrl(stock, ChartTimeframe.OneYear, 15));
    }

    [TestMethod]
    public void BuildTencentKlineUrl_NonPositiveOverride_KeepsExistingFullUrl()
    {
        var hsi = ChartSymbolResolver.Resolve("hkHSI");
        var stock = ChartSymbolResolver.Resolve("hk00700");

        Assert.AreEqual(
            "https://ifzq.gtimg.cn/appstock/app/kline/mkline?param=hkHSI,m5,,100",
            ChartDataService.BuildTencentKlineUrl(hsi, ChartTimeframe.OneDay));
        Assert.AreEqual(
            "https://ifzq.gtimg.cn/appstock/app/kline/mkline?param=hkHSI,m5,,100",
            ChartDataService.BuildTencentKlineUrl(hsi, ChartTimeframe.OneDay, 0));
        Assert.AreEqual(
            "https://web.ifzq.gtimg.cn/appstock/app/fqkline/get?param=hk00700,day,,,320,qfq",
            ChartDataService.BuildTencentKlineUrl(stock, ChartTimeframe.OneYear));
        Assert.AreEqual(
            "https://web.ifzq.gtimg.cn/appstock/app/fqkline/get?param=hk00700,day,,,320,qfq",
            ChartDataService.BuildTencentKlineUrl(stock, ChartTimeframe.OneYear, -1));
    }

    [TestMethod]
    public void BuildYahooUrl_WithPeriodRange_UsesUnixSecondsAndNoRange()
    {
        var symbol = ChartSymbolResolver.Resolve("hkHSI");
        var period1 = new DateTime(2026, 1, 5, 1, 0, 0, DateTimeKind.Utc);
        var period2 = new DateTime(2026, 1, 6, 1, 0, 0, DateTimeKind.Utc);

        Assert.AreEqual(
            "https://query1.finance.yahoo.com/v8/finance/chart/%5EHSI?interval=5m&period1=1767574800&period2=1767661200&includePrePost=false",
            ChartDataService.BuildYahooUrl(symbol, ChartTimeframe.OneDay, period1, period2));
    }

    [TestMethod]
    public void BuildYahooUrl_OnlyOnePeriod_KeepsExistingRangeUrl()
    {
        var symbol = ChartSymbolResolver.Resolve("hkHSI");
        var expected =
            "https://query1.finance.yahoo.com/v8/finance/chart/%5EHSI?interval=5m&range=1d&includePrePost=false";

        Assert.AreEqual(expected, ChartDataService.BuildYahooUrl(symbol, ChartTimeframe.OneDay));
        Assert.AreEqual(
            expected,
            ChartDataService.BuildYahooUrl(
                symbol,
                ChartTimeframe.OneDay,
                new DateTime(2026, 1, 5, 1, 0, 0, DateTimeKind.Utc),
                null));
        Assert.AreEqual(
            expected,
            ChartDataService.BuildYahooUrl(
                symbol,
                ChartTimeframe.OneDay,
                null,
                new DateTime(2026, 1, 6, 1, 0, 0, DateTimeKind.Utc)));
    }

    [TestMethod]
    public void BuildStooqUrl_WithDateRange_AppendsD1AndD2()
    {
        var symbol = ChartSymbolResolver.Resolve("hk00700");

        Assert.AreEqual(
            "https://stooq.com/q/d/l/?s=00700.hk&i=d&d1=20260104&d2=20260106",
            ChartDataService.BuildStooqUrl(
                symbol,
                new DateTime(2026, 1, 4),
                new DateTime(2026, 1, 6)));
    }

    [TestMethod]
    public void BuildStooqUrl_WithoutBothDates_KeepsExistingFullUrl()
    {
        var symbol = ChartSymbolResolver.Resolve("hk00700");
        var expected = "https://stooq.com/q/d/l/?s=00700.hk&i=d";

        Assert.AreEqual(expected, ChartDataService.BuildStooqUrl(symbol));
        Assert.AreEqual(
            expected,
            ChartDataService.BuildStooqUrl(symbol, new DateTime(2026, 1, 4), null));
        Assert.AreEqual(
            expected,
            ChartDataService.BuildStooqUrl(symbol, null, new DateTime(2026, 1, 6)));
    }

    [TestMethod]
    public void BuildFullUrls_WithoutOverrides_RemainUnchanged()
    {
        var hsi = ChartSymbolResolver.Resolve("hkHSI");
        var stock = ChartSymbolResolver.Resolve("hk00700");

        Assert.AreEqual(
            "https://query1.finance.yahoo.com/v8/finance/chart/0700.HK?interval=1d&range=1y&includePrePost=false",
            ChartDataService.BuildYahooUrl(stock, ChartTimeframe.OneYear));
        Assert.AreEqual(
            "https://ifzq.gtimg.cn/appstock/app/kline/mkline?param=hkHSI,m5,,100",
            ChartDataService.BuildTencentKlineUrl(hsi, ChartTimeframe.OneDay));
        Assert.AreEqual(
            "https://web.ifzq.gtimg.cn/appstock/app/fqkline/get?param=hk00700,day,,,320,qfq",
            ChartDataService.BuildTencentKlineUrl(stock, ChartTimeframe.OneYear));
        Assert.AreEqual(
            "https://stooq.com/q/d/l/?s=00700.hk&i=d",
            ChartDataService.BuildStooqUrl(stock));
        Assert.AreEqual(
            "https://push2his.eastmoney.com/api/qt/stock/kline/get?secid=100.HSI&klt=60&fqt=0&lmt=120&end=20500101&fields1=f1,f2,f3,f4,f5,f6&fields2=f51,f52,f53,f54,f55,f56,f57,f58",
            ChartDataService.BuildEastmoneyKlineUrl(hsi, ChartTimeframe.OneMonth));
    }
}
