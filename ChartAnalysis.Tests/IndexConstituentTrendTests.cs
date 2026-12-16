using System.ComponentModel;
using System.Windows.Media;
using ChartAnalysis.Controls;
using ChartAnalysis.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

/// <summary>
/// Tests for Slice 11: the TrendCloses/HasTrend additions to IndexConstituent
/// (change notifications, copy/clone preservation and independence, quiet
/// quote syncs) and the pure normalization helper behind the Sparkline
/// control (blank for empty/non-finite input, exact mapping for valid input).
/// </summary>
[TestClass]
public sealed class IndexConstituentTrendTests
{
    private static List<string> TrackChanges(IndexConstituent constituent)
    {
        var raised = new List<string>();
        constituent.PropertyChanged += (_, e) => raised.Add(e.PropertyName ?? string.Empty);
        return raised;
    }

    // ------------------------------------------------- TrendCloses / HasTrend

    [TestMethod]
    public void IndexConstituent_NewInstance_HasEmptyTrendWithoutFlag()
    {
        var constituent = new IndexConstituent();

        Assert.IsNotNull(constituent.TrendCloses);
        Assert.AreEqual(0, constituent.TrendCloses.Count);
        Assert.IsFalse(constituent.HasTrend);
    }

    [TestMethod]
    public void TrendCloses_Set_RaisesPropertyChangedForTrendClosesAndHasTrend()
    {
        var constituent = new IndexConstituent();
        var raised = TrackChanges(constituent);

        constituent.TrendCloses = new[] { 1.0, 2.0, 3.0 };

        CollectionAssert.AreEquivalent(
            new[] { nameof(IndexConstituent.TrendCloses), nameof(IndexConstituent.HasTrend) },
            raised);
        Assert.IsTrue(constituent.HasTrend);
    }

    [TestMethod]
    public void TrendCloses_SetNull_BecomesEmptyAndRaisesBoth()
    {
        var constituent = new IndexConstituent { TrendCloses = new[] { 1.0, 2.0 } };
        var raised = TrackChanges(constituent);

        constituent.TrendCloses = null!;

        Assert.IsNotNull(constituent.TrendCloses);
        Assert.AreEqual(0, constituent.TrendCloses.Count);
        Assert.IsFalse(constituent.HasTrend);
        CollectionAssert.AreEquivalent(
            new[] { nameof(IndexConstituent.TrendCloses), nameof(IndexConstituent.HasTrend) },
            raised);
    }

    [TestMethod]
    public void TrendCloses_ReassignIdenticalValues_RaisesNothing()
    {
        var closes = new[] { 4.0, 5.0, 6.0 };
        var constituent = new IndexConstituent { TrendCloses = closes };
        var raised = TrackChanges(constituent);

        constituent.TrendCloses = closes;                    // same reference
        constituent.TrendCloses = new[] { 4.0, 5.0, 6.0 };   // same values, new list

        Assert.AreEqual(0, raised.Count);

        // Actually different values still raise for both properties.
        constituent.TrendCloses = new[] { 4.0, 5.0, 7.0 };
        CollectionAssert.AreEquivalent(
            new[] { nameof(IndexConstituent.TrendCloses), nameof(IndexConstituent.HasTrend) },
            raised);
    }

    [TestMethod]
    public void TrendCloses_Setter_StoresADefensiveCopy()
    {
        // The setter must snapshot the assigned values: a caller mutating its
        // list in place changes neither the stored trend nor the notifications,
        // and reassigning the same (edited) reference is still detected as a
        // change instead of being swallowed by the reference-equality fast path.
        var shared = new List<double> { 1.0, 2.0 };
        var constituent = new IndexConstituent { TrendCloses = shared };

        Assert.IsFalse(ReferenceEquals(constituent.TrendCloses, shared));

        var raised = TrackChanges(constituent);
        shared.Add(3.0);

        Assert.AreEqual(2, constituent.TrendCloses.Count);
        Assert.IsTrue(constituent.TrendCloses.SequenceEqual(new[] { 1.0, 2.0 }));
        Assert.AreEqual(0, raised.Count);

        constituent.TrendCloses = shared;

        Assert.AreEqual(3, constituent.TrendCloses.Count);
        Assert.IsTrue(constituent.TrendCloses.SequenceEqual(new[] { 1.0, 2.0, 3.0 }));
        CollectionAssert.AreEquivalent(
            new[] { nameof(IndexConstituent.TrendCloses), nameof(IndexConstituent.HasTrend) },
            raised);
    }

    [TestMethod]
    public void HasTrend_TrueOnlyWithTwoOrMoreCloses()
    {
        var constituent = new IndexConstituent { TrendCloses = new[] { 1.0 } };
        Assert.IsFalse(constituent.HasTrend);

        constituent.TrendCloses = new[] { 1.0, 2.0 };
        Assert.IsTrue(constituent.HasTrend);

        constituent.TrendCloses = Array.Empty<double>();
        Assert.IsFalse(constituent.HasTrend);
    }

    // ------------------------------------------------------- CopyFrom / Clone

    [TestMethod]
    public void CopyFrom_PreservesTrendCloses()
    {
        var source = new IndexConstituent { TrendCloses = new[] { 10.0, 11.0, 12.0 } };
        var target = new IndexConstituent();

        target.CopyFrom(source);

        Assert.IsTrue(target.TrendCloses.SequenceEqual(new[] { 10.0, 11.0, 12.0 }));
        Assert.IsTrue(target.HasTrend);
    }

    [TestMethod]
    public void CopyFrom_UnchangedTrend_RaisesNothing()
    {
        // Quote sync copies on every refresh; identical trend values must not
        // re-raise (the same contract as every other CopyFrom field).
        var source = new IndexConstituent { TrendCloses = new[] { 1.0, 2.0, 3.0 } };
        var target = new IndexConstituent { TrendCloses = new[] { 1.0, 2.0, 3.0 } };
        var raised = TrackChanges(target);

        target.CopyFrom(source);

        Assert.AreEqual(0, raised.Count);
        Assert.IsTrue(target.TrendCloses.SequenceEqual(new[] { 1.0, 2.0, 3.0 }));
    }

    [TestMethod]
    public void CopyFrom_TrendlessSyncSource_PreservesTargetTrend()
    {
        // HeavyweightSync refreshes bound rows from quote-only projections
        // (ApplyQuotes/ApplyIndexSnapshot) that carry no trend closes; copying
        // their empty trend would blank the row's sparkline (and raise for it)
        // on every quote refresh.
        var target = new IndexConstituent { TrendCloses = new[] { 10.0, 11.0, 12.0 } };
        var raised = TrackChanges(target);

        target.CopyFrom(new IndexConstituent { Rank = 2, ChangePercent = 0.75 });

        Assert.AreEqual(2, target.Rank);
        Assert.AreEqual((double?)0.75, target.ChangePercent);
        Assert.IsTrue(target.TrendCloses.SequenceEqual(new[] { 10.0, 11.0, 12.0 }));
        Assert.IsTrue(target.HasTrend);
        CollectionAssert.DoesNotContain(raised, nameof(IndexConstituent.TrendCloses));
        CollectionAssert.DoesNotContain(raised, nameof(IndexConstituent.HasTrend));

        // A lone close is as useless as none for the sparkline, so it must
        // not clobber the populated trend either.
        var quiet = TrackChanges(target);
        target.CopyFrom(new IndexConstituent { TrendCloses = new[] { 30.0 } });

        Assert.IsTrue(target.TrendCloses.SequenceEqual(new[] { 10.0, 11.0, 12.0 }));
        Assert.IsTrue(target.HasTrend);
        CollectionAssert.DoesNotContain(quiet, nameof(IndexConstituent.TrendCloses));
        CollectionAssert.DoesNotContain(quiet, nameof(IndexConstituent.HasTrend));

        // A snapshot-clone source that does carry closes still transfers its
        // trend over the preserved one (SnapshotCopies clones rows this way).
        var snapshotClone = new IndexConstituent { TrendCloses = new[] { 20.0, 21.0, 22.0 } }.Clone();
        target.CopyFrom(snapshotClone);

        Assert.IsTrue(target.TrendCloses.SequenceEqual(new[] { 20.0, 21.0, 22.0 }));
        Assert.IsTrue(target.HasTrend);
        CollectionAssert.Contains(raised, nameof(IndexConstituent.TrendCloses));
        CollectionAssert.Contains(raised, nameof(IndexConstituent.HasTrend));
    }

    [TestMethod]
    public void Clone_PreservesTrendCloses()
    {
        var original = new IndexConstituent { TrendCloses = new[] { 5.0, 6.0, 7.0 } };

        var clone = original.Clone();

        Assert.IsTrue(clone.TrendCloses.SequenceEqual(new[] { 5.0, 6.0, 7.0 }));
        Assert.IsTrue(clone.HasTrend);
    }

    [TestMethod]
    public void Clone_TrendIsIndependentOfTheSource()
    {
        var original = new IndexConstituent { TrendCloses = new[] { 5.0, 6.0, 7.0 } };
        var clone = original.Clone();
        Assert.IsFalse(ReferenceEquals(clone.TrendCloses, original.TrendCloses));

        // Replacing the source's trend leaves the clone untouched.
        original.TrendCloses = new[] { 99.0 };
        Assert.IsTrue(clone.TrendCloses.SequenceEqual(new[] { 5.0, 6.0, 7.0 }));

        // The copy never aliases the source's mutable list, so in-place edits
        // of the original list cannot leak into a copy either.
        var shared = new List<double> { 1.0, 2.0 };
        var holder = new IndexConstituent { TrendCloses = shared };
        var holderCopy = new IndexConstituent();
        holderCopy.CopyFrom(holder);
        shared.Add(3.0);

        Assert.AreEqual(2, holderCopy.TrendCloses.Count);
        Assert.IsTrue(holderCopy.TrendCloses.SequenceEqual(new[] { 1.0, 2.0 }));
    }

    // ------------------------------------------------------------ Sparkline DPs

    // FrameworkElement construction requires an STA thread (InputManager);
    // STATestMethod gives this method one.
    [STATestMethod]
    public void Sparkline_DependencyProperties_DefaultAndAssignable()
    {
        var sparkline = new Sparkline();

        Assert.IsNotNull(sparkline.Values);
        Assert.AreEqual(0, sparkline.Values.Count);
        Assert.IsNull(sparkline.Stroke);

        sparkline.Values = new[] { 1.0, 2.0 };
        sparkline.Stroke = new SolidColorBrush(Color.FromRgb(0x35, 0xC7, 0x8A));

        Assert.AreEqual(2, sparkline.Values.Count);
        Assert.IsInstanceOfType(sparkline.Stroke, typeof(SolidColorBrush));
    }

    // ---------------------------------------------- Sparkline normalization

    [TestMethod]
    public void BuildPoints_NullOrEmptyValues_ReturnsNoPoints()
    {
        Assert.AreEqual(0, Sparkline.BuildPoints(null, 100, 50).Count);
        Assert.AreEqual(0, Sparkline.BuildPoints(Array.Empty<double>(), 100, 50).Count);
    }

    [TestMethod]
    public void BuildPoints_TooFewOrNoFiniteValues_ReturnsNoPoints()
    {
        // Fewer than two valid points renders blank.
        Assert.AreEqual(0, Sparkline.BuildPoints(new[] { 1.0 }, 100, 50).Count);
        Assert.AreEqual(0, Sparkline.BuildPoints(new[] { double.NaN, 1.0 }, 100, 50).Count);
        Assert.AreEqual(0, Sparkline.BuildPoints(
            new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity }, 100, 50).Count);
    }

    [TestMethod]
    public void BuildPoints_TooSmallPlotArea_ReturnsNoPoints()
    {
        // The 2 px inset leaves no plot area at 4 px or below, and
        // non-finite sizes are rejected like non-finite values.
        Assert.AreEqual(0, Sparkline.BuildPoints(new[] { 1.0, 2.0 }, 4, 50).Count);
        Assert.AreEqual(0, Sparkline.BuildPoints(new[] { 1.0, 2.0 }, 100, 4).Count);
        Assert.AreEqual(0, Sparkline.BuildPoints(new[] { 1.0, 2.0 }, double.NaN, 50).Count);
    }

    [TestMethod]
    public void BuildPoints_FiltersNonFiniteValuesAndNormalizes()
    {
        // Inset 2 px: X spans 2..98 over the three finite closes, Y maps the
        // range 1..9 onto 48..2 (oldest first).
        var points = Sparkline.BuildPoints(new[] { 1.0, double.NaN, 5.0, double.PositiveInfinity, 9.0 }, 100, 50);

        Assert.AreEqual(3, points.Count);
        Assert.AreEqual(2.0, points[0].X, 0.0001);
        Assert.AreEqual(48.0, points[0].Y, 0.0001);
        Assert.AreEqual(50.0, points[1].X, 0.0001);
        Assert.AreEqual(25.0, points[1].Y, 0.0001);
        Assert.AreEqual(98.0, points[2].X, 0.0001);
        Assert.AreEqual(2.0, points[2].Y, 0.0001);
    }

    [TestMethod]
    public void BuildPoints_FlatSeries_DrawsMidline()
    {
        var points = Sparkline.BuildPoints(new[] { 4.0, 4.0, 4.0 }, 100, 50);

        Assert.AreEqual(3, points.Count);
        Assert.AreEqual(25.0, points[0].Y, 0.0001);
        Assert.AreEqual(25.0, points[1].Y, 0.0001);
        Assert.AreEqual(25.0, points[2].Y, 0.0001);
        Assert.AreEqual(2.0, points[0].X, 0.0001);
        Assert.AreEqual(98.0, points[2].X, 0.0001);
    }

    [TestMethod]
    public void BuildPoints_XIsIndependentOfValueRange()
    {
        // X positions depend only on the point count, not on the prices.
        var wide = Sparkline.BuildPoints(new[] { 0.0, 10.0 }, 100, 50);
        var narrow = Sparkline.BuildPoints(new[] { 5.0, 6.0 }, 100, 50);

        Assert.AreEqual(wide[0].X, narrow[0].X, 0.0001);
        Assert.AreEqual(wide[1].X, narrow[1].X, 0.0001);

        // A 0.0->10.0 climb spans the full plot height; a 5.0->6.0 climb
        // also fills the plot because Y is normalized independently.
        Assert.AreEqual(48.0, wide[0].Y, 0.0001);
        Assert.AreEqual(2.0, wide[1].Y, 0.0001);
        Assert.AreEqual(48.0, narrow[0].Y, 0.0001);
        Assert.AreEqual(2.0, narrow[1].Y, 0.0001);
    }
}
