using ChartAnalysis.Models;
using ChartAnalysis.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class ChartDomainTests
{
    private static readonly (ChartTimeframe Timeframe, string Label, int BarMinutes, string TencentPeriod, int TencentBars)[] Expected =
    {
        (ChartTimeframe.OneDay, "1D", 5, "m5", 200),
        (ChartTimeframe.FiveDays, "5D", 15, "m15", 400),
        (ChartTimeframe.OneMonth, "1M", 60, "m60", 120),
        (ChartTimeframe.ThreeMonths, "3M", 0, "day", 120),
        (ChartTimeframe.SixMonths, "6M", 0, "day", 160),
        (ChartTimeframe.YearToDate, "YTD", 0, "day", 260),
        (ChartTimeframe.OneYear, "1Y", 0, "day", 320),
        (ChartTimeframe.FiveYears, "5Y", 0, "week", 640),
        (ChartTimeframe.All, "All", 0, "month", 320),
        (ChartTimeframe.OneMinute, "1min", 1, "m1", 1000),
    };

    [TestMethod]
    public void Timeframes_AllIsInEnumOrderAndCoversEveryValue()
    {
        CollectionAssert.AreEqual(Expected.Select(row => row.Timeframe).ToArray(), ChartTimeframes.All.ToArray());
        CollectionAssert.AreEqual(Enum.GetValues<ChartTimeframe>(), ChartTimeframes.All.ToArray());
    }

    [TestMethod]
    public void Timeframes_MappingTablesMatchExpectations()
    {
        foreach (var row in Expected)
        {
            Assert.AreEqual(row.Label, ChartTimeframes.Label(row.Timeframe), $"Label {row.Timeframe}");
            Assert.AreEqual(row.BarMinutes, ChartTimeframes.BarMinutes(row.Timeframe), $"BarMinutes {row.Timeframe}");
            Assert.AreEqual(row.BarMinutes > 0, ChartTimeframes.IsIntraday(row.Timeframe), $"IsIntraday {row.Timeframe}");
            Assert.AreEqual(row.TencentPeriod, ChartTimeframes.TencentPeriod(row.Timeframe), $"TencentPeriod {row.Timeframe}");
            Assert.AreEqual(row.TencentBars, ChartTimeframes.TencentBarCount(row.Timeframe), $"TencentBarCount {row.Timeframe}");
        }
    }

    [TestMethod]
    public void Parse_MatchesLabelsEnumNamesAndFallsBackToOneDay()
    {
        Assert.AreEqual(ChartTimeframe.OneDay, ChartTimeframes.Parse("1D"));
        Assert.AreEqual(ChartTimeframe.YearToDate, ChartTimeframes.Parse("ytd"));
        Assert.AreEqual(ChartTimeframe.OneDay, ChartTimeframes.Parse("not-a-timeframe"));
        Assert.AreEqual(ChartTimeframe.OneDay, ChartTimeframes.Parse(null));
        Assert.AreEqual(ChartTimeframe.OneDay, ChartTimeframes.Parse(""));
        Assert.AreEqual(ChartTimeframe.FiveYears, ChartTimeframes.Parse("FiveYears"));
        Assert.AreEqual(ChartTimeframe.All, ChartTimeframes.Parse("all"));
        Assert.AreEqual(ChartTimeframe.OneMinute, ChartTimeframes.Parse("1min"));
        Assert.AreEqual(ChartTimeframe.OneMonth, ChartTimeframes.Parse("1M"));

        foreach (var row in Expected)
        {
            Assert.AreEqual(row.Timeframe, ChartTimeframes.Parse(row.Label), $"Parse label {row.Label}");
            Assert.AreEqual(row.Timeframe, ChartTimeframes.Parse(row.Timeframe.ToString()), $"Parse name {row.Timeframe}");
        }
    }

    [TestMethod]
    public void OneMinute_IsOneMinuteIntraday_WithM1TencentPeriod()
    {
        Assert.AreEqual(ChartTimeframe.OneMinute, (ChartTimeframe)9);
        Assert.AreEqual(1, ChartTimeframes.BarMinutes(ChartTimeframe.OneMinute));
        Assert.IsTrue(ChartTimeframes.IsIntraday(ChartTimeframe.OneMinute));
        Assert.AreEqual("m1", ChartTimeframes.TencentPeriod(ChartTimeframe.OneMinute));
        Assert.AreEqual(1000, ChartTimeframes.TencentBarCount(ChartTimeframe.OneMinute));
        Assert.AreEqual("1min", ChartTimeframes.Label(ChartTimeframe.OneMinute));
        Assert.AreEqual(0, ChartTimeframes.LoadPriority(ChartTimeframe.OneMinute));
        Assert.IsTrue(ChartTimeframes.ShouldReloadSeriesOnTick(
            ChartTimeframe.OneMinute, true, new DateTime(2026, 12, 30, 11, 59, 0), new DateTime(2026, 12, 30, 12, 0, 0)));
    }

    [TestMethod]
    public void OneMonth_IsHourlyIntraday_WithM60TencentPeriod()
    {
        Assert.AreEqual(60, ChartTimeframes.BarMinutes(ChartTimeframe.OneMonth));
        Assert.IsTrue(ChartTimeframes.IsIntraday(ChartTimeframe.OneMonth));
        Assert.AreEqual("m60", ChartTimeframes.TencentPeriod(ChartTimeframe.OneMonth));
        Assert.AreEqual(120, ChartTimeframes.TencentBarCount(ChartTimeframe.OneMonth));
        Assert.AreEqual("1M", ChartTimeframes.Label(ChartTimeframe.OneMonth));
    }

    [TestMethod]
    public void FiveDays_IsFifteenMinuteIntraday_WithM15TencentPeriod()
    {
        Assert.AreEqual(15, ChartTimeframes.BarMinutes(ChartTimeframe.FiveDays));
        Assert.IsTrue(ChartTimeframes.IsIntraday(ChartTimeframe.FiveDays));
        Assert.AreEqual("m15", ChartTimeframes.TencentPeriod(ChartTimeframe.FiveDays));
        Assert.AreEqual(400, ChartTimeframes.TencentBarCount(ChartTimeframe.FiveDays));
    }

    [TestMethod]
    public void ThreeMonths_IsDaily_WithDayTencentPeriod()
    {
        Assert.AreEqual(0, ChartTimeframes.BarMinutes(ChartTimeframe.ThreeMonths));
        Assert.IsFalse(ChartTimeframes.IsIntraday(ChartTimeframe.ThreeMonths));
        Assert.AreEqual("day", ChartTimeframes.TencentPeriod(ChartTimeframe.ThreeMonths));
        Assert.AreEqual(120, ChartTimeframes.TencentBarCount(ChartTimeframe.ThreeMonths));
    }

    [TestMethod]
    public void IndexCatalog_EveryIndexHasChartSymbols()
    {
        var quoteSymbols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var index in IndexCatalog.All)
        {
            Assert.IsFalse(string.IsNullOrWhiteSpace(index.ChartYahooSymbol), $"{index.Id} ChartYahooSymbol");
            Assert.IsFalse(string.IsNullOrWhiteSpace(index.ChartQuoteSymbol), $"{index.Id} ChartQuoteSymbol");
            Assert.IsTrue(quoteSymbols.Add(index.ChartQuoteSymbol!), $"{index.Id} ChartQuoteSymbol is unique");

            // Every catalog index resolves to its Yahoo symbol, a quote key and an
            // Eastmoney secid so the chart panes and the ★ index row have data.
            var resolved = ChartSymbolResolver.Resolve(index.ChartQuoteSymbol!);
            Assert.AreEqual(index.ChartYahooSymbol, resolved.YahooSymbol, $"{index.Id} Yahoo mapping");
            Assert.AreEqual(index.ChartQuoteSymbol, resolved.TencentSymbol, $"{index.Id} Tencent mapping");
            Assert.IsFalse(string.IsNullOrWhiteSpace(resolved.EastmoneySymbol), $"{index.Id} Eastmoney secid");
            Assert.AreEqual(index.ChartQuoteSymbol, IndexCatalog.CreateIndexRow(index).QuoteSymbol, $"{index.Id} ★ row symbol");

            // Every mapped heavyweight quote symbol follows the two-letter prefix
            // pattern accepted by the quote feed and maps to a Yahoo ticker.
            foreach (var constituent in index.Heavyweights)
            {
                if (string.IsNullOrWhiteSpace(constituent.QuoteSymbol)) continue;
                Assert.IsTrue(
                    constituent.QuoteSymbol.Length >= 3
                    && char.IsLetter(constituent.QuoteSymbol[0])
                    && char.IsLetter(constituent.QuoteSymbol[1]),
                    $"{index.Id} {constituent.Code} quote symbol prefix");
                Assert.IsFalse(
                    string.IsNullOrWhiteSpace(StockQuoteService.ToYahooSymbol(constituent.QuoteSymbol)),
                    $"{index.Id} {constituent.Code} ({constituent.QuoteSymbol}) has no Yahoo mapping");
            }
        }

        Assert.AreEqual("hkHSI", IndexCatalog.FindById("hsi")!.ChartQuoteSymbol);
        Assert.AreEqual("^HSI", IndexCatalog.FindById("hsi")!.ChartYahooSymbol);
        Assert.AreEqual("usDJI", IndexCatalog.FindById("dow")!.ChartQuoteSymbol);
        Assert.AreEqual("frCAC40", IndexCatalog.FindById("cac40")!.ChartQuoteSymbol);
        Assert.AreEqual("inSENSEX", IndexCatalog.FindById("sensex")!.ChartQuoteSymbol);
        Assert.IsFalse(IndexCatalog.FindById("cac40")!.SupportsLiveQuotes);
        Assert.IsFalse(IndexCatalog.FindById("dax")!.SupportsLiveQuotes);
        Assert.IsFalse(IndexCatalog.FindById("asx200")!.SupportsLiveQuotes);
        Assert.IsFalse(IndexCatalog.FindById("sensex")!.SupportsLiveQuotes);
        Assert.IsTrue(IndexCatalog.FindById("dow")!.SupportsLiveQuotes);
        Assert.IsTrue(IndexCatalog.FindById("ftse100")!.SupportsLiveQuotes);
    }

    [TestMethod]
    public void ChartSeries_WithBarsAndWithDisplayNamePreserveOtherFields()
    {
        var fetchedAt = new DateTime(2026, 12, 29, 10, 0, 0, DateTimeKind.Utc);
        var bars = new[]
        {
            new PriceBar(new DateTime(2026, 12, 29, 9, 30, 0), 100, 101, 99, 100.5, 1234),
        };
        var series = new ChartSeries("^HSI", "Hang Seng", ChartTimeframe.OneDay, bars, "Yahoo", fetchedAt, true, 5, 99.5);

        var newBars = new[] { bars[0], new PriceBar(bars[0].Time.AddMinutes(5), 100.5, 102, 100, 101.5, 4321) };
        var rebased = series.WithBars(newBars, 101.0);
        Assert.AreEqual(newBars, rebased.Bars);
        Assert.AreEqual(101.0, rebased.PreviousClose);
        Assert.AreEqual(series.Symbol, rebased.Symbol);
        Assert.AreEqual(series.DisplayName, rebased.DisplayName);
        Assert.AreEqual(series.Timeframe, rebased.Timeframe);
        Assert.AreEqual(series.Source, rebased.Source);
        Assert.AreEqual(fetchedAt, rebased.FetchedAtUtc);
        Assert.AreEqual(series.IsIntraday, rebased.IsIntraday);
        Assert.AreEqual(series.BarMinutes, rebased.BarMinutes);

        var renamed = series.WithDisplayName("HSI");
        Assert.AreEqual("HSI", renamed.DisplayName);
        Assert.AreEqual(series.Symbol, renamed.Symbol);
        Assert.AreEqual(series.Timeframe, renamed.Timeframe);
        Assert.AreSame(bars, renamed.Bars);
        Assert.AreEqual(series.Source, renamed.Source);
        Assert.AreEqual(fetchedAt, renamed.FetchedAtUtc);
        Assert.AreEqual(series.IsIntraday, renamed.IsIntraday);
        Assert.AreEqual(series.BarMinutes, renamed.BarMinutes);
        Assert.AreEqual(series.PreviousClose, renamed.PreviousClose);
    }
}
