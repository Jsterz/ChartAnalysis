using System;
using System.Collections.Generic;
using ChartAnalysis.Controls;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class ChartPriceTicksTests
{
    private static void AssertTicks(double min, double max, params double[] expected)
    {
        var ticks = ChartPainter.PriceTicks(min, max);
        Assert.AreEqual(expected.Length, ticks.Count, $"tick count for [{min}, {max}]");
        for (var i = 0; i < expected.Length; i++)
        {
            Assert.AreEqual(expected[i], ticks[i], 1e-9, $"tick {i} for [{min}, {max}]");
        }

        if (max - min >= 2)
        {
            foreach (var tick in ticks)
            {
                Assert.AreEqual(Math.Round(tick), tick, 1e-9, $"tick {tick} should be a whole number");
            }
        }
    }

    [TestMethod]
    public void PriceTicks_HsiRange_Uses250Step()
    {
        AssertTicks(21588, 24998, 22000, 22500, 23000, 23500, 24000, 24500);
    }

    [TestMethod]
    public void PriceTicks_WideRange_Uses10Step()
    {
        AssertTicks(70, 130, 70, 80, 90, 100, 110, 120, 130);
    }

    [TestMethod]
    public void PriceTicks_MediumRange_Uses5Step()
    {
        AssertTicks(90, 110, 90, 95, 100, 105, 110);
    }

    [TestMethod]
    public void PriceTicks_NarrowRange_Uses2Step()
    {
        AssertTicks(95, 105, 96, 98, 100, 102, 104);
    }

    [TestMethod]
    public void PriceTicks_SpanTwo_UsesWholeStepNotQuarter()
    {
        AssertTicks(10, 12, 10, 11, 12);
    }

    [TestMethod]
    public void PriceTicks_SpanTwoPointFive_UsesWholeStep()
    {
        AssertTicks(100, 102.5, 100, 101, 102);
    }

    [TestMethod]
    public void PriceTicks_SubTwoSpan_AllowsFractionalStep()
    {
        AssertTicks(0.5, 1.2, 0.5, 0.6, 0.7, 0.8, 0.9, 1.0, 1.1, 1.2);
    }

    [TestMethod]
    public void PriceTicks_InvalidInputs_ReturnEmpty()
    {
        AssertEmpty(ChartPainter.PriceTicks(5, 5));
        AssertEmpty(ChartPainter.PriceTicks(10, 5));
        AssertEmpty(ChartPainter.PriceTicks(double.NaN, 10));
        AssertEmpty(ChartPainter.PriceTicks(0, 10, targetCount: 1));
    }

    private static void AssertEmpty(IReadOnlyList<double> ticks)
    {
        Assert.IsNotNull(ticks);
        Assert.AreEqual(0, ticks.Count);
    }
}
