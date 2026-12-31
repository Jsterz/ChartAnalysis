using ChartAnalysis.Models;
using ChartAnalysis.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class ChartMergedSeriesBuilderTests
{
    private static readonly DateTime Day = new(2026, 12, 29);

    // HSI cash sessions: morning 09:30-12:00, afternoon 13:00-16:00.
    private static readonly MarketIndex Hsi = new()
    {
        Id = "hsi",
        Name = "Hang Seng Index",
        ShortName = "HSI",
        TimeZoneId = "China Standard Time",
        TimeZoneAbbreviation = "HKT",
        Sessions = new[]
        {
            new MarketSession(new TimeSpan(9, 30, 0), new TimeSpan(12, 0, 0)),
            new MarketSession(new TimeSpan(13, 0, 0), new TimeSpan(16, 0, 0)),
        },
    };

    private static readonly ChartSymbol Symbol = new(
        "HSI", "Hang Seng Index", "^HSI", "hkHSI", "", "100.HSI");

    private static PriceBar Bar(
        DateTime time,
        double open,
        double high,
        double low,
        double close,
        double volume) => new(time, open, high, low, close, volume);

    private static PriceBar[] OneMinuteBars(DateTime start, int count)
    {
        var bars = new PriceBar[count];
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
    public void BuildBarsForMinutes_FiveOneMinuteBars_AggregatesToOneFiveMinuteBar()
    {
        var start = Day.AddHours(9).AddMinutes(30);
        var realtime = new[]
        {
            Bar(start, 100, 102, 99, 101, 10),
            Bar(start.AddMinutes(1), 101, 103, 100, 102, 20),
            Bar(start.AddMinutes(2), 102, 104, 98, 103, 30),
            Bar(start.AddMinutes(3), 103, 105, 101, 104, 40),
            Bar(start.AddMinutes(4), 104, 106, 102, 105, 50),
        };

        var result = ChartMergedSeriesBuilder.BuildBarsForMinutes(5, Hsi, null, realtime, useRealtime: true);

        Assert.IsNotNull(result);
        Assert.AreEqual(1, result!.Count);
        Assert.AreEqual(new PriceBar(start, 100, 106, 98, 105, 150), result[0]);
    }

    [TestMethod]
    public void BuildBarsForMinutes_TenMinuteTarget_AggregatesTwentyOneMinuteBars()
    {
        var start = Day.AddHours(9).AddMinutes(30);
        var realtime = OneMinuteBars(start, 20);

        var result = ChartMergedSeriesBuilder.BuildBarsForMinutes(10, Hsi, null, realtime, useRealtime: true);

        Assert.IsNotNull(result);
        Assert.AreEqual(2, result!.Count);
        Assert.AreEqual(new PriceBar(start, 100, 110, 99, 109.5, 100), result[0]);
        Assert.AreEqual(new PriceBar(start.AddMinutes(10), 110, 120, 109, 119.5, 100), result[1]);
    }

    [TestMethod]
    public void BuildBarsForMinutes_SixtyMinuteTarget_IncludesPartialLatestBucket()
    {
        var start = Day.AddHours(13);
        var realtime = OneMinuteBars(start, 80);

        var result = ChartMergedSeriesBuilder.BuildBarsForMinutes(60, Hsi, null, realtime, useRealtime: true);

        Assert.IsNotNull(result);
        Assert.AreEqual(2, result!.Count);
        Assert.AreEqual(new PriceBar(start, 100, 160, 99, 159.5, 600), result[0]);
        Assert.AreEqual(new PriceBar(start.AddHours(1), 160, 180, 159, 179.5, 200), result[1]);
    }

    [TestMethod]
    public void BuildBarsForMinutes_DailyHistoryPlusCurrentDayRealtime_UnionsCurrentDayBarRange()
    {
        var day1 = Day.AddDays(-2);
        var day2 = Day.AddDays(-1);
        var history = new[]
        {
            Bar(day1.AddHours(15), 10, 11, 9, 10.5, 1000),
            Bar(day2, 20, 21, 19, 20.5, 2000),
            Bar(Day, 30, 31, 29, 30.5, 3000),
        };
        var realtime = OneMinuteBars(Day.AddHours(9).AddMinutes(30), 5);

        var result = ChartMergedSeriesBuilder.BuildBarsForMinutes(0, Hsi, history, realtime, useRealtime: true);

        Assert.IsNotNull(result);
        Assert.AreEqual(3, result!.Count);
        Assert.AreEqual(new PriceBar(day1, 10, 11, 9, 10.5, 1000), result[0]);
        Assert.AreEqual(new PriceBar(day2, 20, 21, 19, 20.5, 2000), result[1]);
        Assert.AreEqual(new PriceBar(Day, 30, 105, 29, 104.5, 3000), result[2]);
    }

    [TestMethod]
    public void BuildBarsForMinutes_DailyHistoryPlusLiveRealtime_ExtendsHistoryRangeWhenRealtimeIsWider()
    {
        var history = new[]
        {
            Bar(Day.AddDays(-1), 20, 21, 19, 20.5, 2000),
            Bar(Day, 100, 100, 90, 95, 1000),
        };
        var realtime = new[]
        {
            Bar(Day.AddHours(9).AddMinutes(30), 95, 100, 90, 98, 500),
            Bar(Day.AddHours(9).AddMinutes(31), 98, 105, 85, 102, 600),
        };

        var result = ChartMergedSeriesBuilder.BuildBarsForMinutes(0, Hsi, history, realtime, useRealtime: true);

        Assert.IsNotNull(result);
        Assert.AreEqual(2, result!.Count);
        Assert.AreEqual(new PriceBar(Day, 100, 105, 85, 102, 1100), result[1]);
    }

    [TestMethod]
    public void BuildBarsForMinutes_HourlyHistoryPlusCurrentHourRealtime_ReplacesOnlyCurrentHourBucket()
    {
        var previousDay = Day.AddDays(-1);
        var morning = Day.AddHours(9).AddMinutes(30);
        var secondHour = Day.AddHours(10).AddMinutes(30);
        var history = new[]
        {
            Bar(previousDay.AddHours(9).AddMinutes(30), 50, 52, 49, 51, 500),
            Bar(previousDay.AddHours(10).AddMinutes(30), 55, 57, 54, 56, 550),
            Bar(morning, 60, 62, 59, 61, 600),
            Bar(secondHour, 70, 72, 69, 71, 700),
        };
        var realtime = OneMinuteBars(secondHour, 10);

        var result = ChartMergedSeriesBuilder.BuildBarsForMinutes(60, Hsi, history, realtime, useRealtime: true);

        Assert.IsNotNull(result);
        Assert.AreEqual(4, result!.Count);
        Assert.AreEqual(history[0], result[0]);
        Assert.AreEqual(history[1], result[1]);
        Assert.AreEqual(history[2], result[2]);
        Assert.AreEqual(new PriceBar(secondHour, 100, 110, 99, 109.5, 100), result[3]);
    }

    [TestMethod]
    public void BuildBarsForMinutes_ClosedDailyHistoryPlusNextDayRealtime_AddsDailyCandle()
    {
        var nextDay = Day.AddDays(1);
        var history = new[]
        {
            Bar(Day.AddDays(-1), 10, 11, 9, 10.5, 1000),
            Bar(Day, 20, 21, 19, 20.5, 2000),
        };
        var realtime = OneMinuteBars(nextDay.AddHours(9).AddMinutes(30), 5);

        var result = ChartMergedSeriesBuilder.BuildBarsForMinutes(0, Hsi, history, realtime, useRealtime: false);

        Assert.IsNotNull(result);
        Assert.AreEqual(3, result!.Count);
        Assert.AreEqual(new PriceBar(nextDay, 100, 105, 99, 104.5, 50), result[2]);
    }

    [TestMethod]
    public void BuildBarsForMinutes_ClosedHourlyHistoryPlusRealtime_AddsCurrentHourWithVolume()
    {
        var history = new[]
        {
            Bar(Day.AddDays(-1).AddHours(9).AddMinutes(30), 50, 52, 49, 51, 500),
            Bar(Day.AddDays(-1).AddHours(10).AddMinutes(30), 55, 57, 54, 56, 550),
        };
        var start = Day.AddHours(9).AddMinutes(30);
        var realtime = OneMinuteBars(start, 5);

        var result = ChartMergedSeriesBuilder.BuildBarsForMinutes(60, Hsi, history, realtime, useRealtime: false);

        Assert.IsNotNull(result);
        Assert.AreEqual(3, result!.Count);
        Assert.AreEqual(new PriceBar(start, 100, 105, 99, 104.5, 50), result[2]);
    }

    [TestMethod]
    public void BuildBarsForMinutes_UseRealtimeFalse_LeavesHistoryUnchanged()
    {
        var history = new[]
        {
            Bar(Day.AddHours(9).AddMinutes(30), 100, 102, 99, 101, 10),
            Bar(Day.AddHours(9).AddMinutes(35), 101, 103, 100, 102, 20),
        };
        var realtime = OneMinuteBars(Day.AddHours(9).AddMinutes(30), 10);

        var bars = ChartMergedSeriesBuilder.BuildBarsForMinutes(5, Hsi, history, realtime, useRealtime: false);

        Assert.IsNotNull(bars);
        Assert.AreEqual(2, bars!.Count);
        Assert.AreEqual(history[0], bars[0]);
        Assert.AreEqual(history[1], bars[1]);

        var series = ChartMergedSeriesBuilder.Build(
            Symbol,
            ChartTimeframe.OneDay,
            Hsi,
            new ChartSourceBars("Yahoo Finance", history, false),
            new ChartSourceBars("Tencent", realtime, true),
            useRealtime: false,
            Day.AddHours(4));
        Assert.IsNotNull(series);
        Assert.AreEqual("Yahoo Finance", series!.Source);
        Assert.AreEqual(2, series.Bars.Count);
        Assert.AreEqual(history[0], series.Bars[0]);
        Assert.AreEqual(history[1], series.Bars[1]);
    }

    [TestMethod]
    public void BuildBarsForMinutes_MissingHistory_DerivesFromRealtime()
    {
        var start = Day.AddHours(9).AddMinutes(30);
        var realtime = OneMinuteBars(start, 5);

        var fiveMinute = ChartMergedSeriesBuilder.BuildBarsForMinutes(5, Hsi, null, realtime, useRealtime: false);
        Assert.IsNotNull(fiveMinute);
        Assert.AreEqual(1, fiveMinute!.Count);
        Assert.AreEqual(new PriceBar(start, 100, 105, 99, 104.5, 50), fiveMinute[0]);

        var daily = ChartMergedSeriesBuilder.BuildBarsForMinutes(0, Hsi, null, realtime, useRealtime: false);
        Assert.IsNotNull(daily);
        Assert.AreEqual(1, daily!.Count);
        Assert.AreEqual(new PriceBar(Day, 100, 105, 99, 104.5, 50), daily[0]);

        var oneMinute = ChartMergedSeriesBuilder.BuildBarsForMinutes(1, Hsi, null, realtime, useRealtime: true);
        Assert.IsNotNull(oneMinute);
        Assert.AreEqual(realtime.Length, oneMinute!.Count);
        Assert.AreEqual(realtime[0], oneMinute[0]);
        Assert.AreEqual(realtime[^1], oneMinute[^1]);
    }

    [TestMethod]
    public void BuildBarsForMinutes_DailyHistory_SortsDeduplicatesAndNormalizesToMidnight()
    {
        var day1 = Day.AddDays(-2);
        var day2 = Day.AddDays(-1);
        var history = new[]
        {
            Bar(day2.AddHours(10), 20, 21, 19, 20.5, 2000),
            Bar(day1.AddHours(15), 10, 11, 9, 10.5, 1000),
            Bar(day2.AddHours(15), 25, 26, 24, 25.5, 2500),
        };

        var result = ChartMergedSeriesBuilder.BuildBarsForMinutes(0, Hsi, history, null, useRealtime: false);

        Assert.IsNotNull(result);
        Assert.AreEqual(2, result!.Count);
        Assert.AreEqual(new PriceBar(day1, 10, 11, 9, 10.5, 1000), result[0]);
        Assert.AreEqual(new PriceBar(day2, 25, 26, 24, 25.5, 2500), result[1]);
    }

    [TestMethod]
    public void BuildBarsForMinutes_IntradayHistory_SortsDeduplicatesAndDropsBarsOutsideSessions()
    {
        var history = new[]
        {
            Bar(Day.AddHours(9).AddMinutes(35), 101, 103, 100, 102, 20),
            Bar(Day.AddHours(12).AddMinutes(30), 999, 999, 999, 999, 999),
            Bar(Day.AddHours(9).AddMinutes(30), 100, 102, 99, 101, 10),
            Bar(Day.AddHours(9).AddMinutes(35), 111, 113, 110, 112, 30),
        };

        var result = ChartMergedSeriesBuilder.BuildBarsForMinutes(5, Hsi, history, null, useRealtime: false);

        Assert.IsNotNull(result);
        Assert.AreEqual(2, result!.Count);
        Assert.AreEqual(new PriceBar(Day.AddHours(9).AddMinutes(30), 100, 102, 99, 101, 10), result[0]);
        Assert.AreEqual(new PriceBar(Day.AddHours(9).AddMinutes(35), 111, 113, 110, 112, 30), result[1]);
    }

    [TestMethod]
    public void BuildBarsForMinutes_NoMarket_UsesHistoryAsIsAndAggregatesRealtimeByClock()
    {
        var lunchBar = Bar(Day.AddHours(12).AddMinutes(30), 100, 102, 99, 101, 10);
        var history = new[] { lunchBar };

        var unchanged = ChartMergedSeriesBuilder.BuildBarsForMinutes(5, null, history, null, useRealtime: false);
        Assert.IsNotNull(unchanged);
        Assert.AreEqual(1, unchanged!.Count);
        Assert.AreEqual(lunchBar, unchanged[0]);

        var start = Day.AddHours(12).AddMinutes(30);
        var realtime = OneMinuteBars(start, 5);
        var derived = ChartMergedSeriesBuilder.BuildBarsForMinutes(5, null, null, realtime, useRealtime: true);
        Assert.IsNotNull(derived);
        Assert.AreEqual(1, derived!.Count);
        Assert.AreEqual(new PriceBar(start, 100, 105, 99, 104.5, 50), derived[0]);
    }

    [TestMethod]
    public void Build_SetsSourcePreviousCloseAndMetadata()
    {
        var utcNow = new DateTime(2026, 12, 29, 3, 15, 0, DateTimeKind.Utc);
        var dailyHistory = new[]
        {
            Bar(Day.AddDays(-1), 20, 21, 19, 20.5, 2000),
            Bar(Day, 30, 31, 29, 30.5, 3000),
        };
        var realtimeBars = OneMinuteBars(Day.AddHours(9).AddMinutes(30), 5);
        var history = new ChartSourceBars("Yahoo Finance", dailyHistory, false, 123.4);
        var realtime = new ChartSourceBars("Tencent", realtimeBars, true, 999);

        var series = ChartMergedSeriesBuilder.Build(
            Symbol,
            ChartTimeframe.ThreeMonths,
            Hsi,
            history,
            realtime,
            useRealtime: true,
            utcNow);

        Assert.IsNotNull(series);
        Assert.AreEqual("HSI", series!.Symbol);
        Assert.AreEqual("Hang Seng Index", series.DisplayName);
        Assert.AreEqual(ChartTimeframe.ThreeMonths, series.Timeframe);
        Assert.AreEqual("Yahoo Finance + Tencent", series.Source);
        Assert.AreEqual(123.4, series.PreviousClose!.Value, 1e-9);
        Assert.AreEqual(utcNow, series.FetchedAtUtc);
        Assert.IsFalse(series.IsIntraday);
        Assert.AreEqual(0, series.BarMinutes);
        Assert.AreEqual(2, series.Bars.Count);

        var realtimeOnly = ChartMergedSeriesBuilder.Build(
            Symbol,
            ChartTimeframe.OneDay,
            Hsi,
            null,
            realtime,
            useRealtime: false,
            utcNow);
        Assert.IsNotNull(realtimeOnly);
        Assert.AreEqual("Tencent", realtimeOnly!.Source);
        Assert.AreEqual(999d, realtimeOnly.PreviousClose!.Value, 1e-9);
        Assert.IsTrue(realtimeOnly.IsIntraday);
        Assert.AreEqual(5, realtimeOnly.BarMinutes);
        Assert.AreEqual(1, realtimeOnly.Bars.Count);

        var sameNameHistory = new ChartSourceBars("Tencent", dailyHistory, false, 123.4);
        var deduplicated = ChartMergedSeriesBuilder.Build(
            Symbol,
            ChartTimeframe.ThreeMonths,
            Hsi,
            sameNameHistory,
            realtime,
            useRealtime: true,
            utcNow);
        Assert.IsNotNull(deduplicated);
        Assert.AreEqual("Tencent", deduplicated!.Source);
        Assert.AreEqual(123.4, deduplicated.PreviousClose!.Value, 1e-9);

        var noHistoryPreviousClose = new ChartSourceBars("Yahoo Finance", dailyHistory, false);
        var fallbackPreviousClose = ChartMergedSeriesBuilder.Build(
            Symbol,
            ChartTimeframe.ThreeMonths,
            Hsi,
            noHistoryPreviousClose,
            realtime,
            useRealtime: true,
            utcNow);
        Assert.IsNotNull(fallbackPreviousClose);
        Assert.AreEqual(999d, fallbackPreviousClose!.PreviousClose!.Value, 1e-9);

        var historyOnly = ChartMergedSeriesBuilder.Build(
            Symbol,
            ChartTimeframe.ThreeMonths,
            Hsi,
            history,
            null,
            useRealtime: true,
            utcNow);
        Assert.IsNotNull(historyOnly);
        Assert.AreEqual("Yahoo Finance", historyOnly!.Source);
        Assert.AreEqual(123.4, historyOnly.PreviousClose!.Value, 1e-9);
    }

    [TestMethod]
    public void Build_CapsBarsToTencentBarCount_KeepingLatest()
    {
        var dailyBars = new PriceBar[150];
        for (var i = 0; i < 150; i++)
        {
            dailyBars[i] = new PriceBar(
                Day.AddDays(i - 149),
                100 + i,
                101 + i,
                99 + i,
                100.5 + i,
                10);
        }

        var series = ChartMergedSeriesBuilder.Build(
            Symbol,
            ChartTimeframe.ThreeMonths,
            Hsi,
            new ChartSourceBars("Stooq", dailyBars, false),
            null,
            useRealtime: false,
            Day.AddHours(4));

        Assert.IsNotNull(series);
        Assert.AreEqual(ChartTimeframes.TencentBarCount(ChartTimeframe.ThreeMonths), series!.Bars.Count);
        Assert.AreEqual(120, series.Bars.Count);
        Assert.AreEqual(Day.AddDays(-119), series.Bars[0].Time);
        Assert.AreEqual(130, series.Bars[0].Open);
        Assert.AreEqual(Day, series.Bars[^1].Time);
        Assert.AreEqual(100.5 + 149, series.Bars[^1].Close);
    }

    [TestMethod]
    public void Build_Hourly_RealtimeBarsOverOlderBuckets_KeepNativeHistory()
    {
        var previousDay = Day.AddDays(-1);
        var yesterdayMorning = previousDay.AddHours(9).AddMinutes(30);
        var yesterdayAfternoon = previousDay.AddHours(13);
        var morning = Day.AddHours(9).AddMinutes(30);
        var currentHour = Day.AddHours(10).AddMinutes(30);
        var nextHour = Day.AddHours(11).AddMinutes(30);

        var history = new[]
        {
            Bar(yesterdayMorning, 50, 52, 49, 51, 500),
            Bar(previousDay.AddHours(10).AddMinutes(30), 55, 57, 54, 56, 550),
            Bar(previousDay.AddHours(11).AddMinutes(30), 58, 59, 57, 58, 580),
            Bar(yesterdayAfternoon, 60, 62, 59, 61, 600),
            Bar(previousDay.AddHours(14), 63, 65, 62, 64, 640),
            Bar(previousDay.AddHours(15), 66, 67, 65, 66, 660),
            Bar(morning, 70, 72, 69, 71, 700),
            Bar(currentHour, 80, 82, 79, 81, 800),
        };

        // Realtime bars deliberately differ from native history so any overwrite of older
        // hourly buckets is detected.
        var realtime = new List<PriceBar>();
        realtime.AddRange(OneMinuteBars(yesterdayMorning, 150));
        realtime.AddRange(OneMinuteBars(yesterdayAfternoon, 180));
        realtime.AddRange(OneMinuteBars(morning, 60));
        realtime.AddRange(OneMinuteBars(currentHour, 15));
        realtime.AddRange(OneMinuteBars(nextHour, 10));

        var series = ChartMergedSeriesBuilder.Build(
            Symbol,
            ChartTimeframe.OneMonth,
            Hsi,
            new ChartSourceBars("Yahoo Finance", history, false),
            new ChartSourceBars("Tencent", realtime.ToArray(), true),
            useRealtime: true,
            Day.AddHours(4));

        Assert.IsNotNull(series);
        Assert.AreEqual("Yahoo Finance + Tencent", series!.Source);
        Assert.AreEqual(9, series.Bars.Count);
        for (var i = 0; i < 7; i++)
        {
            Assert.AreEqual(history[i], series.Bars[i], $"History bar {i} must stay unchanged");
        }

        Assert.AreEqual(new PriceBar(currentHour, 100, 115, 99, 114.5, 150), series.Bars[7]);
        Assert.AreEqual(new PriceBar(nextHour, 100, 110, 99, 109.5, 100), series.Bars[8]);
    }

    [TestMethod]
    public void Build_Hourly_RealtimeBarsAllOlderThanNewestHistory_KeepsHistoryAndSource()
    {
        var previousDay = Day.AddDays(-1);
        var morning = Day.AddHours(9).AddMinutes(30);
        var newest = Day.AddHours(10).AddMinutes(30);
        var history = new[]
        {
            Bar(previousDay.AddHours(9).AddMinutes(30), 50, 52, 49, 51, 500),
            Bar(previousDay.AddHours(10).AddMinutes(30), 55, 57, 54, 56, 550),
            Bar(morning, 60, 62, 59, 61, 600),
            Bar(newest, 70, 72, 69, 71, 700),
        };
        var realtime = OneMinuteBars(previousDay.AddHours(9).AddMinutes(30), 60);

        var series = ChartMergedSeriesBuilder.Build(
            Symbol,
            ChartTimeframe.OneMonth,
            Hsi,
            new ChartSourceBars("Yahoo Finance", history, false),
            new ChartSourceBars("Tencent", realtime, true),
            useRealtime: true,
            Day.AddHours(4));

        Assert.IsNotNull(series);
        Assert.AreEqual("Yahoo Finance", series!.Source);
        Assert.AreEqual(history.Length, series.Bars.Count);
        for (var i = 0; i < history.Length; i++)
        {
            Assert.AreEqual(history[i], series.Bars[i], $"History bar {i} must stay unchanged");
        }
    }

    [TestMethod]
    public void BuildAndBuildBarsForMinutes_NoBarsRemain_ReturnsNull()
    {
        var utcNow = Day.AddHours(4);
        Assert.IsNull(ChartMergedSeriesBuilder.Build(Symbol, ChartTimeframe.ThreeMonths, Hsi, null, null, true, utcNow));
        Assert.IsNull(ChartMergedSeriesBuilder.BuildBarsForMinutes(5, Hsi, null, null, true));
        Assert.IsNull(ChartMergedSeriesBuilder.BuildBarsForMinutes(
            5,
            Hsi,
            Array.Empty<PriceBar>(),
            Array.Empty<PriceBar>(),
            false));

        var lunch = new[] { Bar(Day.AddHours(12).AddMinutes(30), 1, 1, 1, 1, 1) };
        Assert.IsNull(ChartMergedSeriesBuilder.BuildBarsForMinutes(5, Hsi, lunch, null, false));
        Assert.IsNull(ChartMergedSeriesBuilder.BuildBarsForMinutes(7, Hsi, lunch, null, false));
    }

    [TestMethod]
    public void Build_HourlyRealtimeOverlayInNewestBucket_IsRealtimeFed()
    {
        var morning = Day.AddHours(9).AddMinutes(30);
        var newest = Day.AddHours(10).AddMinutes(30);
        var history = new[]
        {
            Bar(Day.AddDays(-1).AddHours(9).AddMinutes(30), 50, 52, 49, 51, 500),
            Bar(morning, 60, 62, 59, 61, 600),
            Bar(newest, 70, 72, 69, 71, 700),
        };
        var realtime = OneMinuteBars(newest, 10);

        var series = ChartMergedSeriesBuilder.Build(
            Symbol,
            ChartTimeframe.OneMonth,
            Hsi,
            new ChartSourceBars("Yahoo Finance + Tencent 1m→60m", history, false),
            new ChartSourceBars("Tencent", realtime, true),
            useRealtime: true,
            Day.AddHours(4));

        Assert.IsNotNull(series);
        Assert.IsTrue(series!.IsRealtimeFed);
    }

    [TestMethod]
    public void Build_HourlyRealtimeOlderThanNewestHistoryBucket_IsNotRealtimeFed()
    {
        var newest = Day.AddHours(10).AddMinutes(30);
        var history = new[]
        {
            Bar(Day.AddDays(-1).AddHours(9).AddMinutes(30), 50, 52, 49, 51, 500),
            Bar(Day.AddHours(9).AddMinutes(30), 60, 62, 59, 61, 600),
            Bar(newest, 70, 72, 69, 71, 700),
        };
        var realtime = OneMinuteBars(Day.AddDays(-1).AddHours(9).AddMinutes(30), 60);

        var series = ChartMergedSeriesBuilder.Build(
            Symbol,
            ChartTimeframe.OneMonth,
            Hsi,
            new ChartSourceBars("Yahoo Finance + Tencent 1m→60m", history, false),
            new ChartSourceBars("Tencent", realtime, true),
            useRealtime: true,
            Day.AddHours(4));

        Assert.IsNotNull(series);
        Assert.IsFalse(series!.IsRealtimeFed);
    }

    [TestMethod]
    public void Build_DailyHistoryPlusTodayRealtime_IsRealtimeFed()
    {
        var history = new[]
        {
            Bar(Day.AddDays(-2), 10, 11, 9, 10.5, 1000),
            Bar(Day.AddDays(-1), 20, 21, 19, 20.5, 2000),
        };
        var realtime = OneMinuteBars(Day.AddHours(9).AddMinutes(30), 5);

        var series = ChartMergedSeriesBuilder.Build(
            Symbol,
            ChartTimeframe.ThreeMonths,
            Hsi,
            new ChartSourceBars("Yahoo Finance", history, false),
            new ChartSourceBars("Tencent", realtime, true),
            useRealtime: true,
            Day.AddHours(4));

        Assert.IsNotNull(series);
        Assert.IsTrue(series!.IsRealtimeFed);
    }

    [TestMethod]
    public void Build_DailyHistoryPlusRealtimeFromEarlierDayOnly_IsNotRealtimeFed()
    {
        var history = new[]
        {
            Bar(Day.AddDays(-2), 10, 11, 9, 10.5, 1000),
            Bar(Day.AddDays(-1), 20, 21, 19, 20.5, 2000),
        };
        var realtime = OneMinuteBars(Day.AddDays(-2).AddHours(9).AddMinutes(30), 5);

        var series = ChartMergedSeriesBuilder.Build(
            Symbol,
            ChartTimeframe.ThreeMonths,
            Hsi,
            new ChartSourceBars("Yahoo Finance", history, false),
            new ChartSourceBars("Tencent", realtime, true),
            useRealtime: true,
            Day.AddHours(4));

        Assert.IsNotNull(series);
        Assert.IsFalse(series!.IsRealtimeFed);
    }

    [TestMethod]
    public void Build_FiveMinuteNoHistoryRealtimeOnly_IsRealtimeFed()
    {
        var realtime = OneMinuteBars(Day.AddHours(9).AddMinutes(30), 5);

        var series = ChartMergedSeriesBuilder.Build(
            Symbol,
            ChartTimeframe.OneDay,
            Hsi,
            null,
            new ChartSourceBars("Tencent", realtime, true),
            useRealtime: true,
            Day.AddHours(4));

        Assert.IsNotNull(series);
        Assert.IsTrue(series!.IsRealtimeFed);
    }

    [TestMethod]
    public void Build_HistoryOnlyNoRealtime_IsNotRealtimeFed()
    {
        var history = new[]
        {
            Bar(Day.AddDays(-1), 20, 21, 19, 20.5, 2000),
            Bar(Day, 30, 31, 29, 30.5, 3000),
        };

        var series = ChartMergedSeriesBuilder.Build(
            Symbol,
            ChartTimeframe.ThreeMonths,
            Hsi,
            new ChartSourceBars("Yahoo Finance", history, false),
            null,
            useRealtime: true,
            Day.AddHours(4));

        Assert.IsNotNull(series);
        Assert.IsFalse(series!.IsRealtimeFed);
    }

    [TestMethod]
    public void ChartSeries_WithBarsAndWithDisplayName_KeepIsRealtimeFed()
    {
        var bars = new[] { Bar(Day, 10, 11, 9, 10.5, 100) };
        var series = new ChartSeries(
            "HSI", "Hang Seng Index", ChartTimeframe.ThreeMonths, bars, "Yahoo Finance",
            Day.AddHours(4), isIntraday: false, barMinutes: 0, previousClose: 1.0, isRealtimeFed: true);

        Assert.IsTrue(series.WithBars(bars).IsRealtimeFed);
        Assert.IsTrue(series.WithDisplayName("HSI").IsRealtimeFed);
    }
}
