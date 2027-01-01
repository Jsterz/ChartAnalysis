using ChartAnalysis.Models;
using ChartAnalysis.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class ChartFlatBarFilterTests
{
    private static readonly MarketIndex Hsi = IndexCatalog.FindById("hsi")
        ?? throw new System.InvalidOperationException("HSI index is missing from the catalog.");

    private static PriceBar Bar(DateTime time, double price, double high, double low) =>
        new(time, price, high, low, price, 10);

    [TestMethod]
    public void Sanitize_HalfDayHsi_DropsBarsAfterEarlyCloseKeepsMorning()
    {
        var bars = new[]
        {
            Bar(new DateTime(2026, 12, 31, 11, 55, 0), 100, 101, 99),
            Bar(new DateTime(2026, 12, 31, 13, 5, 0), 100, 101, 99),
            Bar(new DateTime(2026, 12, 31, 15, 55, 0), 100, 101, 99),
        };

        var result = ChartFlatBarFilter.Sanitize(bars, Hsi);

        Assert.AreEqual(1, result.Count);
        Assert.AreEqual(new DateTime(2026, 12, 31, 11, 55, 0), result[0].Time);
    }

    [TestMethod]
    public void Sanitize_BarsOutsideAllSessions_AreDropped()
    {
        var bars = new[]
        {
            Bar(new DateTime(2026, 12, 30, 11, 55, 0), 100, 101, 99),
            Bar(new DateTime(2026, 12, 30, 12, 30, 0), 100, 101, 99),
            Bar(new DateTime(2026, 12, 30, 13, 5, 0), 100, 101, 99),
        };

        var result = ChartFlatBarFilter.Sanitize(bars, Hsi);

        Assert.AreEqual(2, result.Count);
        Assert.AreEqual(new DateTime(2026, 12, 30, 11, 55, 0), result[0].Time);
        Assert.AreEqual(new DateTime(2026, 12, 30, 13, 5, 0), result[1].Time);
    }

    [TestMethod]
    public void Sanitize_FlatRunSplitByOutOfSessionGap_IsDropped()
    {
        // Two in-session flat bars, a lunch-gap bar, then two more in-session flat bars at
        // the same close: once the gap bar is dropped this is one run of four flat bars.
        var sameClose = 100.0;
        var bars = new[]
        {
            Bar(new DateTime(2026, 12, 30, 11, 50, 0), sameClose, sameClose, sameClose),
            Bar(new DateTime(2026, 12, 30, 11, 55, 0), sameClose, sameClose, sameClose),
            Bar(new DateTime(2026, 12, 30, 12, 30, 0), sameClose, sameClose, sameClose),
            Bar(new DateTime(2026, 12, 30, 13, 5, 0), sameClose, sameClose, sameClose),
            Bar(new DateTime(2026, 12, 30, 13, 10, 0), sameClose, sameClose, sameClose),
        };

        var result = ChartFlatBarFilter.Sanitize(bars, Hsi);

        Assert.AreEqual(0, result.Count);
    }

    [TestMethod]
    public void Sanitize_TrailingFlatRunOfFour_IsDropped()
    {
        var start = new DateTime(2026, 12, 30, 9, 30, 0);
        var bars = new[]
        {
            Bar(start, 100, 101, 99),
            Bar(start.AddMinutes(5), 100, 100, 100),
            Bar(start.AddMinutes(10), 100, 100, 100),
            Bar(start.AddMinutes(15), 100, 100, 100),
            Bar(start.AddMinutes(20), 100, 100, 100),
        };

        var result = ChartFlatBarFilter.Sanitize(bars, Hsi);

        Assert.AreEqual(1, result.Count);
        Assert.AreEqual(start, result[0].Time);
    }

    [TestMethod]
    public void Sanitize_InteriorFlatRunOfThree_IsDropped()
    {
        var start = new DateTime(2026, 12, 30, 9, 30, 0);
        var bars = new[]
        {
            Bar(start, 100, 101, 99),
            Bar(start.AddMinutes(5), 100, 100, 100),
            Bar(start.AddMinutes(10), 100, 100, 100),
            Bar(start.AddMinutes(15), 100, 100, 100),
            Bar(start.AddMinutes(20), 101, 102, 100),
        };

        var result = ChartFlatBarFilter.Sanitize(bars, Hsi);

        Assert.AreEqual(2, result.Count);
        Assert.AreEqual(start, result[0].Time);
        Assert.AreEqual(start.AddMinutes(20), result[1].Time);
    }

    [TestMethod]
    public void Sanitize_FlatRunOfTwo_IsKept()
    {
        var start = new DateTime(2026, 12, 30, 9, 30, 0);
        var bars = new[]
        {
            Bar(start, 100, 100, 100),
            Bar(start.AddMinutes(5), 100, 100, 100),
        };

        var result = ChartFlatBarFilter.Sanitize(bars, Hsi);

        Assert.AreEqual(2, result.Count);
    }

    [TestMethod]
    public void Sanitize_CleanSeries_ReturnsSameInstance()
    {
        var start = new DateTime(2026, 12, 30, 9, 30, 0);
        var bars = new[]
        {
            Bar(start, 100, 101, 99),
            Bar(start.AddMinutes(5), 101, 102, 100),
        };

        var result = ChartFlatBarFilter.Sanitize(bars, Hsi);

        Assert.AreSame(bars, result);
    }

    [TestMethod]
    public void Sanitize_NullMarket_OnlyRemovesFlatRuns()
    {
        var start = new DateTime(2026, 12, 30, 9, 30, 0);
        var bars = new[]
        {
            Bar(start, 100, 100, 100),
            Bar(start.AddMinutes(5), 100, 100, 100),
            Bar(start.AddMinutes(10), 100, 100, 100),
            Bar(new DateTime(2026, 12, 30, 12, 30, 0), 101, 102, 100),
            Bar(new DateTime(2026, 12, 30, 13, 5, 0), 102, 103, 101),
        };

        var result = ChartFlatBarFilter.Sanitize(bars, market: null);

        // Lunch-time non-flat bars are kept (no session filtering without a market);
        // only the 3-bar flat run is removed.
        Assert.AreEqual(2, result.Count);
        Assert.AreEqual(new DateTime(2026, 12, 30, 12, 30, 0), result[0].Time);
        Assert.AreEqual(new DateTime(2026, 12, 30, 13, 5, 0), result[1].Time);
    }

    [TestMethod]
    public void BuildBarsForMinutes_FiveMinuteHalfDaySeries_HasNoFlatTail()
    {
        var bars = new System.Collections.Generic.List<PriceBar>();
        for (var minute = 0; minute < 150; minute += 5)
        {
            var time = new DateTime(2026, 12, 31, 9, 30, 0).AddMinutes(minute);
            var price = 100 + minute * 0.01;
            bars.Add(new PriceBar(time, price, price + 0.1, price - 0.1, price, 10));
        }

        // Provider after-close bars through the afternoon on a half-day. These are non-flat
        // with distinct closes, so only session filtering can remove them.
        for (var minute = 0; minute < 180; minute += 5)
        {
            var time = new DateTime(2026, 12, 31, 13, 0, 0).AddMinutes(minute);
            var price = 101 + minute * 0.01;
            bars.Add(new PriceBar(time, price, price + 0.1, price - 0.1, price, 10));
        }

        var result = ChartMergedSeriesBuilder.BuildBarsForMinutes(
            5, Hsi, bars, null, useRealtime: true);

        Assert.IsNotNull(result);
        Assert.IsTrue(result!.Count > 0);
        Assert.IsTrue(result[result.Count - 1].Time < new DateTime(2026, 12, 31, 12, 0, 0));

        var consecutiveFlat = 0;
        var runClose = 0.0;
        for (var i = 0; i < result.Count; i++)
        {
            var bar = result[i];
            if (bar.High <= bar.Low
                && (consecutiveFlat == 0 || Math.Abs(bar.Close - runClose) <= 1e-9))
            {
                if (consecutiveFlat == 0) runClose = bar.Close;
                consecutiveFlat++;
            }
            else
            {
                consecutiveFlat = bar.High <= bar.Low ? 1 : 0;
                runClose = bar.Close;
            }

            Assert.IsTrue(consecutiveFlat < 3, "No run of 3+ consecutive flat bars may remain.");
        }
    }
}
