using ChartAnalysis.Models;
using ChartAnalysis.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class ChartHourlyStitcherTests
{
    private static readonly DateTime Day = new(2026, 12, 29);

    // HSI cash sessions: morning 09:30-12:00, afternoon 13:00-16:00.
    private static readonly MarketIndex HsiMarket = new()
    {
        Id = "hsi",
        Name = "Hang Seng Index",
        ShortName = "HSI",
        Sessions = new[]
        {
            new MarketSession(new TimeSpan(9, 30, 0), new TimeSpan(12, 0, 0)),
            new MarketSession(new TimeSpan(13, 0, 0), new TimeSpan(16, 0, 0)),
        },
    };

    private static readonly MarketIndex EmptySessionsMarket = new()
    {
        Id = "none",
        Name = "No Sessions",
        ShortName = "NS",
    };

    private static PriceBar Bar(int hour, int minute, double open, double high, double low, double close, double volume) =>
        new(Day.AddHours(hour).AddMinutes(minute), open, high, low, close, volume);

    [TestMethod]
    public void Stitch_MorningFiveMinuteBars_BuildsSessionAnchoredHourlyCandle()
    {
        var bars = new List<PriceBar>();
        for (var i = 0; i < 12; i++)
        {
            var time = Day.AddHours(9).AddMinutes(30 + i * 5);
            bars.Add(new PriceBar(time, 100 + i, 101 + i, 99 + i, 100.5 + i, 10 + i));
        }

        var result = ChartHourlyStitcher.Stitch(bars, HsiMarket);

        Assert.AreEqual(1, result.Count);
        Assert.AreEqual(Day.AddHours(9).AddMinutes(30), result[0].Time);
        Assert.AreEqual(100, result[0].Open);
        Assert.AreEqual(112, result[0].High);
        Assert.AreEqual(99, result[0].Low);
        Assert.AreEqual(111.5, result[0].Close);
        Assert.AreEqual(186, result[0].Volume);
    }

    [TestMethod]
    public void Stitch_TenThirtyToEleven_BuildsNextTenThirtyCandle()
    {
        var bars = new[]
        {
            Bar(10, 30, 120, 122, 119, 121, 5),
            Bar(10, 35, 121, 123, 118, 122, 6),
            Bar(10, 40, 122, 124, 119, 123, 1),
            Bar(10, 55, 123, 125, 120, 124, 7),
            Bar(11, 0, 124, 126, 121, 125, 8),
        };

        var result = ChartHourlyStitcher.Stitch(bars, HsiMarket);

        Assert.AreEqual(1, result.Count);
        Assert.AreEqual(Day.AddHours(10).AddMinutes(30), result[0].Time);
        Assert.AreEqual(120, result[0].Open);
        Assert.AreEqual(126, result[0].High);
        Assert.AreEqual(118, result[0].Low);
        Assert.AreEqual(125, result[0].Close);
        Assert.AreEqual(27, result[0].Volume);
    }

    [TestMethod]
    public void Stitch_LunchBars_DoNotCrossIntoAfternoonSession()
    {
        var bars = new List<PriceBar>();
        for (var i = 0; i < 6; i++)
        {
            bars.Add(Bar(11, 30 + i * 5, 100, 101, 99, 100, 1));
        }

        // Lunch-time bars fall outside every session and must not leak into the afternoon bucket.
        for (var i = 0; i < 12; i++)
        {
            var time = Day.AddHours(12).AddMinutes(i * 5);
            bars.Add(new PriceBar(time, 200, 201, 199, 200, 100));
        }

        for (var i = 0; i < 12; i++)
        {
            bars.Add(Bar(13, i * 5, 300, 301, 299, 300, 2));
        }

        var result = ChartHourlyStitcher.Stitch(bars, HsiMarket);

        Assert.AreEqual(2, result.Count);
        Assert.AreEqual(Day.AddHours(11).AddMinutes(30), result[0].Time);
        Assert.AreEqual(100, result[0].Open);
        Assert.AreEqual(101, result[0].High);
        Assert.AreEqual(99, result[0].Low);
        Assert.AreEqual(100, result[0].Close);
        Assert.AreEqual(6, result[0].Volume);

        Assert.AreEqual(Day.AddHours(13), result[1].Time);
        Assert.AreEqual(300, result[1].Open);
        Assert.AreEqual(301, result[1].High);
        Assert.AreEqual(299, result[1].Low);
        Assert.AreEqual(300, result[1].Close);
        Assert.AreEqual(24, result[1].Volume);
    }

    [TestMethod]
    public void Stitch_EmptySingleOrDuplicateOnlyInputs_ReturnsEmpty()
    {
        var single = new[] { Bar(9, 30, 100, 102, 99, 101, 10) };
        var duplicateOnly = new[]
        {
            Bar(9, 30, 100, 102, 99, 101, 10),
            Bar(9, 30, 100, 102, 99, 101, 10),
        };

        Assert.AreEqual(0, ChartHourlyStitcher.Stitch(Array.Empty<PriceBar>(), HsiMarket).Count);
        Assert.AreEqual(0, ChartHourlyStitcher.Stitch(single, HsiMarket).Count);
        Assert.AreEqual(0, ChartHourlyStitcher.Stitch(single, null).Count);
        Assert.AreEqual(0, ChartHourlyStitcher.Stitch(duplicateOnly, HsiMarket).Count);
        Assert.AreEqual(0, ChartHourlyStitcher.Stitch(null!, HsiMarket).Count);
    }

    [TestMethod]
    public void Stitch_UnsortedDuplicateBars_SortsAndDeduplicatesByTicks()
    {
        var bars = new[]
        {
            Bar(10, 30, 120, 122, 119, 121, 5),
            Bar(9, 30, 100, 102, 99, 101, 10),
            Bar(9, 35, 101, 103, 100, 102, 20),
            Bar(9, 30, 100, 102, 99, 101, 10),
        };

        var result = ChartHourlyStitcher.Stitch(bars, HsiMarket);

        Assert.AreEqual(2, result.Count);
        Assert.AreEqual(Day.AddHours(9).AddMinutes(30), result[0].Time);
        Assert.AreEqual(100, result[0].Open);
        Assert.AreEqual(103, result[0].High);
        Assert.AreEqual(99, result[0].Low);
        Assert.AreEqual(102, result[0].Close);
        Assert.AreEqual(30, result[0].Volume);
        Assert.AreEqual(Day.AddHours(10).AddMinutes(30), result[1].Time);
        Assert.AreEqual(5, result[1].Volume);
    }

    [TestMethod]
    public void SessionBucketStart_WithHsiSessions_AnchorsAtSessionOpen()
    {
        Assert.AreEqual(Day.AddHours(9).AddMinutes(30), ChartHourlyStitcher.SessionBucketStart(Day.AddHours(9).AddMinutes(30), HsiMarket));
        Assert.AreEqual(Day.AddHours(9).AddMinutes(30), ChartHourlyStitcher.SessionBucketStart(Day.AddHours(10).AddMinutes(25), HsiMarket));
        Assert.AreEqual(Day.AddHours(10).AddMinutes(30), ChartHourlyStitcher.SessionBucketStart(Day.AddHours(10).AddMinutes(30), HsiMarket));
        Assert.AreEqual(Day.AddHours(11).AddMinutes(30), ChartHourlyStitcher.SessionBucketStart(Day.AddHours(11).AddMinutes(59), HsiMarket));
        Assert.AreEqual(Day.AddHours(13), ChartHourlyStitcher.SessionBucketStart(Day.AddHours(13).AddMinutes(0), HsiMarket));
        Assert.AreEqual(Day.AddHours(13), ChartHourlyStitcher.SessionBucketStart(Day.AddHours(13).AddMinutes(45), HsiMarket));
        Assert.AreEqual(Day.AddHours(14), ChartHourlyStitcher.SessionBucketStart(Day.AddHours(14).AddMinutes(30), HsiMarket));
        Assert.AreEqual(Day.AddHours(15), ChartHourlyStitcher.SessionBucketStart(Day.AddHours(15).AddMinutes(0), HsiMarket));
        Assert.AreEqual(Day.AddHours(15), ChartHourlyStitcher.SessionBucketStart(Day.AddHours(15).AddMinutes(59), HsiMarket));
        // Lunch gap has no matching session, so it falls back to the clock hour.
        Assert.AreEqual(Day.AddHours(12), ChartHourlyStitcher.SessionBucketStart(Day.AddHours(12).AddMinutes(30), HsiMarket));
    }

    [TestMethod]
    public void SessionBucketStart_WithoutMarketOrSession_FloorsToClockHour()
    {
        Assert.AreEqual(Day.AddHours(9), ChartHourlyStitcher.SessionBucketStart(Day.AddHours(9).AddMinutes(45), null));
        Assert.AreEqual(Day.AddHours(10), ChartHourlyStitcher.SessionBucketStart(Day.AddHours(10).AddMinutes(25), null));
        Assert.AreEqual(Day.AddHours(13), ChartHourlyStitcher.SessionBucketStart(Day.AddHours(13).AddMinutes(55), null));
        Assert.AreEqual(Day.AddHours(10), ChartHourlyStitcher.SessionBucketStart(Day.AddHours(10).AddMinutes(25), EmptySessionsMarket));
    }

    [TestMethod]
    public void Stitch_WithoutSessions_SixtyMinuteBars_PassThroughUnchanged()
    {
        // Non-clock-hour starts: only a true passthrough keeps 09:30/10:30, while a clock-hour
        // fallback would have shifted these to 09:00/10:00.
        var nonClockHourBars = new[]
        {
            Bar(9, 30, 100, 102, 99, 101, 10),
            Bar(10, 30, 101, 103, 100, 102, 20),
        };

        var withNullMarket = ChartHourlyStitcher.Stitch(nonClockHourBars, null);
        var withEmptySessions = ChartHourlyStitcher.Stitch(nonClockHourBars, EmptySessionsMarket);

        Assert.AreEqual(2, withNullMarket.Count);
        Assert.AreEqual(Day.AddHours(9).AddMinutes(30), withNullMarket[0].Time);
        Assert.AreEqual(Day.AddHours(10).AddMinutes(30), withNullMarket[1].Time);
        Assert.AreEqual(100, withNullMarket[0].Open);
        Assert.AreEqual(10, withNullMarket[0].Volume);
        Assert.AreEqual(2, withEmptySessions.Count);
        Assert.AreEqual(Day.AddHours(9).AddMinutes(30), withEmptySessions[0].Time);
        Assert.AreEqual(Day.AddHours(10).AddMinutes(30), withEmptySessions[1].Time);
    }

    [TestMethod]
    public void Stitch_WithoutSessions_FiveMinuteBars_UseClockHourBuckets()
    {
        var bars = new[]
        {
            Bar(9, 30, 100, 102, 99, 101, 10),
            Bar(9, 35, 101, 103, 100, 102, 20),
            Bar(9, 40, 102, 104, 101, 103, -5),
            Bar(9, 45, 103, 105, 102, 104, double.NaN),
            Bar(10, 30, 110, 112, 109, 111, 7),
        };

        var nullMarket = ChartHourlyStitcher.Stitch(bars, null);
        var emptySessions = ChartHourlyStitcher.Stitch(bars, EmptySessionsMarket);

        Assert.AreEqual(2, nullMarket.Count);
        Assert.AreEqual(Day.AddHours(9), nullMarket[0].Time);
        Assert.AreEqual(100, nullMarket[0].Open);
        Assert.AreEqual(105, nullMarket[0].High);
        Assert.AreEqual(99, nullMarket[0].Low);
        Assert.AreEqual(104, nullMarket[0].Close);
        Assert.AreEqual(30, nullMarket[0].Volume);
        Assert.AreEqual(Day.AddHours(10), nullMarket[1].Time);
        Assert.AreEqual(110, nullMarket[1].Open);
        Assert.AreEqual(112, nullMarket[1].High);
        Assert.AreEqual(109, nullMarket[1].Low);
        Assert.AreEqual(111, nullMarket[1].Close);
        Assert.AreEqual(7, nullMarket[1].Volume);

        Assert.AreEqual(2, emptySessions.Count);
        Assert.AreEqual(Day.AddHours(9), emptySessions[0].Time);
        Assert.AreEqual(30, emptySessions[0].Volume);
        Assert.AreEqual(Day.AddHours(10), emptySessions[1].Time);
    }

    [TestMethod]
    public void Stitch_WithoutSessions_DailyOrCoarserBars_ReturnEmpty()
    {
        var daily = new[]
        {
            Bar(0, 0, 100, 102, 99, 101, 10),
            new PriceBar(Day.AddDays(1), 101, 103, 100, 102, 20),
            new PriceBar(Day.AddDays(2), 102, 104, 101, 103, 30),
        };

        // Same-day bars two hours apart: detected base is 120 minutes, coarser than the 60-minute target.
        var twoHourly = new[]
        {
            Bar(9, 0, 100, 102, 99, 101, 10),
            Bar(11, 0, 101, 103, 100, 102, 20),
            Bar(13, 0, 102, 104, 101, 103, 30),
        };

        Assert.AreEqual(0, ChartHourlyStitcher.Stitch(daily, null).Count);
        Assert.AreEqual(0, ChartHourlyStitcher.Stitch(daily, EmptySessionsMarket).Count);
        Assert.AreEqual(0, ChartHourlyStitcher.Stitch(twoHourly, null).Count);
        Assert.AreEqual(0, ChartHourlyStitcher.Stitch(twoHourly, EmptySessionsMarket).Count);
    }

    [TestMethod]
    public void Stitch_WithoutSessions_OneMinuteBars_UseClockHourBuckets()
    {
        var bars = new List<PriceBar>();
        for (var i = 0; i < 90; i++)
        {
            var time = Day.AddHours(9).AddMinutes(30 + i);
            bars.Add(new PriceBar(time, 100 + i, 101 + i, 99 + i, 100.5 + i, 1));
        }

        var result = ChartHourlyStitcher.Stitch(bars, null);

        Assert.AreEqual(2, result.Count);
        Assert.AreEqual(Day.AddHours(9), result[0].Time);
        Assert.AreEqual(100, result[0].Open);
        Assert.AreEqual(130, result[0].High);
        Assert.AreEqual(99, result[0].Low);
        Assert.AreEqual(129.5, result[0].Close);
        Assert.AreEqual(30, result[0].Volume);
        Assert.AreEqual(Day.AddHours(10), result[1].Time);
        Assert.AreEqual(130, result[1].Open);
        Assert.AreEqual(190, result[1].High);
        Assert.AreEqual(129, result[1].Low);
        Assert.AreEqual(189.5, result[1].Close);
        Assert.AreEqual(60, result[1].Volume);
    }
}
