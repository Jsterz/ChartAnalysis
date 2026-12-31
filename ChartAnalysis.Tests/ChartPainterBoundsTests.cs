using System;
using System.Collections.Generic;
using System.Windows;
using ChartAnalysis.Controls;
using ChartAnalysis.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class ChartPainterBoundsTests
{
    // bounds (0,0,316,200): plotLeft=6, plotRight=260, plotTop=6, plotBottom=182,
    // plotWidth=254, plotHeight=176.
    private static readonly Rect Bounds = new(0, 0, 316, 200);
    private const double PlotTop = 6;

    [TestMethod]
    public void PriceRange_EmaBelowBarRange_WidensRange()
    {
        // Bars [90, 110], EMA 50 = 80 -> raw [80, 110], 4% padding 1.2 -> [78.8, 111.2].
        var data = CreateData(CreateFlatBars(4, 90, 110), showMovingAverages: true, ema50: 80);

        Assert.IsTrue(ChartPainter.TryComputePriceRange(data, Bounds, out var range));
        Assert.AreEqual(78.8, range.Min, 1e-9);
        Assert.AreEqual(111.2, range.Max, 1e-9);
    }

    [TestMethod]
    public void PriceRange_EmaInsideBarRange_LeavesRangeUnchanged()
    {
        // Bars [90, 110], all EMAs inside -> raw [90, 110], 4% padding 0.8 -> [89.2, 110.8].
        var data = CreateData(
            CreateFlatBars(4, 90, 110),
            showMovingAverages: true,
            ema5: 100,
            ema20: 105,
            ema50: 95,
            ema200: 100);

        Assert.IsTrue(ChartPainter.TryComputePriceRange(data, Bounds, out var range));
        Assert.AreEqual(89.2, range.Min, 1e-9);
        Assert.AreEqual(110.8, range.Max, 1e-9);
    }

    [TestMethod]
    public void PriceRange_ShowMovingAveragesFalse_IgnoresEmaValues()
    {
        var data = CreateData(CreateFlatBars(4, 90, 110), showMovingAverages: false, ema50: 80);

        Assert.IsTrue(ChartPainter.TryComputePriceRange(data, Bounds, out var range));
        Assert.AreEqual(89.2, range.Min, 1e-9);
        Assert.AreEqual(110.8, range.Max, 1e-9);
    }

    [TestMethod]
    public void Crosshair_AtPlotTop_ReturnsEmaWidenedMaxPrice()
    {
        var data = CreateData(CreateFlatBars(4, 90, 110), showMovingAverages: true, ema50: 80);

        Assert.IsTrue(ChartPainter.TryComputeCrosshair(data, Bounds, null, new Point(100, PlotTop), out var info));
        Assert.AreEqual(111.2, info.Price, 1e-9);
        Assert.AreEqual(PlotTop, info.PriceY, 1e-9);
        Assert.AreEqual("111.2", info.PriceLabel);
    }

    private static IReadOnlyList<PriceBar> CreateFlatBars(int count, double low, double high)
    {
        var start = new DateTime(2026, 9, 1, 0, 0, 0);
        var bars = new PriceBar[count];
        for (var i = 0; i < count; i++)
        {
            bars[i] = new PriceBar(start.AddDays(i), (low + high) / 2, high, low, (low + high) / 2, 1000);
        }

        return bars;
    }

    private static ChartRenderData CreateData(
        IReadOnlyList<PriceBar> bars,
        bool showMovingAverages,
        double? ema5 = null,
        double? ema20 = null,
        double? ema50 = null,
        double? ema200 = null)
    {
        var series = new ChartSeries(
            "TEST",
            "Test",
            ChartTimeframe.ThreeMonths,
            bars,
            "Test",
            new DateTime(2026, 12, 30, 0, 0, 0, DateTimeKind.Utc),
            false,
            0);
        return new ChartRenderData(
            series,
            new ChartRenderOptions(showMovingAverages, false, false),
            Fill(bars.Count, ema5),
            Fill(bars.Count, ema20),
            Fill(bars.Count, ema50),
            Fill(bars.Count, ema200),
            Array.Empty<double?>(),
            Array.Empty<double?>(),
            Array.Empty<double?>(),
            Array.Empty<double?>());
    }

    private static double?[] Fill(int count, double? value)
    {
        if (value is null) return Array.Empty<double?>();
        var values = new double?[count];
        for (var i = 0; i < count; i++) values[i] = value;
        return values;
    }
}
