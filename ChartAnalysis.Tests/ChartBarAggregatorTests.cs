using ChartAnalysis.Models;
using ChartAnalysis.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class ChartBarAggregatorTests
{
    private static readonly DateTime SessionStart = new(2026, 12, 29, 9, 30, 0);

    private static PriceBar Bar(
        DateTime time,
        double open,
        double high,
        double low,
        double close,
        double volume) =>
        new(time, open, high, low, close, volume);

    private static PriceBar[] BarsAt(DateTime start, int count, int stepMinutes)
    {
        var bars = new PriceBar[count];
        for (var i = 0; i < count; i++)
        {
            bars[i] = new PriceBar(
                start.AddMinutes(i * stepMinutes),
                100 + i,
                101 + i,
                99 + i,
                100.5 + i,
                10);
        }

        return bars;
    }

    [TestMethod]
    public void DetectBarMinutes_OneMinuteBars_ReturnsOne()
    {
        var bars = new[]
        {
            Bar(new DateTime(2026, 12, 29, 9, 30, 0), 100, 101, 99, 100, 10),
            Bar(new DateTime(2026, 12, 29, 9, 31, 0), 100, 101, 99, 100, 10),
            Bar(new DateTime(2026, 12, 29, 9, 32, 0), 100, 101, 99, 100, 10),
            Bar(new DateTime(2026, 12, 29, 13, 0, 0), 100, 101, 99, 100, 10),
            Bar(new DateTime(2026, 12, 29, 13, 1, 0), 100, 101, 99, 100, 10),
        };

        Assert.AreEqual(1, ChartBarAggregator.DetectBarMinutes(bars));
    }

    [TestMethod]
    public void DetectBarMinutes_FiveMinuteBars_ReturnsFive()
    {
        var bars = BarsAt(SessionStart, 3, 5);

        Assert.AreEqual(5, ChartBarAggregator.DetectBarMinutes(bars));
    }

    [TestMethod]
    public void DetectBarMinutes_FifteenMinuteBars_ReturnsFifteen()
    {
        var bars = BarsAt(SessionStart, 3, 15);

        Assert.AreEqual(15, ChartBarAggregator.DetectBarMinutes(bars));
    }

    [TestMethod]
    public void DetectBarMinutes_DailyBars_ReturnsNull()
    {
        var bars = new[]
        {
            Bar(new DateTime(2026, 12, 29, 10, 0, 0), 100, 101, 99, 100, 10),
            Bar(new DateTime(2026, 12, 30, 10, 0, 0), 100, 101, 99, 100, 10),
        };

        Assert.IsNull(ChartBarAggregator.DetectBarMinutes(bars));
    }

    [TestMethod]
    public void DetectBarMinutes_SingleBar_ReturnsNull()
    {
        var bars = new[]
        {
            Bar(SessionStart, 100, 101, 99, 100, 10),
        };

        Assert.IsNull(ChartBarAggregator.DetectBarMinutes(bars));
        Assert.IsNull(ChartBarAggregator.DetectBarMinutes(null));
    }

    [TestMethod]
    public void AggregateToMinutes_OneMinuteToFiveMinute_BuildsOhlcv()
    {
        var bars = new[]
        {
            Bar(new DateTime(2026, 12, 29, 9, 30, 0), 100, 102, 99, 101, 10),
            Bar(new DateTime(2026, 12, 29, 9, 31, 0), 101, 103, 100, 102, 20),
            Bar(new DateTime(2026, 12, 29, 9, 32, 0), 102, 104, 98, 103, 30),
            Bar(new DateTime(2026, 12, 29, 9, 33, 0), 103, 105, 101, 104, 40),
            Bar(new DateTime(2026, 12, 29, 9, 34, 0), 104, 106, 102, 105, 50),
        };

        var result = ChartBarAggregator.AggregateToMinutes(bars, 5);

        Assert.IsNotNull(result);
        Assert.AreEqual(1, result!.Count);
        Assert.AreEqual(new DateTime(2026, 12, 29, 9, 30, 0), result[0].Time);
        Assert.AreEqual(100, result[0].Open);
        Assert.AreEqual(106, result[0].High);
        Assert.AreEqual(98, result[0].Low);
        Assert.AreEqual(105, result[0].Close);
        Assert.AreEqual(150, result[0].Volume);
    }

    [TestMethod]
    public void AggregateToMinutes_OneMinuteToTenMinute_BuildsTwoBuckets()
    {
        var bars = BarsAt(SessionStart, 20, 1);

        var result = ChartBarAggregator.AggregateToMinutes(bars, 10);

        Assert.IsNotNull(result);
        Assert.AreEqual(2, result!.Count);
        Assert.AreEqual(new DateTime(2026, 12, 29, 9, 30, 0), result[0].Time);
        Assert.AreEqual(100, result[0].Open);
        Assert.AreEqual(110, result[0].High);
        Assert.AreEqual(99, result[0].Low);
        Assert.AreEqual(109.5, result[0].Close);
        Assert.AreEqual(100, result[0].Volume);
        Assert.AreEqual(new DateTime(2026, 12, 29, 9, 40, 0), result[1].Time);
        Assert.AreEqual(110, result[1].Open);
        Assert.AreEqual(120, result[1].High);
        Assert.AreEqual(109, result[1].Low);
        Assert.AreEqual(119.5, result[1].Close);
        Assert.AreEqual(100, result[1].Volume);
    }

    [TestMethod]
    public void AggregateToMinutes_FiveMinuteToFifteenMinute_BuildsOhlcv()
    {
        var bars = new[]
        {
            Bar(new DateTime(2026, 12, 29, 9, 30, 0), 100, 102, 99, 101, 10),
            Bar(new DateTime(2026, 12, 29, 9, 35, 0), 101, 104, 100, 103, 20),
            Bar(new DateTime(2026, 12, 29, 9, 40, 0), 103, 105, 102, 104, 30),
        };

        var result = ChartBarAggregator.AggregateToMinutes(bars, 15);

        Assert.IsNotNull(result);
        Assert.AreEqual(1, result!.Count);
        Assert.AreEqual(new DateTime(2026, 12, 29, 9, 30, 0), result[0].Time);
        Assert.AreEqual(100, result[0].Open);
        Assert.AreEqual(105, result[0].High);
        Assert.AreEqual(99, result[0].Low);
        Assert.AreEqual(104, result[0].Close);
        Assert.AreEqual(60, result[0].Volume);
    }

    [TestMethod]
    public void AggregateToMinutes_OneMinuteToFifteenMinute_BuildsOhlcv()
    {
        var bars = BarsAt(SessionStart, 15, 1);

        var result = ChartBarAggregator.AggregateToMinutes(bars, 15);

        Assert.IsNotNull(result);
        Assert.AreEqual(1, result!.Count);
        Assert.AreEqual(new DateTime(2026, 12, 29, 9, 30, 0), result[0].Time);
        Assert.AreEqual(100, result[0].Open);
        Assert.AreEqual(115, result[0].High);
        Assert.AreEqual(99, result[0].Low);
        Assert.AreEqual(114.5, result[0].Close);
        Assert.AreEqual(150, result[0].Volume);
    }

    [TestMethod]
    public void AggregateToMinutes_DoesNotMergeAcrossDays()
    {
        var bars = new[]
        {
            Bar(new DateTime(2026, 12, 29, 9, 30, 0), 100, 101, 99, 100, 10),
            Bar(new DateTime(2026, 12, 29, 9, 31, 0), 100, 101, 99, 100, 20),
            Bar(new DateTime(2026, 12, 29, 9, 32, 0), 100, 101, 99, 100, 30),
            Bar(new DateTime(2026, 12, 30, 9, 30, 0), 100, 101, 99, 100, 40),
            Bar(new DateTime(2026, 12, 30, 9, 31, 0), 100, 101, 99, 100, 50),
        };

        var result = ChartBarAggregator.AggregateToMinutes(bars, 5);

        Assert.IsNotNull(result);
        Assert.AreEqual(2, result!.Count);
        Assert.AreEqual(new DateTime(2026, 12, 29, 9, 30, 0), result[0].Time);
        Assert.AreEqual(60, result[0].Volume);
        Assert.AreEqual(new DateTime(2026, 12, 30, 9, 30, 0), result[1].Time);
        Assert.AreEqual(90, result[1].Volume);
    }

    [TestMethod]
    public void AggregateToMinutes_ReturnsNull_WhenBaseIsCoarserThanTarget()
    {
        var bars = BarsAt(SessionStart, 3, 15);

        Assert.IsNull(ChartBarAggregator.AggregateToMinutes(bars, 5));
    }

    [TestMethod]
    public void AggregateToMinutes_ReturnsSameBars_WhenTargetEqualsBase()
    {
        var bars = BarsAt(SessionStart, 3, 5);

        var result = ChartBarAggregator.AggregateToMinutes(bars, 5);

        Assert.AreSame(bars, result);
    }

    [TestMethod]
    public void AggregateToMinutes_ReturnsNull_WhenTargetIsNotSupported()
    {
        var bars = BarsAt(SessionStart, 3, 5);

        Assert.IsNull(ChartBarAggregator.AggregateToMinutes(bars, 60));
    }

    [TestMethod]
    public void NormalizeToBarMinutes_DailyBarsForIntraday_ReturnsNull()
    {
        var bars = new[]
        {
            Bar(new DateTime(2026, 12, 29, 10, 0, 0), 100, 101, 99, 100, 10),
            Bar(new DateTime(2026, 12, 30, 10, 0, 0), 100, 101, 99, 100, 10),
        };

        Assert.IsNull(ChartBarAggregator.NormalizeToBarMinutes(bars, 5));
    }

    [TestMethod]
    public void NormalizeToBarMinutes_FiveMinuteBarsForFiveMinutes_ReturnsSameReference()
    {
        var bars = BarsAt(SessionStart, 3, 5);

        var result = ChartBarAggregator.NormalizeToBarMinutes(bars, 5);

        Assert.AreSame(bars, result);
    }
}
