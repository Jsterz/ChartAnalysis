using ChartAnalysis.Models;
using ChartAnalysis.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

/// <summary>
/// Tests for Slice 6: weekly/monthly performance values on IndexConstituent
/// (formatting, colour levels, change notifications, CopyFrom/Clone) and the
/// pure ConstituentPerformance calculation over daily closing prices.
/// </summary>
[TestClass]
public sealed class IndexConstituentPerformanceTests
{
    private static List<string> TrackChanges(IndexConstituent constituent)
    {
        var raised = new List<string>();
        constituent.PropertyChanged += (_, e) => raised.Add(e.PropertyName ?? string.Empty);
        return raised;
    }

    // ------------------------------------------- Weekly / Monthly formatting

    [TestMethod]
    public void WeeklyChange_NullFormatsDashAndNoneLevel()
    {
        var constituent = new IndexConstituent();

        Assert.IsNull(constituent.WeeklyChangePercent);
        Assert.AreEqual("-", constituent.WeeklyChangeText);
        Assert.AreEqual("None", constituent.WeeklyChangeLevel);
    }

    [TestMethod]
    public void MonthlyChange_NullFormatsDashAndNoneLevel()
    {
        var constituent = new IndexConstituent();

        Assert.IsNull(constituent.MonthlyChangePercent);
        Assert.AreEqual("-", constituent.MonthlyChangeText);
        Assert.AreEqual("None", constituent.MonthlyChangeLevel);
    }

    [TestMethod]
    public void WeeklyChange_FormatsWithSignAndPercent()
    {
        var constituent = new IndexConstituent { WeeklyChangePercent = 2.5 };
        Assert.AreEqual("+2.50%", constituent.WeeklyChangeText);

        constituent.WeeklyChangePercent = 0;
        Assert.AreEqual("0.00%", constituent.WeeklyChangeText);

        constituent.WeeklyChangePercent = -1.234;
        Assert.AreEqual("-1.23%", constituent.WeeklyChangeText);

        constituent.WeeklyChangePercent = null;
        Assert.AreEqual("-", constituent.WeeklyChangeText);
    }

    [TestMethod]
    public void MonthlyChange_FormatsWithSignAndPercent()
    {
        var constituent = new IndexConstituent { MonthlyChangePercent = 12.345 };
        Assert.AreEqual("+12.35%", constituent.MonthlyChangeText);

        constituent.MonthlyChangePercent = 0;
        Assert.AreEqual("0.00%", constituent.MonthlyChangeText);

        constituent.MonthlyChangePercent = -3.5;
        Assert.AreEqual("-3.50%", constituent.MonthlyChangeText);

        constituent.MonthlyChangePercent = null;
        Assert.AreEqual("-", constituent.MonthlyChangeText);
    }

    [TestMethod]
    public void WeeklyChange_UsesSameBucketsAsDailyChange()
    {
        var constituent = new IndexConstituent();

        constituent.WeeklyChangePercent = 2.0;
        Assert.AreEqual("Up", constituent.WeeklyChangeLevel);

        constituent.WeeklyChangePercent = 1.99;
        Assert.AreEqual("UpDull", constituent.WeeklyChangeLevel);

        constituent.WeeklyChangePercent = 0.0;
        Assert.AreEqual("UpDull", constituent.WeeklyChangeLevel);

        constituent.WeeklyChangePercent = -0.01;
        Assert.AreEqual("DownDull", constituent.WeeklyChangeLevel);

        constituent.WeeklyChangePercent = -1.99;
        Assert.AreEqual("DownDull", constituent.WeeklyChangeLevel);

        constituent.WeeklyChangePercent = -2.0;
        Assert.AreEqual("Down", constituent.WeeklyChangeLevel);

        constituent.WeeklyChangePercent = null;
        Assert.AreEqual("None", constituent.WeeklyChangeLevel);
    }

    [TestMethod]
    public void MonthlyChange_UsesSameBucketsAsDailyChange()
    {
        var constituent = new IndexConstituent();

        constituent.MonthlyChangePercent = 5.0;
        Assert.AreEqual("Up", constituent.MonthlyChangeLevel);

        constituent.MonthlyChangePercent = 0.5;
        Assert.AreEqual("UpDull", constituent.MonthlyChangeLevel);

        constituent.MonthlyChangePercent = -0.5;
        Assert.AreEqual("DownDull", constituent.MonthlyChangeLevel);

        constituent.MonthlyChangePercent = -5.0;
        Assert.AreEqual("Down", constituent.MonthlyChangeLevel);

        constituent.MonthlyChangePercent = null;
        Assert.AreEqual("None", constituent.MonthlyChangeLevel);
    }

    [TestMethod]
    public void WeeklyChange_NonFiniteFormatsDashAndNone()
    {
        var constituent = new IndexConstituent { WeeklyChangePercent = double.NaN };

        Assert.AreEqual("-", constituent.WeeklyChangeText);
        Assert.AreEqual("None", constituent.WeeklyChangeLevel);
    }

    [TestMethod]
    public void MonthlyChange_NonFiniteFormatsDashAndNone()
    {
        var constituent = new IndexConstituent { MonthlyChangePercent = double.PositiveInfinity };

        Assert.AreEqual("-", constituent.MonthlyChangeText);
        Assert.AreEqual("None", constituent.MonthlyChangeLevel);
    }

    // -------------------------------------------------- PropertyChanged names

    [TestMethod]
    public void WeeklyChange_Set_RaisesPercentTextAndLevel()
    {
        var constituent = new IndexConstituent();
        var raised = TrackChanges(constituent);

        constituent.WeeklyChangePercent = 1.25;

        CollectionAssert.AreEquivalent(
            new[]
            {
                nameof(IndexConstituent.WeeklyChangePercent),
                nameof(IndexConstituent.WeeklyChangeText),
                nameof(IndexConstituent.WeeklyChangeLevel),
            },
            raised);
    }

    [TestMethod]
    public void MonthlyChange_Set_RaisesPercentTextAndLevel()
    {
        var constituent = new IndexConstituent();
        var raised = TrackChanges(constituent);

        constituent.MonthlyChangePercent = -2.5;

        CollectionAssert.AreEquivalent(
            new[]
            {
                nameof(IndexConstituent.MonthlyChangePercent),
                nameof(IndexConstituent.MonthlyChangeText),
                nameof(IndexConstituent.MonthlyChangeLevel),
            },
            raised);
    }

    [TestMethod]
    public void WeeklyAndMonthlyChange_ReassignSameValue_RaisesNothing()
    {
        var constituent = new IndexConstituent
        {
            WeeklyChangePercent = 1.0,
            MonthlyChangePercent = 2.0,
        };
        var raised = TrackChanges(constituent);

        constituent.WeeklyChangePercent = 1.0;
        constituent.MonthlyChangePercent = 2.0;

        Assert.AreEqual(0, raised.Count);
    }

    // ------------------------------------------------------- CopyFrom / Clone

    [TestMethod]
    public void CopyFrom_CopiesNonNullPerformanceValues()
    {
        var source = new IndexConstituent
        {
            WeeklyChangePercent = 1.5,
            MonthlyChangePercent = -3.25,
        };
        var target = new IndexConstituent();

        target.CopyFrom(source);

        Assert.AreEqual((double?)1.5, target.WeeklyChangePercent);
        Assert.AreEqual((double?)-3.25, target.MonthlyChangePercent);
        Assert.AreEqual("+1.50%", target.WeeklyChangeText);
        Assert.AreEqual("-3.25%", target.MonthlyChangeText);
    }

    [TestMethod]
    public void CopyFrom_NullSourcePerformance_PreservesExistingValues()
    {
        var target = new IndexConstituent
        {
            WeeklyChangePercent = 1.5,
            MonthlyChangePercent = -3.25,
        };
        var raised = TrackChanges(target);

        target.CopyFrom(new IndexConstituent { Rank = 3, ChangePercent = 0.75 });

        Assert.AreEqual(3, target.Rank);
        Assert.AreEqual((double?)1.5, target.WeeklyChangePercent);
        Assert.AreEqual((double?)-3.25, target.MonthlyChangePercent);
        CollectionAssert.DoesNotContain(raised, nameof(IndexConstituent.WeeklyChangePercent));
        CollectionAssert.DoesNotContain(raised, nameof(IndexConstituent.MonthlyChangePercent));
    }

    [TestMethod]
    public void CopyFrom_MixedNulls_CopiesOnlyNonNull()
    {
        var target = new IndexConstituent
        {
            WeeklyChangePercent = 1.5,
            MonthlyChangePercent = -3.25,
        };

        target.CopyFrom(new IndexConstituent { WeeklyChangePercent = 4.0 });

        Assert.AreEqual((double?)4.0, target.WeeklyChangePercent);
        Assert.AreEqual((double?)-3.25, target.MonthlyChangePercent);

        target.CopyFrom(new IndexConstituent { MonthlyChangePercent = 6.0 });

        Assert.AreEqual((double?)4.0, target.WeeklyChangePercent);
        Assert.AreEqual((double?)6.0, target.MonthlyChangePercent);
    }

    [TestMethod]
    public void Clone_PreservesPerformanceValues()
    {
        var original = new IndexConstituent
        {
            WeeklyChangePercent = 1.5,
            MonthlyChangePercent = -3.25,
        };

        var clone = original.Clone();

        Assert.AreEqual((double?)1.5, clone.WeeklyChangePercent);
        Assert.AreEqual((double?)-3.25, clone.MonthlyChangePercent);
        Assert.AreEqual("+1.50%", clone.WeeklyChangeText);
        Assert.AreEqual("-3.25%", clone.MonthlyChangeText);
    }

    // ------------------------------------------------ ConstituentPerformance

    [TestMethod]
    public void Compute_NullOrEmptyCloses_ReturnsNulls()
    {
        var fromNull = ConstituentPerformance.Compute(null);
        Assert.IsNull(fromNull.Weekly);
        Assert.IsNull(fromNull.Monthly);

        var fromEmpty = ConstituentPerformance.Compute(Array.Empty<double>());
        Assert.IsNull(fromEmpty.Weekly);
        Assert.IsNull(fromEmpty.Monthly);
    }

    [TestMethod]
    public void Compute_ComputesWeeklyAndMonthlyChanges()
    {
        // 22 closes, oldest first: baseline 50, latest 55, weekly baseline (^6) 50.
        var closes = new double[22];
        closes[0] = 50.0;
        for (var i = 1; i < 16; i++) closes[i] = 50.0 + i;
        closes[16] = 50.0;
        for (var i = 17; i < 22; i++) closes[i] = 55.0;

        var (weekly, monthly) = ConstituentPerformance.Compute(closes);

        Assert.IsNotNull(weekly);
        Assert.IsNotNull(monthly);
        Assert.AreEqual(10.0, weekly!.Value, 0.0001);
        Assert.AreEqual(10.0, monthly!.Value, 0.0001);
    }

    [TestMethod]
    public void Compute_DistinctWeeklyAndMonthlyWindows()
    {
        // 22 closes: ^22 is 100, ^6 is 200, latest is 220.
        var closes = new double[22];
        closes[0] = 100.0;
        for (var i = 1; i < 16; i++) closes[i] = 150.0;
        closes[16] = 200.0;
        for (var i = 17; i < 21; i++) closes[i] = 210.0;
        closes[21] = 220.0;

        var (weekly, monthly) = ConstituentPerformance.Compute(closes);

        Assert.AreEqual(10.0, weekly!.Value, 0.0001);
        Assert.AreEqual(120.0, monthly!.Value, 0.0001);
    }

    [TestMethod]
    public void Compute_InsufficientCloses_ReturnsNulls()
    {
        // Five closes: neither weekly nor monthly.
        var five = new double[] { 10, 11, 12, 13, 14 };
        var result = ConstituentPerformance.Compute(five);
        Assert.IsNull(result.Weekly);
        Assert.IsNull(result.Monthly);

        // Six closes: weekly only.
        var six = new double[] { 10, 11, 12, 13, 14, 15 };
        result = ConstituentPerformance.Compute(six);
        Assert.IsNotNull(result.Weekly);
        Assert.AreEqual(50.0, result.Weekly!.Value, 0.0001);
        Assert.IsNull(result.Monthly);

        // 21 closes: weekly yes, monthly still null.
        var twentyOne = new double[21];
        Array.Fill(twentyOne, 10.0);
        result = ConstituentPerformance.Compute(twentyOne);
        Assert.IsNotNull(result.Weekly);
        Assert.IsNull(result.Monthly);

        // 22 closes: both.
        var twentyTwo = new double[22];
        Array.Fill(twentyTwo, 10.0);
        result = ConstituentPerformance.Compute(twentyTwo);
        Assert.IsNotNull(result.Weekly);
        Assert.IsNotNull(result.Monthly);
    }

    [TestMethod]
    public void Compute_FiltersNonFiniteClosesBeforeCounting()
    {
        // Only five finite closes remain after filtering, so weekly is null.
        var closes = new double[]
        {
            double.NaN, 10, double.PositiveInfinity, 11, double.NegativeInfinity,
            12, 13, 14,
        };

        var (weekly, monthly) = ConstituentPerformance.Compute(closes);

        Assert.IsNull(weekly);
        Assert.IsNull(monthly);

        // A non-finite tail value is ignored so the latest finite close is used.
        var withBadTail = new double[] { 10, 11, 12, 13, 14, 15, double.NaN };
        var tailResult = ConstituentPerformance.Compute(withBadTail);
        Assert.IsNotNull(tailResult.Weekly);
        Assert.AreEqual(50.0, tailResult.Weekly!.Value, 0.0001);
    }

    [TestMethod]
    public void Compute_ZeroOrNegativeBaseline_ReturnsNull()
    {
        // Weekly baseline (^6) is zero; monthly baseline (^22) is zero.
        var closes = new double[22];
        closes[0] = 0.0;
        for (var i = 1; i < 16; i++) closes[i] = 10.0;
        closes[16] = 0.0;
        for (var i = 17; i < 22; i++) closes[i] = 12.0;

        var (weekly, monthly) = ConstituentPerformance.Compute(closes);

        Assert.IsNull(weekly);
        Assert.IsNull(monthly);

        // Negative baseline also yields null rather than an inverted change.
        var negative = new double[22];
        negative[0] = -5.0;
        for (var i = 1; i < 16; i++) negative[i] = 10.0;
        negative[16] = -1.0;
        for (var i = 17; i < 22; i++) negative[i] = 12.0;

        var negativeResult = ConstituentPerformance.Compute(negative);

        Assert.IsNull(negativeResult.Weekly);
        Assert.IsNull(negativeResult.Monthly);
    }

    // ------------------------------------------------- ConstituentPerformance daily

    [TestMethod]
    public void ComputeDailyChange_NullOrEmptyCloses_ReturnsNull()
    {
        Assert.IsNull(ConstituentPerformance.ComputeDailyChange(null));
        Assert.IsNull(ConstituentPerformance.ComputeDailyChange(Array.Empty<double>()));
    }

    [TestMethod]
    public void ComputeDailyChange_UsesLatestCloseAgainstPreviousClose()
    {
        // Latest (today / last trading day) 110 against previous close 100.
        var closes = new double[] { 90, 95, 100, 110 };

        var daily = ConstituentPerformance.ComputeDailyChange(closes);

        Assert.IsNotNull(daily);
        Assert.AreEqual(10.0, daily!.Value, 0.0001);
    }

    [TestMethod]
    public void ComputeDailyChange_SingleClose_ReturnsNull()
    {
        Assert.IsNull(ConstituentPerformance.ComputeDailyChange(new double[] { 100 }));
    }

    [TestMethod]
    public void ComputeDailyChange_FiltersNonFiniteClosesBeforeCounting()
    {
        // Non-finite tail is ignored: latest finite 100 against previous 80.
        var closes = new double[] { 80, 100, double.NaN, double.PositiveInfinity };

        var daily = ConstituentPerformance.ComputeDailyChange(closes);

        Assert.IsNotNull(daily);
        Assert.AreEqual(25.0, daily!.Value, 0.0001);
    }

    [TestMethod]
    public void ComputeDailyChange_NonPositivePreviousClose_ReturnsNull()
    {
        Assert.IsNull(ConstituentPerformance.ComputeDailyChange(new double[] { 0.0, 100.0 }));
        Assert.IsNull(ConstituentPerformance.ComputeDailyChange(new double[] { -5.0, 100.0 }));
    }
}
