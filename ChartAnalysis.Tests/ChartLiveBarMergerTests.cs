using ChartAnalysis.Models;
using ChartAnalysis.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class ChartLiveBarMergerTests
{
    private static readonly DateTime Day = new(2026, 12, 30);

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

    private static ChartSeries Series(ChartTimeframe timeframe, int barMinutes, params PriceBar[] bars) =>
        new(
            "hkHSI",
            "HSI",
            timeframe,
            bars,
            "Tencent",
            new DateTime(2026, 12, 30, 2, 0, 0, DateTimeKind.Utc),
            isIntraday: barMinutes > 0,
            barMinutes: barMinutes,
            previousClose: 90);

    private static PriceBar Bar(DateTime time, double open, double high, double low, double close, double volume) =>
        new(time, open, high, low, close, volume);

    [TestMethod]
    public void AlignToSharedPrice_DailyNewerDay_AppendsMidnightCandleAndPreservesMetadata()
    {
        var previousDay = Day.AddDays(-1);
        var bars = new[] { Bar(previousDay, 100, 102, 98, 101, 500) };
        var series = Series(ChartTimeframe.ThreeMonths, 0, bars);

        var aligned = ChartLiveBarMerger.AlignToSharedPrice(
            series,
            new ChartSharedPrice(110, 90, Day.AddHours(10), "Tencent"),
            Hsi);

        Assert.AreNotSame(series, aligned);
        Assert.AreEqual(2, aligned.Bars.Count);
        Assert.AreEqual(new PriceBar(Day, 101, 110, 101, 110, 0), aligned.Bars[1]);
        Assert.AreEqual(series.Symbol, aligned.Symbol);
        Assert.AreEqual(series.DisplayName, aligned.DisplayName);
        Assert.AreEqual(series.Timeframe, aligned.Timeframe);
        Assert.AreEqual(series.Source, aligned.Source);
        Assert.AreEqual(series.PreviousClose, aligned.PreviousClose);
        Assert.AreEqual(series.IsIntraday, aligned.IsIntraday);
        Assert.AreEqual(series.BarMinutes, aligned.BarMinutes);
        Assert.AreEqual(1, bars.Length);
        Assert.AreEqual(101, bars[0].Close);
    }

    [TestMethod]
    public void AlignToSharedPrice_DailySameDay_PatchesCloseHighLowPreservingOpenVolume()
    {
        var bars = new[] { Bar(Day, 100, 102, 98, 101, 500) };
        var series = Series(ChartTimeframe.ThreeMonths, 0, bars);

        var aligned = ChartLiveBarMerger.AlignToSharedPrice(
            series,
            new ChartSharedPrice(110, 90, Day.AddHours(10), "Tencent"),
            Hsi);

        Assert.AreNotSame(series, aligned);
        Assert.AreEqual(1, aligned.Bars.Count);
        Assert.AreEqual(new PriceBar(Day, 100, 110, 98, 110, 500), aligned.Bars[0]);
    }

    [TestMethod]
    public void AlignToSharedPrice_HourlyNewHour_AppendsSessionAnchoredBucket()
    {
        var previousHour = Day.AddHours(9).AddMinutes(30);
        var bars = new[] { Bar(previousHour, 100, 102, 99, 101, 500) };
        var series = Series(ChartTimeframe.OneMonth, 60, bars);

        var aligned = ChartLiveBarMerger.AlignToSharedPrice(
            series,
            new ChartSharedPrice(110, 90, Day.AddHours(10).AddMinutes(45), "Tencent"),
            Hsi);

        Assert.AreNotSame(series, aligned);
        Assert.AreEqual(2, aligned.Bars.Count);
        Assert.AreEqual(new PriceBar(Day.AddHours(10).AddMinutes(30), 101, 110, 101, 110, 0), aligned.Bars[1]);
    }

    [TestMethod]
    public void AlignToSharedPrice_HourlySameHour_PatchesBarAndPreservesVolume()
    {
        var hour = Day.AddHours(13);
        var bars = new[] { Bar(hour, 100, 102, 99, 101, 500) };
        var series = Series(ChartTimeframe.OneMonth, 60, bars);

        var aligned = ChartLiveBarMerger.AlignToSharedPrice(
            series,
            new ChartSharedPrice(105, 90, Day.AddHours(13).AddMinutes(20), "Tencent"),
            Hsi);

        Assert.AreNotSame(series, aligned);
        Assert.AreEqual(1, aligned.Bars.Count);
        Assert.AreEqual(new PriceBar(hour, 100, 105, 99, 105, 500), aligned.Bars[0]);
    }

    [TestMethod]
    public void AlignToSharedPrice_HourlyWithoutMarket_UsesClockHour()
    {
        var bars = new[] { Bar(Day.AddHours(9), 100, 102, 99, 101, 500) };
        var series = Series(ChartTimeframe.OneMonth, 60, bars);

        var aligned = ChartLiveBarMerger.AlignToSharedPrice(
            series,
            new ChartSharedPrice(110, 90, Day.AddHours(10).AddMinutes(45), "Tencent"),
            market: null);

        Assert.AreEqual(2, aligned.Bars.Count);
        Assert.AreEqual(new PriceBar(Day.AddHours(10), 101, 110, 101, 110, 0), aligned.Bars[1]);
    }

    [TestMethod]
    public void AlignToSharedPrice_IntradayNewerBar_FloorsToBarMinutes()
    {
        var bars = new[] { Bar(Day.AddHours(9).AddMinutes(30), 100, 102, 99, 101, 500) };
        var series = Series(ChartTimeframe.OneDay, 5, bars);

        var aligned = ChartLiveBarMerger.AlignToSharedPrice(
            series,
            new ChartSharedPrice(110, 90, Day.AddHours(9).AddMinutes(39).AddSeconds(20), "Tencent"),
            Hsi);

        Assert.AreEqual(2, aligned.Bars.Count);
        Assert.AreEqual(new PriceBar(Day.AddHours(9).AddMinutes(35), 101, 110, 101, 110, 0), aligned.Bars[1]);
    }

    [TestMethod]
    public void AlignToSharedPrice_EmptyBars_AppendsSingleBarAtSharedTime()
    {
        var series = Series(ChartTimeframe.OneDay, 5);
        var time = Day.AddHours(9).AddMinutes(32);

        var aligned = ChartLiveBarMerger.AlignToSharedPrice(
            series,
            new ChartSharedPrice(123.5, 90, time, "Tencent"),
            Hsi);

        Assert.AreNotSame(series, aligned);
        Assert.AreEqual(1, aligned.Bars.Count);
        Assert.AreEqual(new PriceBar(time, 123.5, 123.5, 123.5, 123.5, 0), aligned.Bars[0]);
        Assert.AreEqual(series.PreviousClose, aligned.PreviousClose);
    }

    [TestMethod]
    public void AlignToSharedPrice_NullSharedTime_PatchesLastBar()
    {
        var bars = new[] { Bar(Day.AddHours(9).AddMinutes(30), 100, 102, 99, 101, 500) };
        var series = Series(ChartTimeframe.OneDay, 5, bars);

        var aligned = ChartLiveBarMerger.AlignToSharedPrice(
            series,
            new ChartSharedPrice(98, 90, null, "Tencent"),
            Hsi);

        Assert.AreNotSame(series, aligned);
        Assert.AreEqual(new PriceBar(bars[0].Time, 100, 102, 98, 98, 500), aligned.Bars[0]);
    }

    [TestMethod]
    public void AlignToSharedPrice_InvalidPriceOrNoChange_ReturnsSameSeries()
    {
        var bars = new[] { Bar(Day.AddHours(9).AddMinutes(30), 100, 102, 99, 101, 500) };
        var series = Series(ChartTimeframe.OneDay, 5, bars);

        Assert.AreSame(series, ChartLiveBarMerger.AlignToSharedPrice(
            series, new ChartSharedPrice(0, 90, Day.AddHours(9).AddMinutes(35), "Tencent"), Hsi));
        Assert.AreSame(series, ChartLiveBarMerger.AlignToSharedPrice(
            series, new ChartSharedPrice(-5, 90, Day.AddHours(9).AddMinutes(35), "Tencent"), Hsi));
        Assert.AreSame(series, ChartLiveBarMerger.AlignToSharedPrice(
            series, new ChartSharedPrice(double.NaN, 90, Day.AddHours(9).AddMinutes(35), "Tencent"), Hsi));
        Assert.AreSame(series, ChartLiveBarMerger.AlignToSharedPrice(
            series, new ChartSharedPrice(double.PositiveInfinity, 90, Day.AddHours(9).AddMinutes(35), "Tencent"), Hsi));

        // Same price within the same bar is already reflected, so no new series is returned.
        Assert.AreSame(series, ChartLiveBarMerger.AlignToSharedPrice(
            series, new ChartSharedPrice(101, 90, Day.AddHours(9).AddMinutes(32), "Tencent"), Hsi));

        // Older time than the last bar is a no-op.
        Assert.AreSame(series, ChartLiveBarMerger.AlignToSharedPrice(
            series, new ChartSharedPrice(110, 90, Day.AddHours(9).AddMinutes(25), "Tencent"), Hsi));
    }

    [TestMethod]
    public void AlignToSharedPrice_DailySyntheticBarNeverDuplicatesExistingTimestamp()
    {
        var bars = new[] { Bar(Day, 100, 102, 98, 101, 500) };
        var series = Series(ChartTimeframe.ThreeMonths, 0, bars);

        var aligned = ChartLiveBarMerger.AlignToSharedPrice(
            series,
            new ChartSharedPrice(105, 90, Day.AddHours(15), "Tencent"),
            Hsi);

        Assert.AreEqual(1, aligned.Bars.Count);
        Assert.AreEqual(new PriceBar(Day, 100, 105, 98, 105, 500), aligned.Bars[0]);
    }

    [TestMethod]
    public void AlignToSharedPrice_DailyNewerDay_UsesReferenceBarRangeForWicks()
    {
        var nextDay = Day.AddDays(1);
        var bars = new[] { Bar(Day.AddDays(-1), 22500, 22560, 22460, 22500, 500) };
        var series = Series(ChartTimeframe.ThreeMonths, 0, bars);
        var refBars = new[]
        {
            Bar(nextDay.AddHours(9).AddMinutes(30), 22600, 22740, 22560, 22700, 10),
            Bar(nextDay.AddHours(10), 22700, 22800, 22650, 22760, 20),
            Bar(nextDay.AddHours(14).AddMinutes(30), 22700, 22730, 22400, 22700, 30),
        };
        var references = new[] { new ChartReferenceSeries(5, refBars) };

        var aligned = ChartLiveBarMerger.AlignToSharedPrice(
            series,
            new ChartSharedPrice(22723, 22500, nextDay.AddHours(15), "Tencent"),
            Hsi,
            references);

        Assert.AreNotSame(series, aligned);
        Assert.AreEqual(2, aligned.Bars.Count);
        Assert.AreEqual(new PriceBar(nextDay, 22600, 22800, 22400, 22723, 60), aligned.Bars[1]);
        Assert.AreEqual(bars[0], aligned.Bars[0]);
        Assert.AreEqual(series.Symbol, aligned.Symbol);
        Assert.AreEqual(series.Timeframe, aligned.Timeframe);
        Assert.AreEqual(series.Source, aligned.Source);
        Assert.AreEqual(series.PreviousClose, aligned.PreviousClose);
        Assert.AreEqual(series.IsIntraday, aligned.IsIntraday);
        Assert.AreEqual(series.BarMinutes, aligned.BarMinutes);
        Assert.AreEqual(1, bars.Length);
        Assert.AreEqual(3, refBars.Length);
        Assert.AreEqual(22500, bars[0].Close);
    }

    [TestMethod]
    public void AlignToSharedPrice_DailyNewerDay_ReferenceBarsOnOtherDays_FallsBackToPrevClose()
    {
        var nextDay = Day.AddDays(1);
        var bars = new[] { Bar(Day.AddDays(-1), 22500, 22560, 22460, 22500, 500) };
        var series = Series(ChartTimeframe.ThreeMonths, 0, bars);
        var references = new[]
        {
            new ChartReferenceSeries(5, new[]
            {
                Bar(Day.AddDays(-1).AddHours(10), 22500, 22600, 22400, 22550, 10),
            }),
        };

        var aligned = ChartLiveBarMerger.AlignToSharedPrice(
            series,
            new ChartSharedPrice(22723, 22500, nextDay.AddHours(15), "Tencent"),
            Hsi,
            references);

        Assert.AreEqual(2, aligned.Bars.Count);
        Assert.AreEqual(new PriceBar(nextDay, 22500, 22723, 22500, 22723, 0), aligned.Bars[1]);
    }

    [TestMethod]
    public void AlignToSharedPrice_DailyNewerDay_SharedPriceOutsideReferenceRange_WidensRange()
    {
        var nextDay = Day.AddDays(1);
        var bars = new[] { Bar(Day.AddDays(-1), 22500, 22560, 22460, 22500, 500) };
        var series = Series(ChartTimeframe.ThreeMonths, 0, bars);
        var references = new[]
        {
            new ChartReferenceSeries(5, new[]
            {
                Bar(nextDay.AddHours(10), 22700, 22800, 22600, 22750, 10),
            }),
        };

        var aligned = ChartLiveBarMerger.AlignToSharedPrice(
            series,
            new ChartSharedPrice(23000, 22500, nextDay.AddHours(15), "Tencent"),
            Hsi,
            references);

        Assert.AreEqual(new PriceBar(nextDay, 22700, 23000, 22600, 23000, 10), aligned.Bars[1]);
    }

    [TestMethod]
    public void AlignToSharedPrice_DailyNewerDay_FinerReferenceWinsOverCoarserReference()
    {
        var nextDay = Day.AddDays(1);
        var bars = new[] { Bar(Day.AddDays(-1), 22500, 22560, 22460, 22500, 500) };
        var series = Series(ChartTimeframe.ThreeMonths, 0, bars);
        var references = new[]
        {
            new ChartReferenceSeries(5, new[]
            {
                Bar(nextDay.AddHours(9).AddMinutes(30), 22600, 22800, 22400, 22700, 10),
            }),
            new ChartReferenceSeries(60, new[]
            {
                Bar(nextDay.AddHours(9).AddMinutes(30), 22600, 23000, 22000, 22700, 99),
            }),
        };

        var aligned = ChartLiveBarMerger.AlignToSharedPrice(
            series,
            new ChartSharedPrice(22723, 22500, nextDay.AddHours(15), "Tencent"),
            Hsi,
            references);

        Assert.AreEqual(new PriceBar(nextDay, 22600, 22800, 22400, 22723, 10), aligned.Bars[1]);
    }

    [TestMethod]
    public void AlignToSharedPrice_HourlyNewHour_UsesOnlyReferenceBarsInThatHour()
    {
        var bars = new[] { Bar(Day.AddHours(9).AddMinutes(30), 100, 102, 99, 101, 500) };
        var series = Series(ChartTimeframe.OneMonth, 60, bars);
        var references = new[]
        {
            new ChartReferenceSeries(5, new[]
            {
                Bar(Day.AddHours(9).AddMinutes(45), 100, 105, 95, 101, 7),
                Bar(Day.AddHours(10).AddMinutes(30), 101, 103, 99, 102, 15),
                Bar(Day.AddHours(11).AddMinutes(30), 102, 110, 90, 108, 25),
            }),
        };

        var aligned = ChartLiveBarMerger.AlignToSharedPrice(
            series,
            new ChartSharedPrice(102, 90, Day.AddHours(10).AddMinutes(45), "Tencent"),
            Hsi,
            references);

        Assert.AreEqual(2, aligned.Bars.Count);
        Assert.AreEqual(new PriceBar(Day.AddHours(10).AddMinutes(30), 101, 103, 99, 102, 15), aligned.Bars[1]);
    }

    [TestMethod]
    public void AlignToSharedPrice_DailySameDay_PatchWidensRangeFromReferences()
    {
        var bars = new[] { Bar(Day, 22600, 22700, 22500, 22650, 500) };
        var series = Series(ChartTimeframe.ThreeMonths, 0, bars);
        var references = new[]
        {
            new ChartReferenceSeries(5, new[]
            {
                Bar(Day.AddHours(10), 22650, 22800, 22400, 22700, 40),
            }),
        };

        var aligned = ChartLiveBarMerger.AlignToSharedPrice(
            series,
            new ChartSharedPrice(22723, 22500, Day.AddHours(15), "Tencent"),
            Hsi,
            references);

        Assert.AreEqual(1, aligned.Bars.Count);
        Assert.AreEqual(new PriceBar(Day, 22600, 22800, 22400, 22723, 500), aligned.Bars[0]);
    }

    [TestMethod]
    public void AlignToSharedPrice_DailyNewerDay_NonFiniteReferenceValuesIgnored()
    {
        var nextDay = Day.AddDays(1);
        var bars = new[] { Bar(Day.AddDays(-1), 22500, 22560, 22460, 22500, 500) };
        var series = Series(ChartTimeframe.ThreeMonths, 0, bars);
        var shared = new ChartSharedPrice(22723, 22500, nextDay.AddHours(15), "Tencent");

        var withValid = new[]
        {
            new ChartReferenceSeries(5, new[]
            {
                Bar(nextDay.AddHours(9).AddMinutes(30), 22600, double.NaN, 22560, 22700, 10),
                Bar(nextDay.AddHours(9).AddMinutes(35), 22700, double.PositiveInfinity, 22650, 22760, 20),
                Bar(nextDay.AddHours(9).AddMinutes(40), 22700, 22750, 22500, 22700, 30),
            }),
        };
        var aligned = ChartLiveBarMerger.AlignToSharedPrice(series, shared, Hsi, withValid);
        var bar = aligned.Bars[1];
        Assert.AreEqual(2, aligned.Bars.Count);
        Assert.IsTrue(double.IsFinite(bar.High) && double.IsFinite(bar.Low));
        Assert.AreEqual(22700, bar.Open);
        Assert.AreEqual(22750, bar.High);
        Assert.AreEqual(22500, bar.Low);
        Assert.AreEqual(30, bar.Volume);
        Assert.IsTrue(bar.High >= Math.Max(bar.Open, bar.Close));
        Assert.IsTrue(bar.Low <= Math.Min(bar.Open, bar.Close));

        var allInvalid = new[]
        {
            new ChartReferenceSeries(5, new[]
            {
                Bar(nextDay.AddHours(9).AddMinutes(30), 22600, double.NaN, 22560, 22700, 10),
                Bar(nextDay.AddHours(9).AddMinutes(35), 22700, 22800, double.NegativeInfinity, 22760, 20),
            }),
        };
        var fallback = ChartLiveBarMerger.AlignToSharedPrice(series, shared, Hsi, allInvalid);
        Assert.AreEqual(new PriceBar(nextDay, 22500, 22723, 22500, 22723, 0), fallback.Bars[1]);
    }
}
