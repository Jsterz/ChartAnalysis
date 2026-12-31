using System;
using System.Collections.Generic;
using System.Windows;
using ChartAnalysis.Controls;
using ChartAnalysis.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class ChartViewportTests
{
    // bounds (0,0,316,200): plotLeft=6, plotRight=260, plotTop=6, plotBottom=182,
    // plotWidth=254, plotHeight=176.
    private static readonly Rect Bounds = new(0, 0, 316, 200);
    private const double PlotLeft = 6;
    private const double PlotRight = 260;
    private const double PlotTop = 6;
    private const double PlotBottom = 182;

    [TestMethod]
    public void Window_SixtyBarsAt254_Shows31BarsAndPansByOffset()
    {
        const double plotWidth = 254;
        const double expectedSlot = 254.0 / 31;

        var latest = ChartPainter.GetWindow(60, plotWidth, 0);
        Assert.AreEqual(31, latest.Visible);
        Assert.AreEqual(29, latest.Start);
        Assert.AreEqual(29, latest.MaxOffset);
        Assert.AreEqual(0, latest.Offset);
        Assert.AreEqual(expectedSlot, latest.Slot, 1e-12);

        var panned = ChartPainter.GetWindow(60, plotWidth, 10);
        Assert.AreEqual(31, panned.Visible);
        Assert.AreEqual(19, panned.Start);
        Assert.AreEqual(10, panned.Offset);
        Assert.AreEqual(expectedSlot, panned.Slot, 1e-12);

        var clampedHigh = ChartPainter.GetWindow(60, plotWidth, 999);
        Assert.AreEqual(29, clampedHigh.MaxOffset);
        Assert.AreEqual(29, clampedHigh.Offset);
        Assert.AreEqual(0, clampedHigh.Start);

        var clampedLow = ChartPainter.GetWindow(60, plotWidth, -5);
        Assert.AreEqual(0, clampedLow.Offset);
        Assert.AreEqual(29, clampedLow.Start);
    }

    [TestMethod]
    public void Window_FewerBarsThanCapacity_ShowsAllBarsWithNoOffset()
    {
        var window = ChartPainter.GetWindow(10, 254, 7);
        Assert.AreEqual(10, window.Visible);
        Assert.AreEqual(25.4, window.Slot, 1e-12);
        Assert.AreEqual(0, window.MaxOffset);
        Assert.AreEqual(0, window.Offset);
        Assert.AreEqual(0, window.Start);
    }

    [TestMethod]
    public void Window_EmptyInputsReturnZeroWindow()
    {
        Assert.AreEqual(new ChartPainter.ChartWindow(0, 0, 0, 0, 0), ChartPainter.GetWindow(0, 254, 0));
        Assert.AreEqual(new ChartPainter.ChartWindow(0, 0, 0, 0, 0), ChartPainter.GetWindow(60, 0, 0));
    }

    [TestMethod]
    public void PlotGeometry_UsesInsetsAndGutter()
    {
        Assert.AreEqual(254, ChartPainter.PlotWidth(316), 1e-12);
        Assert.AreEqual(0, ChartPainter.PlotWidth(50), 1e-12);
        Assert.AreEqual(new Rect(6, 6, 254, 176), ChartPainter.GetPlotBounds(Bounds));
    }

    [TestMethod]
    public void OffsetAfterDrag_MovesAndClamps()
    {
        const double slot = 254.0 / 31;
        const int maxOffset = 29;

        // Dragging right (positive deltaX) moves to older bars and increases the offset.
        Assert.AreEqual(5, ChartPainter.OffsetAfterDrag(2, slot * 3, slot, maxOffset));
        Assert.AreEqual(3, ChartPainter.OffsetAfterDrag(5, -slot * 2, slot, maxOffset));
        Assert.AreEqual(maxOffset, ChartPainter.OffsetAfterDrag(20, slot * 100, slot, maxOffset));
        Assert.AreEqual(0, ChartPainter.OffsetAfterDrag(5, -slot * 100, slot, maxOffset));

        // Midpoint rounding goes away from zero.
        Assert.AreEqual(3, ChartPainter.OffsetAfterDrag(0, 25, 10, maxOffset));

        // Zero/invalid slot returns the clamped start offset.
        Assert.AreEqual(5, ChartPainter.OffsetAfterDrag(5, 100, 0, maxOffset));
        Assert.AreEqual(maxOffset, ChartPainter.OffsetAfterDrag(999, 100, 0, maxOffset));
        Assert.AreEqual(0, ChartPainter.OffsetAfterDrag(-4, 100, 0, maxOffset));
        Assert.AreEqual(5, ChartPainter.OffsetAfterDrag(5, 100, double.NaN, maxOffset));
    }

    [TestMethod]
    public void Crosshair_WithOffsetMapsEdgesAndPriceToWindow()
    {
        // Bars 0..59 have Low=100+i, High=110+i. Offset 10 shows bars 19..49:
        // raw range [119, 159], 4% padding 1.6 -> [117.4, 160.6].
        var data = CreateData(CreateBars(60));
        var slot = 254.0 / 31;

        Assert.IsTrue(ChartPainter.TryComputeCrosshair(
            data, Bounds, null, new Point(PlotLeft, 94), out var left, offsetFromLatest: 10));
        Assert.AreEqual(19, left.BarIndex);
        Assert.AreEqual(PlotLeft + (0.5 * slot), left.BarX, 1e-9);

        Assert.IsTrue(ChartPainter.TryComputeCrosshair(
            data, Bounds, null, new Point(PlotRight, 94), out var right, offsetFromLatest: 10));
        Assert.AreEqual(49, right.BarIndex);
        Assert.AreEqual(PlotLeft + (30.5 * slot), right.BarX, 1e-9);

        Assert.IsTrue(ChartPainter.TryComputeCrosshair(
            data, Bounds, null, new Point(100, PlotTop), out var top, offsetFromLatest: 10));
        Assert.AreEqual(160.6, top.Price, 1e-9);
        Assert.AreEqual(PlotTop, top.PriceY, 1e-9);
        Assert.AreEqual("160.6", top.PriceLabel);

        Assert.IsTrue(ChartPainter.TryComputeCrosshair(
            data, Bounds, null, new Point(100, PlotBottom), out var bottom, offsetFromLatest: 10));
        Assert.AreEqual(117.4, bottom.Price, 1e-9);
        Assert.AreEqual(PlotBottom, bottom.PriceY, 1e-9);
        Assert.AreEqual("117.4", bottom.PriceLabel);

        Assert.IsTrue(ChartPainter.TryComputeCrosshair(
            data, Bounds, null, new Point(100, 94), out var mid, offsetFromLatest: 10));
        Assert.AreEqual(139.0, mid.Price, 1e-9);
    }

    [TestMethod]
    public void PriceRange_WithOffsetMatchesWindowAndDiffersFromLatest()
    {
        var data = CreateData(CreateBars(60));

        Assert.IsTrue(ChartPainter.TryComputePriceRange(data, Bounds, out var panned, offsetFromLatest: 10));
        Assert.AreEqual(117.4, panned.Min, 1e-9);
        Assert.AreEqual(160.6, panned.Max, 1e-9);

        Assert.IsTrue(ChartPainter.TryComputePriceRange(data, Bounds, out var latest));
        Assert.AreEqual(127.4, latest.Min, 1e-9);
        Assert.AreEqual(170.6, latest.Max, 1e-9);

        Assert.AreNotEqual(latest.Min, panned.Min);
        Assert.AreNotEqual(latest.Max, panned.Max);
    }

    private static IReadOnlyList<PriceBar> CreateBars(int count)
    {
        var start = new DateTime(2026, 9, 1, 0, 0, 0);
        var bars = new PriceBar[count];
        for (var i = 0; i < count; i++)
        {
            var low = 100 + i;
            var high = 110 + i;
            bars[i] = new PriceBar(start.AddDays(i), (low + high) / 2, high, low, (low + high) / 2, 1000);
        }

        return bars;
    }

    private static ChartRenderData CreateData(IReadOnlyList<PriceBar> bars)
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
            new ChartRenderOptions(false, false, false),
            Array.Empty<double?>(),
            Array.Empty<double?>(),
            Array.Empty<double?>(),
            Array.Empty<double?>(),
            Array.Empty<double?>(),
            Array.Empty<double?>(),
            Array.Empty<double?>(),
            Array.Empty<double?>());
    }
}
