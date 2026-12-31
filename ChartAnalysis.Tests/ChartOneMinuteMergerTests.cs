using ChartAnalysis.Models;
using ChartAnalysis.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class ChartOneMinuteMergerTests
{
    private static PriceBar Bar(DateTime time, double price = 10, double volume = 100)
    {
        return new PriceBar(time, price, price + 0.5, price - 0.5, price + 0.1, volume);
    }

    private static ChartSourceBars Source(
        string name,
        params PriceBar[] bars)
    {
        return new ChartSourceBars(name, bars, false);
    }

    [TestMethod]
    public void SelectPrimary_PicksLaterLastBarAlthoughSecond()
    {
        var earlier = Source("Eastmoney", Bar(new DateTime(2026, 12, 30, 9, 30, 0)));
        var later = Source("Tencent", Bar(new DateTime(2026, 12, 30, 9, 31, 0)));

        var result = ChartOneMinuteMerger.SelectPrimary(new[] { earlier, later });

        Assert.AreSame(later, result);
    }

    [TestMethod]
    public void SelectPrimary_EqualLastBarTime_FirstWins()
    {
        var time = new DateTime(2026, 12, 30, 9, 30, 0);
        var first = Source("Eastmoney", Bar(time));
        var second = Source("Tencent", Bar(time));

        var result = ChartOneMinuteMerger.SelectPrimary(new[] { first, second });

        Assert.AreSame(first, result);
    }

    [TestMethod]
    public void SelectPrimary_SkipsNullAndEmptySources()
    {
        var empty = new ChartSourceBars("Eastmoney", Array.Empty<PriceBar>(), false);
        var nullBars = new ChartSourceBars("Tencent", null!, false);
        var valid = Source("Yahoo Finance", Bar(new DateTime(2026, 12, 30, 9, 30, 0)));

        var result = ChartOneMinuteMerger.SelectPrimary(new ChartSourceBars?[] { null, empty, nullBars, valid });

        Assert.AreSame(valid, result);
    }

    [TestMethod]
    public void SelectPrimary_AllNull_ReturnsNull()
    {
        var result = ChartOneMinuteMerger.SelectPrimary(new ChartSourceBars?[] { null, null });

        Assert.IsNull(result);
    }

    [TestMethod]
    public void Merge_DonorFillsMissingMinuteAndPreviousSessionDay()
    {
        var primary = new ChartSourceBars(
            "Eastmoney",
            new[]
            {
                Bar(new DateTime(2026, 12, 30, 9, 30, 0)),
                Bar(new DateTime(2026, 12, 30, 9, 32, 0)),
            },
            false);
        var donor = Source(
            "Tencent",
            Bar(new DateTime(2026, 12, 29, 15, 59, 0)),
            Bar(new DateTime(2026, 12, 30, 9, 31, 0)));

        var result = ChartOneMinuteMerger.Merge(primary, new[] { donor });

        Assert.AreEqual(4, result.Bars.Count);
        Assert.AreEqual(new DateTime(2026, 12, 29, 15, 59, 0), result.Bars[0].Time);
        Assert.AreEqual(new DateTime(2026, 12, 30, 9, 31, 0), result.Bars[2].Time);
        Assert.AreEqual("Eastmoney + Tencent", result.Source);
    }

    [TestMethod]
    public void Merge_DuplicateTimestamp_KeepsPrimaryOhlcv()
    {
        var time = new DateTime(2026, 12, 30, 9, 30, 0);
        var primaryBar = new PriceBar(time, 10, 11, 9, 10.5, 111);
        var donorBar = new PriceBar(time, 20, 21, 19, 20.5, 222);
        var primary = Source("Eastmoney", primaryBar);
        var donor = Source("Tencent", donorBar);

        var result = ChartOneMinuteMerger.Merge(primary, new[] { donor });

        Assert.AreEqual(1, result.Bars.Count);
        Assert.AreEqual(primaryBar, result.Bars[0]);
        Assert.AreEqual("Eastmoney", result.Source);
    }

    [TestMethod]
    public void Merge_InvalidDonorBarsSkipped()
    {
        var primary = Source("Eastmoney", Bar(new DateTime(2026, 12, 30, 9, 30, 0)));
        var donor = Source(
            "Tencent",
            new PriceBar(new DateTime(2026, 12, 30, 9, 31, 0), 10, 9, 11, 10, 100),
            new PriceBar(new DateTime(2026, 12, 30, 9, 32, 0), double.NaN, 11, 9, 10, 100),
            new PriceBar(new DateTime(2026, 12, 30, 9, 33, 0), -1, 11, 9, 10, 100),
            Bar(new DateTime(2026, 12, 30, 9, 34, 0)));

        var result = ChartOneMinuteMerger.Merge(primary, new[] { donor });

        Assert.AreEqual(2, result.Bars.Count);
        Assert.AreEqual(new DateTime(2026, 12, 30, 9, 34, 0), result.Bars[1].Time);
    }

    [TestMethod]
    public void Merge_OutputSortedAscending()
    {
        var primary = new ChartSourceBars(
            "Eastmoney",
            new[]
            {
                Bar(new DateTime(2026, 12, 30, 9, 32, 0)),
                Bar(new DateTime(2026, 12, 30, 9, 30, 0)),
            },
            false);
        var donor = Source(
            "Tencent",
            Bar(new DateTime(2026, 12, 30, 9, 31, 0)),
            Bar(new DateTime(2026, 12, 30, 9, 33, 0)));

        var result = ChartOneMinuteMerger.Merge(primary, new[] { donor });

        CollectionAssert.AreEqual(
            new[]
            {
                new DateTime(2026, 12, 30, 9, 30, 0),
                new DateTime(2026, 12, 30, 9, 31, 0),
                new DateTime(2026, 12, 30, 9, 32, 0),
                new DateTime(2026, 12, 30, 9, 33, 0),
            },
            result.Bars.Select(bar => bar.Time).ToArray());
    }

    [TestMethod]
    public void Merge_TwoContributingDonors_LabelListsSourcesInOrder()
    {
        var primary = Source("Eastmoney", Bar(new DateTime(2026, 12, 30, 9, 30, 0)));
        var tencent = Source("Tencent", Bar(new DateTime(2026, 12, 30, 9, 31, 0)));
        var yahoo = Source("Yahoo Finance", Bar(new DateTime(2026, 12, 30, 9, 32, 0)));

        var result = ChartOneMinuteMerger.Merge(primary, new[] { tencent, yahoo });

        Assert.AreEqual("Eastmoney + Tencent + Yahoo Finance", result.Source);
    }

    [TestMethod]
    public void Merge_NonContributingDonor_NotNamed()
    {
        var time = new DateTime(2026, 12, 30, 9, 30, 0);
        var primary = Source("Eastmoney", Bar(time));
        var duplicateOnly = Source("Tencent", Bar(time));

        var result = ChartOneMinuteMerger.Merge(primary, new[] { duplicateOnly });

        Assert.AreEqual("Eastmoney", result.Source);
    }

    [TestMethod]
    public void Merge_MoreThanMaxBars_KeepsNewest()
    {
        var start = new DateTime(2026, 12, 30, 9, 0, 0);
        var primary = Source(
            "Eastmoney",
            Enumerable.Range(0, 600).Select(i => Bar(start.AddMinutes(i))).ToArray());
        var donor = Source(
            "Tencent",
            Enumerable.Range(600, 600).Select(i => Bar(start.AddMinutes(i))).ToArray());

        var result = ChartOneMinuteMerger.Merge(primary, new[] { donor });

        Assert.AreEqual(ChartOneMinuteMerger.MaxOneMinuteBars, result.Bars.Count);
        Assert.AreEqual(start.AddMinutes(200), result.Bars[0].Time);
        Assert.AreEqual(start.AddMinutes(1199), result.Bars[^1].Time);
    }

    [TestMethod]
    public void Merge_UsesPrimaryPreviousCloseAndIsRealtime()
    {
        var primary = new ChartSourceBars(
            "Eastmoney",
            new[] { Bar(new DateTime(2026, 12, 30, 9, 30, 0)) },
            true,
            123.45);
        var donor = Source("Tencent", Bar(new DateTime(2026, 12, 30, 9, 31, 0)));

        var result = ChartOneMinuteMerger.Merge(primary, new[] { donor });

        Assert.AreEqual(123.45, result.PreviousClose);
        Assert.IsTrue(result.IsRealtime);
        Assert.IsNull(result.DerivedFrom);
    }

    [TestMethod]
    public void Merge_DoesNotMutatePrimaryBars()
    {
        var bars = new List<PriceBar>
        {
            Bar(new DateTime(2026, 12, 30, 9, 32, 0)),
            Bar(new DateTime(2026, 12, 30, 9, 30, 0)),
        };
        var original = bars.ToArray();
        var primary = new ChartSourceBars("Eastmoney", bars, false);
        var donor = Source("Tencent", Bar(new DateTime(2026, 12, 30, 9, 31, 0)));

        var result = ChartOneMinuteMerger.Merge(primary, new[] { donor });

        Assert.AreEqual(3, result.Bars.Count);
        CollectionAssert.AreEqual(original, bars.ToArray());
        Assert.AreEqual(2, bars.Count);
    }
}
