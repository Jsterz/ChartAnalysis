using ChartAnalysis.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class HeavyweightBreadthTests
{
    private static IndexConstituent Row(double? change) => new() { ChangePercent = change };

    [TestMethod]
    public void From_Boundaries_AreBucketedCorrectly()
    {
        var breadth = HeavyweightBreadth.From(new[]
        {
            Row(-2),
            Row(-1.99),
            Row(0),
            Row(1.99),
            Row(2),
        });

        Assert.AreEqual(1, breadth.Down2);
        Assert.AreEqual(1, breadth.Down);
        Assert.AreEqual(2, breadth.Up);
        Assert.AreEqual(1, breadth.Up2);
    }

    [TestMethod]
    public void From_IgnoresNullAndNonFiniteValues()
    {
        var breadth = HeavyweightBreadth.From(new[]
        {
            Row(null),
            Row(double.NaN),
            Row(double.PositiveInfinity),
            Row(double.NegativeInfinity),
            Row(-3),
        });

        Assert.AreEqual(1, breadth.Down2);
        Assert.AreEqual(0, breadth.Down);
        Assert.AreEqual(0, breadth.Up);
        Assert.AreEqual(0, breadth.Up2);
    }

    [TestMethod]
    public void From_EmptyInput_ReturnsZeros()
    {
        var breadth = HeavyweightBreadth.From(Array.Empty<IndexConstituent>());

        Assert.AreEqual(0, breadth.Down2);
        Assert.AreEqual(0, breadth.Down);
        Assert.AreEqual(0, breadth.Up);
        Assert.AreEqual(0, breadth.Up2);
        Assert.AreEqual(0, breadth.Total);
    }

    [TestMethod]
    public void From_NullInput_ThrowsArgumentNullException()
    {
        Assert.ThrowsException<ArgumentNullException>(() => HeavyweightBreadth.From(null!));
    }

    [TestMethod]
    public void ComputedCounts_SumBuckets()
    {
        var breadth = new HeavyweightBreadth(Down2: 2, Down: 3, Up: 4, Up2: 5);

        Assert.AreEqual(5, breadth.DownCount);
        Assert.AreEqual(9, breadth.UpCount);
        Assert.AreEqual(14, breadth.Total);
    }
}
