using ChartAnalysis.Models;
using ChartAnalysis.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class ChartSeriesDeltaTests
{
    private static readonly DateTime NowLocal = new(2026, 12, 30, 12, 0, 0);
    private static readonly DateTime NowUtc = new(2026, 12, 30, 4, 0, 0, DateTimeKind.Utc);

    private static PriceBar Bar(int day, double close, double volume = 100) =>
        new(new DateTime(2026, 12, 1, 10, 0, 0).AddDays(day - 1), close - 1, close + 1, close - 2, close, volume);

    private static ChartSeries Series(
        ChartTimeframe timeframe,
        IReadOnlyList<PriceBar> bars,
        string symbol = "hk00700",
        string source = "yahoo",
        double? previousClose = null) =>
        new(
            symbol,
            "Tencent",
            timeframe,
            bars,
            source,
            new DateTime(2026, 12, 29, 0, 0, 0, DateTimeKind.Utc),
            isIntraday: ChartTimeframes.IsIntraday(timeframe),
            barMinutes: ChartTimeframes.BarMinutes(timeframe),
            previousClose: previousClose);

    [TestMethod]
    public void BarSpan_CoversEveryTimeframe()
    {
        Assert.AreEqual(TimeSpan.FromMinutes(5), ChartSeriesDelta.BarSpan(ChartTimeframe.OneDay));
        Assert.AreEqual(TimeSpan.FromMinutes(15), ChartSeriesDelta.BarSpan(ChartTimeframe.FiveDays));
        Assert.AreEqual(TimeSpan.FromMinutes(60), ChartSeriesDelta.BarSpan(ChartTimeframe.OneMonth));
        Assert.AreEqual(TimeSpan.FromDays(1), ChartSeriesDelta.BarSpan(ChartTimeframe.ThreeMonths));
        Assert.AreEqual(TimeSpan.FromDays(1), ChartSeriesDelta.BarSpan(ChartTimeframe.SixMonths));
        Assert.AreEqual(TimeSpan.FromDays(1), ChartSeriesDelta.BarSpan(ChartTimeframe.YearToDate));
        Assert.AreEqual(TimeSpan.FromDays(1), ChartSeriesDelta.BarSpan(ChartTimeframe.OneYear));
        Assert.AreEqual(TimeSpan.FromDays(7), ChartSeriesDelta.BarSpan(ChartTimeframe.FiveYears));
        Assert.AreEqual(TimeSpan.FromDays(30), ChartSeriesDelta.BarSpan(ChartTimeframe.All));
    }

    [TestMethod]
    public void MaxBars_MatchesTencentBarCount()
    {
        foreach (var timeframe in ChartTimeframes.All)
        {
            Assert.AreEqual(ChartTimeframes.TencentBarCount(timeframe), ChartSeriesDelta.MaxBars(timeframe));
        }
    }

    [TestMethod]
    public void RequestBarCount_SmallDelta_AddsOverlap()
    {
        // 15 minutes of 5-minute bars = 3 bars, plus 2 overlap = 5.
        var last = NowLocal.AddMinutes(-15);
        Assert.AreEqual(5, ChartSeriesDelta.RequestBarCount(ChartTimeframe.OneDay, last, NowLocal));

        // 1 hour of 15-minute bars = 4 bars, plus 2 overlap = 6.
        Assert.AreEqual(6, ChartSeriesDelta.RequestBarCount(ChartTimeframe.FiveDays, NowLocal.AddHours(-1), NowLocal));

        // 3 days of daily bars = 3 bars, plus 2 overlap = 5.
        Assert.AreEqual(5, ChartSeriesDelta.RequestBarCount(ChartTimeframe.OneYear, NowLocal.AddDays(-3), NowLocal));
    }

    [TestMethod]
    public void RequestBarCount_ZeroOrNegativeDelta_ReturnsOverlapPlusOne()
    {
        Assert.AreEqual(3, ChartSeriesDelta.RequestBarCount(ChartTimeframe.OneDay, NowLocal, NowLocal));
        Assert.AreEqual(3, ChartSeriesDelta.RequestBarCount(ChartTimeframe.OneDay, NowLocal.AddMinutes(30), NowLocal));
    }

    [TestMethod]
    public void RequestBarCount_LargeDelta_IsCappedAtMaxBars()
    {
        Assert.AreEqual(100, ChartSeriesDelta.RequestBarCount(ChartTimeframe.OneDay, NowLocal.AddDays(-30), NowLocal));
        Assert.AreEqual(120, ChartSeriesDelta.RequestBarCount(ChartTimeframe.ThreeMonths, NowLocal.AddYears(-5), NowLocal));
        Assert.AreEqual(320, ChartSeriesDelta.RequestBarCount(ChartTimeframe.All, NowLocal.AddYears(-50), NowLocal));
    }

    [TestMethod]
    public void YahooPeriod1Utc_SubtractsElapsedAndOverlap()
    {
        var last = NowLocal.AddHours(-1);
        var period1 = ChartSeriesDelta.YahooPeriod1Utc(ChartTimeframe.FiveDays, last, NowLocal, NowUtc);
        Assert.AreEqual(NowUtc.AddHours(-1).AddMinutes(-30), period1);
    }

    [TestMethod]
    public void YahooPeriod1Utc_ClockSkew_ClampsElapsedToZero()
    {
        var future = NowLocal.AddMinutes(45);
        var period1 = ChartSeriesDelta.YahooPeriod1Utc(ChartTimeframe.OneDay, future, NowLocal, NowUtc);
        Assert.AreEqual(NowUtc.AddMinutes(-10), period1);
    }

    [TestMethod]
    public void StooqDates_PadOneDayOnEachSide()
    {
        var last = new DateTime(2026, 12, 29, 15, 30, 0);
        Assert.AreEqual(new DateTime(2026, 12, 28), ChartSeriesDelta.StooqFromDate(last));
        Assert.AreEqual(new DateTime(2026, 12, 31), ChartSeriesDelta.StooqToDate(NowLocal));
    }

    [TestMethod]
    public void Merge_AppendsNewBarsAndKeepsExistingOrder()
    {
        var existing = Series(ChartTimeframe.OneYear, new[] { Bar(28, 10), Bar(29, 11) });
        var fetched = Series(ChartTimeframe.OneYear, new[] { Bar(30, 12) });

        var merged = ChartSeriesDelta.Merge(existing, fetched);

        CollectionAssert.AreEqual(new[] { Bar(28, 10), Bar(29, 11), Bar(30, 12) }, merged.Bars.ToArray());
        Assert.AreEqual("hk00700", merged.Symbol);
        Assert.AreEqual("Tencent", merged.DisplayName);
        Assert.AreEqual(ChartTimeframe.OneYear, merged.Timeframe);
        Assert.AreEqual("yahoo", merged.Source);
        Assert.AreEqual(existing.IsIntraday, merged.IsIntraday);
        Assert.AreEqual(existing.BarMinutes, merged.BarMinutes);
        Assert.IsTrue(merged.FetchedAtUtc >= DateTime.UtcNow.AddSeconds(-5));
        Assert.IsTrue(merged.FetchedAtUtc.Kind == DateTimeKind.Utc);
    }

    [TestMethod]
    public void Merge_SameTimestamp_FetchedOverridesExisting()
    {
        var existing = Series(ChartTimeframe.OneDay, new[] { Bar(29, 10) });
        var fetched = Series(ChartTimeframe.OneDay, new[] { Bar(29, 15, 250) });

        var merged = ChartSeriesDelta.Merge(existing, fetched);

        Assert.AreEqual(1, merged.Bars.Count);
        Assert.AreEqual(Bar(29, 15, 250), merged.Bars[0]);
    }

    [TestMethod]
    public void Merge_StaleBarsInDelta_KeepsExistingAndSortsAscending()
    {
        var existing = Series(ChartTimeframe.OneYear, new[] { Bar(28, 10), Bar(29, 11), Bar(30, 12) });
        var fetched = Series(ChartTimeframe.OneYear, new[] { Bar(29, 9), Bar(30, 13), Bar(27, 8) });

        var merged = ChartSeriesDelta.Merge(existing, fetched);

        CollectionAssert.AreEqual(
            new[] { Bar(27, 8), Bar(28, 10), Bar(29, 9), Bar(30, 13) },
            merged.Bars.ToArray());
    }

    [TestMethod]
    public void Merge_TrimsToMaxBarsKeepingMostRecent()
    {
        var existingBars = Enumerable.Range(1, 120).Select(day => Bar(day, day)).ToArray();
        var fetchedBars = new[] { Bar(121, 121) };
        var existing = Series(ChartTimeframe.ThreeMonths, existingBars);
        var fetched = Series(ChartTimeframe.ThreeMonths, fetchedBars);

        var merged = ChartSeriesDelta.Merge(existing, fetched);

        Assert.AreEqual(ChartSeriesDelta.MaxBars(ChartTimeframe.ThreeMonths), merged.Bars.Count);
        Assert.AreEqual(Bar(2, 2), merged.Bars[0]);
        Assert.AreEqual(Bar(121, 121), merged.Bars[^1]);
    }

    [TestMethod]
    public void Merge_PreviousClose_PrefersExistingThenFallsBackToFetched()
    {
        var existing = Series(ChartTimeframe.OneYear, new[] { Bar(28, 10) }, previousClose: 9.5);
        var fetched = Series(ChartTimeframe.OneYear, new[] { Bar(29, 11) }, previousClose: 10.5);

        Assert.AreEqual(9.5, ChartSeriesDelta.Merge(existing, fetched).PreviousClose!.Value);

        var existingNoClose = Series(ChartTimeframe.OneYear, new[] { Bar(28, 10) });
        Assert.AreEqual(10.5, ChartSeriesDelta.Merge(existingNoClose, fetched).PreviousClose!.Value);

        var fetchedNoClose = Series(ChartTimeframe.OneYear, new[] { Bar(29, 11) });
        Assert.IsNull(ChartSeriesDelta.Merge(existingNoClose, fetchedNoClose).PreviousClose);
    }

    [TestMethod]
    public void Merge_DoesNotMutateInputs()
    {
        var existingBars = new[] { Bar(28, 10), Bar(29, 11) };
        var fetchedBars = new[] { Bar(29, 20), Bar(30, 12) };
        var existing = Series(ChartTimeframe.OneYear, existingBars);
        var fetched = Series(ChartTimeframe.OneYear, fetchedBars);

        _ = ChartSeriesDelta.Merge(existing, fetched);

        CollectionAssert.AreEqual(new[] { Bar(28, 10), Bar(29, 11) }, existing.Bars.ToArray());
        CollectionAssert.AreEqual(new[] { Bar(29, 20), Bar(30, 12) }, fetched.Bars.ToArray());
        Assert.AreEqual(new DateTime(2026, 12, 29, 0, 0, 0, DateTimeKind.Utc), existing.FetchedAtUtc);
    }

    [TestMethod]
    public void Merge_MismatchedSymbolOrTimeframe_ThrowsArgumentException()
    {
        var existing = Series(ChartTimeframe.OneYear, new[] { Bar(28, 10) });
        var otherSymbol = Series(ChartTimeframe.OneYear, new[] { Bar(29, 11) }, symbol: "usAAPL");
        var otherTimeframe = Series(ChartTimeframe.OneDay, new[] { Bar(29, 11) });

        Assert.ThrowsException<ArgumentException>(() => ChartSeriesDelta.Merge(existing, otherSymbol));
        Assert.ThrowsException<ArgumentException>(() => ChartSeriesDelta.Merge(existing, otherTimeframe));
    }

    [TestMethod]
    public void HasNewOrChangedBars_DetectsCountTimestampAndOhlcvChanges()
    {
        var before = Series(ChartTimeframe.OneYear, new[] { Bar(28, 10), Bar(29, 11) });

        Assert.IsFalse(ChartSeriesDelta.HasNewOrChangedBars(before, Series(ChartTimeframe.OneYear, before.Bars)));

        Assert.IsTrue(ChartSeriesDelta.HasNewOrChangedBars(before, Series(ChartTimeframe.OneYear, new[] { Bar(28, 10) })));

        var changedTime = new PriceBar(new DateTime(2026, 12, 28, 11, 0, 0), 9, 11, 8, 10, 100);
        Assert.IsTrue(ChartSeriesDelta.HasNewOrChangedBars(
            before,
            Series(ChartTimeframe.OneYear, new[] { changedTime, Bar(29, 11) })));

        foreach (var changed in new[]
                 {
                     new PriceBar(Bar(28, 10).Time, 10.5, 11, 8, 10, 100),
                     new PriceBar(Bar(28, 10).Time, 9, 12, 8, 10, 100),
                     new PriceBar(Bar(28, 10).Time, 9, 11, 7, 10, 100),
                     new PriceBar(Bar(28, 10).Time, 9, 11, 8, 10.5, 100),
                     new PriceBar(Bar(28, 10).Time, 9, 11, 8, 10, 200),
                 })
        {
            Assert.IsTrue(ChartSeriesDelta.HasNewOrChangedBars(
                before,
                Series(ChartTimeframe.OneYear, new[] { changed, Bar(29, 11) })));
        }
    }
}
