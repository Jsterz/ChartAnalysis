using ChartAnalysis.Models;
using ChartAnalysis.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class ChartSessionAggregatorTests
{
    private static readonly DateTime Day = new(2026, 12, 29);

    // HSI cash sessions: morning 09:30-12:00, afternoon 13:00-16:00.
    private static readonly MarketSession[] HsiSessions =
    {
        new(new TimeSpan(9, 30, 0), new TimeSpan(12, 0, 0)),
        new(new TimeSpan(13, 0, 0), new TimeSpan(16, 0, 0)),
    };

    // Single continuous session for simple bucket tests.
    private static readonly MarketSession[] ContinuousSessions =
    {
        new(new TimeSpan(9, 30, 0), new TimeSpan(16, 0, 0)),
    };

    private static PriceBar Bar(int hour, int minute, double open, double high, double low, double close, double volume) =>
        new(Day.AddHours(hour).AddMinutes(minute), open, high, low, close, volume);

    private static PriceBar[] OneMinuteBars(int startHour, int startMinute, int count)
    {
        var bars = new PriceBar[count];
        var start = Day.AddHours(startHour).AddMinutes(startMinute);
        for (var i = 0; i < count; i++)
        {
            bars[i] = new PriceBar(
                start.AddMinutes(i),
                100 + i,
                101 + i,
                99 + i,
                100.5 + i,
                10);
        }

        return bars;
    }

    [TestMethod]
    public void AggregateToMinutes_OneMinuteToFiveMinute_BuildsOhlcvBuckets()
    {
        var bars = new[]
        {
            Bar(9, 30, 100, 102, 99, 101, 10),
            Bar(9, 31, 101, 103, 100, 102, 20),
            Bar(9, 32, 102, 104, 98, 103, 30),
            Bar(9, 33, 103, 105, 101, 104, 40),
            Bar(9, 34, 104, 106, 102, 105, 50),
            Bar(9, 35, 105, 107, 103, 106, 60),
        };

        var result = ChartSessionAggregator.AggregateToMinutes(bars, ContinuousSessions, 5);

        Assert.AreEqual(2, result.Count);
        Assert.AreEqual(Day.AddHours(9).AddMinutes(30), result[0].Time);
        Assert.AreEqual(100, result[0].Open);
        Assert.AreEqual(106, result[0].High);
        Assert.AreEqual(98, result[0].Low);
        Assert.AreEqual(105, result[0].Close);
        Assert.AreEqual(150, result[0].Volume);
        Assert.AreEqual(Day.AddHours(9).AddMinutes(35), result[1].Time);
        Assert.AreEqual(105, result[1].Open);
        Assert.AreEqual(107, result[1].High);
        Assert.AreEqual(103, result[1].Low);
        Assert.AreEqual(106, result[1].Close);
        Assert.AreEqual(60, result[1].Volume);
    }

    [TestMethod]
    public void AggregateToMinutes_OneMinuteToTenMinute_BuildsTwoBuckets()
    {
        var bars = OneMinuteBars(9, 30, 20);

        var result = ChartSessionAggregator.AggregateToMinutes(bars, ContinuousSessions, 10);

        Assert.AreEqual(2, result.Count);
        Assert.AreEqual(Day.AddHours(9).AddMinutes(30), result[0].Time);
        Assert.AreEqual(100, result[0].Open);
        Assert.AreEqual(110, result[0].High);
        Assert.AreEqual(99, result[0].Low);
        Assert.AreEqual(109.5, result[0].Close);
        Assert.AreEqual(100, result[0].Volume);
        Assert.AreEqual(Day.AddHours(9).AddMinutes(40), result[1].Time);
        Assert.AreEqual(110, result[1].Open);
        Assert.AreEqual(120, result[1].High);
        Assert.AreEqual(109, result[1].Low);
        Assert.AreEqual(119.5, result[1].Close);
        Assert.AreEqual(100, result[1].Volume);
    }

    [TestMethod]
    public void AggregateToMinutes_OneMinuteToFifteenMinute_BuildsOhlcv()
    {
        var bars = OneMinuteBars(9, 30, 15);

        var result = ChartSessionAggregator.AggregateToMinutes(bars, ContinuousSessions, 15);

        Assert.AreEqual(1, result.Count);
        Assert.AreEqual(Day.AddHours(9).AddMinutes(30), result[0].Time);
        Assert.AreEqual(100, result[0].Open);
        Assert.AreEqual(115, result[0].High);
        Assert.AreEqual(99, result[0].Low);
        Assert.AreEqual(114.5, result[0].Close);
        Assert.AreEqual(150, result[0].Volume);
    }

    [TestMethod]
    public void AggregateToMinutes_OneMinuteToSixtyMinute_AnchorsAtSessionOpen()
    {
        // 150 one-minute bars from 09:30 to 11:59: two full 60m buckets and a partial 30-bar tail.
        var bars = OneMinuteBars(9, 30, 150);

        var result = ChartSessionAggregator.AggregateToMinutes(bars, ContinuousSessions, 60);

        Assert.AreEqual(3, result.Count);
        Assert.AreEqual(Day.AddHours(9).AddMinutes(30), result[0].Time);
        Assert.AreEqual(600, result[0].Volume);
        Assert.AreEqual(Day.AddHours(10).AddMinutes(30), result[1].Time);
        Assert.AreEqual(600, result[1].Volume);
        Assert.AreEqual(Day.AddHours(11).AddMinutes(30), result[2].Time);
        Assert.AreEqual(300, result[2].Volume);
    }

    [TestMethod]
    public void AggregateToMinutes_HsiLunchGap_KeepsMorningAndAfternoonBucketsSeparate()
    {
        var bars = new[]
        {
            Bar(11, 58, 100, 101, 99, 100, 10),
            Bar(11, 59, 100, 102, 99, 101, 20),
            Bar(12, 0, 999, 999, 999, 999, 999),   // outside both sessions, dropped
            Bar(12, 30, 999, 999, 999, 999, 999),  // lunch break, dropped
            Bar(13, 0, 110, 112, 109, 111, 30),
            Bar(13, 1, 111, 113, 110, 112, 40),
        };

        var result = ChartSessionAggregator.AggregateToMinutes(bars, HsiSessions, 60);

        Assert.AreEqual(2, result.Count);
        Assert.AreEqual(Day.AddHours(11).AddMinutes(30), result[0].Time);
        Assert.AreEqual(100, result[0].Open);
        Assert.AreEqual(102, result[0].High);
        Assert.AreEqual(99, result[0].Low);
        Assert.AreEqual(101, result[0].Close);
        Assert.AreEqual(30, result[0].Volume);
        Assert.AreEqual(Day.AddHours(13), result[1].Time);
        Assert.AreEqual(110, result[1].Open);
        Assert.AreEqual(113, result[1].High);
        Assert.AreEqual(109, result[1].Low);
        Assert.AreEqual(112, result[1].Close);
        Assert.AreEqual(70, result[1].Volume);
    }

    [TestMethod]
    public void AggregateToMinutes_PartialLastBucket_IsKept()
    {
        var bars = new[]
        {
            Bar(9, 30, 100, 101, 99, 100, 10),
            Bar(9, 31, 100, 102, 99, 101, 20),
            Bar(9, 32, 100, 103, 99, 102, 30),
        };

        var result = ChartSessionAggregator.AggregateToMinutes(bars, ContinuousSessions, 5);

        Assert.AreEqual(1, result.Count);
        Assert.AreEqual(Day.AddHours(9).AddMinutes(30), result[0].Time);
        Assert.AreEqual(100, result[0].Open);
        Assert.AreEqual(103, result[0].High);
        Assert.AreEqual(99, result[0].Low);
        Assert.AreEqual(102, result[0].Close);
        Assert.AreEqual(60, result[0].Volume);
    }

    [TestMethod]
    public void AggregateToMinutes_OneMinuteTarget_StampsMinuteStart()
    {
        var bars = new[]
        {
            new PriceBar(Day.AddHours(9).AddMinutes(30).AddSeconds(45), 100, 101, 99, 100, 10),
            new PriceBar(Day.AddHours(9).AddMinutes(31).AddSeconds(15), 100, 102, 99, 101, 20),
        };

        var result = ChartSessionAggregator.AggregateToMinutes(bars, ContinuousSessions, 1);

        Assert.AreEqual(2, result.Count);
        Assert.AreEqual(Day.AddHours(9).AddMinutes(30), result[0].Time);
        Assert.AreEqual(100, result[0].Open);
        Assert.AreEqual(100, result[0].Close);
        Assert.AreEqual(10, result[0].Volume);
        Assert.AreEqual(Day.AddHours(9).AddMinutes(31), result[1].Time);
        Assert.AreEqual(101, result[1].Close);
        Assert.AreEqual(20, result[1].Volume);
    }

    [TestMethod]
    public void AggregateToMinutes_DropsOutOfSessionBars()
    {
        var bars = new[]
        {
            Bar(9, 0, 1, 1, 1, 1, 1),    // pre-open, dropped
            Bar(9, 30, 100, 101, 99, 100, 10),
            Bar(16, 0, 1, 1, 1, 1, 1),   // at close (exclusive), dropped
            Bar(16, 1, 1, 1, 1, 1, 1),   // after close, dropped
        };

        var result = ChartSessionAggregator.AggregateToMinutes(bars, ContinuousSessions, 5);

        Assert.AreEqual(1, result.Count);
        Assert.AreEqual(100, result[0].Open);
        Assert.AreEqual(10, result[0].Volume);
    }

    [TestMethod]
    public void AggregateToMinutes_InvalidTargets_ReturnEmpty()
    {
        var bars = OneMinuteBars(9, 30, 5);

        foreach (var target in new[] { 0, -1, 2, 7, 20, 45, 120, 240 })
        {
            var result = ChartSessionAggregator.AggregateToMinutes(bars, ContinuousSessions, target);
            Assert.AreEqual(0, result.Count, $"target {target} should be rejected");
        }
    }

    [TestMethod]
    public void AggregateToMinutes_EmptySessionsOrBars_ReturnEmpty()
    {
        var bars = OneMinuteBars(9, 30, 5);

        Assert.AreEqual(0, ChartSessionAggregator.AggregateToMinutes(bars, Array.Empty<MarketSession>(), 5).Count);
        Assert.AreEqual(0, ChartSessionAggregator.AggregateToMinutes(Array.Empty<PriceBar>(), ContinuousSessions, 5).Count);
    }

    [TestMethod]
    public void AggregateToMinutes_DoesNotMutateInputs()
    {
        var bars = new[]
        {
            Bar(9, 30, 100, 101, 99, 100, 10),
            Bar(9, 31, 101, 102, 100, 101, 20),
        };
        var snapshot = bars.ToArray();

        _ = ChartSessionAggregator.AggregateToMinutes(bars, ContinuousSessions, 5);

        CollectionAssert.AreEqual(snapshot, bars);
    }

    [TestMethod]
    public void AggregateToDays_OneMinuteBars_ReturnsDailyBarsAtMidnight()
    {
        var bars = new[]
        {
            Bar(9, 30, 100, 101, 99, 100, 10),
            Bar(9, 31, 100, 105, 98, 104, 20),
            Bar(15, 59, 104, 106, 103, 105, 30),
            Bar(16, 0, 999, 999, 999, 999, 999), // out of session, dropped
            new PriceBar(Day.AddDays(1).AddHours(9).AddMinutes(30), 200, 202, 199, 201, 40),
            new PriceBar(Day.AddDays(1).AddHours(9).AddMinutes(31), 201, 203, 200, 202, 50),
        };

        var result = ChartSessionAggregator.AggregateToDays(bars, ContinuousSessions);

        Assert.AreEqual(2, result.Count);
        Assert.AreEqual(Day, result[0].Time);
        Assert.AreEqual(100, result[0].Open);
        Assert.AreEqual(106, result[0].High);
        Assert.AreEqual(98, result[0].Low);
        Assert.AreEqual(105, result[0].Close);
        Assert.AreEqual(60, result[0].Volume);
        Assert.AreEqual(Day.AddDays(1), result[1].Time);
        Assert.AreEqual(200, result[1].Open);
        Assert.AreEqual(203, result[1].High);
        Assert.AreEqual(199, result[1].Low);
        Assert.AreEqual(202, result[1].Close);
        Assert.AreEqual(90, result[1].Volume);
    }

    [TestMethod]
    public void AggregateToDays_EmptySessions_ReturnsEmpty()
    {
        var bars = new[] { Bar(9, 30, 100, 101, 99, 100, 10) };

        Assert.AreEqual(0, ChartSessionAggregator.AggregateToDays(bars, Array.Empty<MarketSession>()).Count);
    }

    [TestMethod]
    public void MergeOverlay_ReplacesSameTicksAndAppendsRealtimeOnlyTimes()
    {
        var t0 = Day.AddHours(9).AddMinutes(30);
        var t1 = Day.AddHours(9).AddMinutes(31);
        var t2 = Day.AddHours(9).AddMinutes(32);
        var historical = new[]
        {
            new PriceBar(t0, 100, 101, 99, 100, 10),
            new PriceBar(t1, 100, 101, 99, 100, 10),
        };
        var realtime = new[]
        {
            new PriceBar(t1, 105, 106, 104, 105, 25),
            new PriceBar(t2, 106, 107, 105, 106, 15),
        };

        var result = ChartSessionAggregator.MergeOverlay(historical, realtime);

        Assert.AreEqual(3, result.Count);
        Assert.AreEqual(t0, result[0].Time);
        Assert.AreEqual(100, result[0].Close);
        Assert.AreEqual(t1, result[1].Time);
        Assert.AreEqual(105, result[1].Open);
        Assert.AreEqual(25, result[1].Volume);
        Assert.AreEqual(t2, result[2].Time);
        Assert.AreEqual(106, result[2].Close);
    }

    [TestMethod]
    public void MergeOverlay_OrdersByTimeAndHandlesEmptyInputs()
    {
        var t0 = Day.AddHours(9).AddMinutes(30);
        var t1 = Day.AddHours(9).AddMinutes(31);
        var t2 = Day.AddHours(9).AddMinutes(32);

        var unordered = new[]
        {
            new PriceBar(t2, 100, 101, 99, 100, 10),
            new PriceBar(t0, 100, 101, 99, 100, 10),
        };
        var merged = ChartSessionAggregator.MergeOverlay(unordered, Array.Empty<PriceBar>());
        Assert.AreEqual(2, merged.Count);
        Assert.AreEqual(t0, merged[0].Time);
        Assert.AreEqual(t2, merged[1].Time);

        var realtimeOnly = ChartSessionAggregator.MergeOverlay(
            Array.Empty<PriceBar>(),
            new[] { new PriceBar(t1, 101, 102, 100, 101, 5) });
        Assert.AreEqual(1, realtimeOnly.Count);
        Assert.AreEqual(t1, realtimeOnly[0].Time);

        Assert.AreEqual(
            0,
            ChartSessionAggregator.MergeOverlay(Array.Empty<PriceBar>(), Array.Empty<PriceBar>()).Count);
    }

    [TestMethod]
    public void MergeDailyOverlay_SameDay_KeepsHistoryOpen_UnionsHighLow_TakesRealtimeClose_AndMaxVolume()
    {
        var historical = new[] { new PriceBar(Day, 100, 110, 90, 105, 500) };
        var realtime = new[] { new PriceBar(Day, 101, 108, 95, 107, 700) };

        var result = ChartSessionAggregator.MergeDailyOverlay(historical, realtime);

        Assert.AreEqual(1, result.Count);
        Assert.AreEqual(new PriceBar(Day, 100, 110, 90, 107, 700), result[0]);
    }

    [TestMethod]
    public void MergeDailyOverlay_RealtimeWiderRange_ExtendsHistoryRange()
    {
        var historical = new[] { new PriceBar(Day, 100, 105, 95, 102, 500) };
        var realtime = new[] { new PriceBar(Day, 101, 115, 85, 110, 300) };

        var result = ChartSessionAggregator.MergeDailyOverlay(historical, realtime);

        Assert.AreEqual(1, result.Count);
        Assert.AreEqual(new PriceBar(Day, 100, 115, 85, 110, 500), result[0]);
    }

    [TestMethod]
    public void MergeDailyOverlay_RealtimeOnlyDay_AppendsBarUnchanged()
    {
        var nextDay = Day.AddDays(1);
        var historical = new[] { new PriceBar(Day, 100, 110, 90, 105, 500) };
        var realtime = new[] { new PriceBar(nextDay, 101, 108, 95, 107, 700) };

        var result = ChartSessionAggregator.MergeDailyOverlay(historical, realtime);

        Assert.AreEqual(2, result.Count);
        Assert.AreEqual(new PriceBar(Day, 100, 110, 90, 105, 500), result[0]);
        Assert.AreEqual(new PriceBar(nextDay, 101, 108, 95, 107, 700), result[1]);
    }

    [TestMethod]
    public void MergeDailyOverlay_HistoryOnlyDay_KeepsBarUnchanged()
    {
        var historicalBar = new PriceBar(Day, 100, 110, 90, 105, 500);

        var result = ChartSessionAggregator.MergeDailyOverlay(
            new[] { historicalBar },
            Array.Empty<PriceBar>());

        Assert.AreEqual(1, result.Count);
        Assert.AreEqual(historicalBar, result[0]);
    }

    [TestMethod]
    public void MergeDailyOverlay_NonFiniteValues_AreIgnored()
    {
        var historical = new[] { new PriceBar(Day, 100, 110, 90, 105, 500) };
        var realtime = new[]
        {
            new PriceBar(Day, 101, double.NaN, double.NegativeInfinity, 107, double.PositiveInfinity),
        };

        var result = ChartSessionAggregator.MergeDailyOverlay(historical, realtime);

        Assert.AreEqual(1, result.Count);
        Assert.AreEqual(new PriceBar(Day, 100, 110, 90, 107, 500), result[0]);

        var historicalNonFinite = new[] { new PriceBar(Day, 100, double.NaN, double.PositiveInfinity, 105, double.NaN) };
        var realtimeFinite = new[] { new PriceBar(Day, 101, 112, 88, 107, 700) };

        var result2 = ChartSessionAggregator.MergeDailyOverlay(historicalNonFinite, realtimeFinite);

        Assert.AreEqual(1, result2.Count);
        Assert.AreEqual(new PriceBar(Day, 100, 112, 88, 107, 700), result2[0]);
    }
}
