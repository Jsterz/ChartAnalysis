using System;
using System.Collections.Generic;
using System.Windows;
using ChartAnalysis.Controls;
using ChartAnalysis.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class ChartPainterZoomTests
{
    // bounds (0,0,316,200): plotLeft=6, plotRight=260, plotTop=6, plotBottom=182,
    // plotWidth=254, plotHeight=176.
    private static readonly Rect Bounds = new(0, 0, 316, 200);
    private const double PlotLeft = 6;
    private const double PlotTop = 6;

    [TestMethod]
    public void Window_SlotWidth16_Shows15BarsAndPansByOffset()
    {
        var window = ChartPainter.GetWindow(60, 254, 0, 16);
        Assert.AreEqual(15, window.Visible);
        Assert.AreEqual(254.0 / 15, window.Slot, 1e-12);
        Assert.AreEqual(45, window.MaxOffset);
        Assert.AreEqual(45, window.Start);

        var standard = ChartPainter.GetWindow(60, 254, 0);
        Assert.AreEqual(31, standard.Visible);
        Assert.AreEqual(ChartPainter.DefaultSlotWidth, ChartPainter.MinSlotWidth, 1e-12);
    }

    [TestMethod]
    public void Window_MaxVisibleCandles_CapsZoomedOutWindowAt200()
    {
        var latest = ChartPainter.GetWindow(1000, 1000, 0, ChartPainter.MinZoomSlotWidth);
        Assert.AreEqual(200, ChartPainter.MaxVisibleCandles);
        Assert.AreEqual(200, latest.Visible);
        Assert.AreEqual(800, latest.MaxOffset);
        Assert.AreEqual(800, latest.Start);
        Assert.AreEqual(5, latest.Slot, 1e-12);

        var panned = ChartPainter.GetWindow(1000, 1000, 100, ChartPainter.MinZoomSlotWidth);
        Assert.AreEqual(700, panned.Start);
        Assert.AreEqual(200, panned.Visible);

        var clamped = ChartPainter.GetWindow(1000, 1000, 5000, ChartPainter.MinZoomSlotWidth);
        Assert.AreEqual(0, clamped.Start);
        Assert.AreEqual(800, clamped.Offset);
    }

    [TestMethod]
    public void ZoomSlotWidth_ScalesStepsAndClamps()
    {
        Assert.AreEqual(10, ChartPainter.ZoomSlotWidth(8, 120), 1e-12);
        Assert.AreEqual(6.4, ChartPainter.ZoomSlotWidth(8, -120), 1e-12);
        Assert.AreEqual(8, ChartPainter.ZoomSlotWidth(8, 0), 1e-12);

        Assert.AreEqual(64, ChartPainter.ZoomSlotWidth(64, 120), 1e-12);
        Assert.AreEqual(2, ChartPainter.ZoomSlotWidth(2, -120), 1e-12);

        Assert.AreEqual(ChartPainter.DefaultSlotWidth, ChartPainter.ZoomSlotWidth(0, 120), 1e-12);
        Assert.AreEqual(ChartPainter.DefaultSlotWidth, ChartPainter.ZoomSlotWidth(-4, 120), 1e-12);
        Assert.AreEqual(ChartPainter.DefaultSlotWidth, ChartPainter.ZoomSlotWidth(double.NaN, 120), 1e-12);
    }

    [TestMethod]
    public void ZoomVertical_ScalesStepsAndClamps()
    {
        Assert.AreEqual(1.25, ChartPainter.ZoomVertical(1, 120), 1e-12);
        Assert.AreEqual(8, ChartPainter.ZoomVertical(8, 120), 1e-12);
        Assert.AreEqual(0.25, ChartPainter.ZoomVertical(0.25, -120), 1e-12);
        Assert.AreEqual(1, ChartPainter.ZoomVertical(0, 120), 1e-12);
        Assert.AreEqual(1, ChartPainter.ZoomVertical(double.NaN, 120), 1e-12);
    }

    [TestMethod]
    public void ApplyVerticalZoom_KeepsCentreAndScalesHalfRange()
    {
        var range = new ChartPainter.PriceRange(100, 120);

        var zoomIn = ChartPainter.ApplyVerticalZoom(range, 2);
        Assert.AreEqual(105, zoomIn.Min, 1e-12);
        Assert.AreEqual(115, zoomIn.Max, 1e-12);

        var zoomOut = ChartPainter.ApplyVerticalZoom(range, 0.5);
        Assert.AreEqual(90, zoomOut.Min, 1e-12);
        Assert.AreEqual(130, zoomOut.Max, 1e-12);

        Assert.AreEqual(range, ChartPainter.ApplyVerticalZoom(range, 1));
        Assert.AreEqual(range, ChartPainter.ApplyVerticalZoom(range, double.NaN));
        Assert.AreEqual(range, ChartPainter.ApplyVerticalZoom(range, 0));
    }

    [TestMethod]
    public void HitTestZoomTarget_ClassifiesGutterPlotAndAxis()
    {
        Assert.AreEqual(ChartPainter.ChartZoomTarget.ValueAxis, ChartPainter.HitTestZoomTarget(Bounds, new Point(280, 100)));
        Assert.AreEqual(ChartPainter.ChartZoomTarget.TimeAxis, ChartPainter.HitTestZoomTarget(Bounds, new Point(100, 100)));
        Assert.AreEqual(ChartPainter.ChartZoomTarget.None, ChartPainter.HitTestZoomTarget(Bounds, new Point(2, 100)));
        Assert.AreEqual(ChartPainter.ChartZoomTarget.None, ChartPainter.HitTestZoomTarget(Bounds, new Point(100, 195)));
        Assert.AreEqual(ChartPainter.ChartZoomTarget.None, ChartPainter.HitTestZoomTarget(Bounds, new Point(300, 195)));
    }

    [TestMethod]
    public void Crosshair_WithSlotWidth_MapsLeftEdgeToStartBar()
    {
        // Bars 0..59 have Low=100+i, High=110+i. Slot 16 shows bars 45..59.
        var data = CreateData(CreateBars(60));

        Assert.IsTrue(ChartPainter.TryComputeCrosshair(
            data, Bounds, null, new Point(PlotLeft, 94), out var left, slotWidth: 16));
        Assert.AreEqual(45, left.BarIndex);
        Assert.AreEqual(PlotLeft + (0.5 * (254.0 / 15)), left.BarX, 1e-9);
    }

    [TestMethod]
    public void Crosshair_WithVerticalZoom_MapsPlotTopToZoomedMax()
    {
        // Default window bars 29..59: raw range [129, 169], 4% padding 1.6 -> [127.4, 170.6],
        // centre 149, half 21.6. Vertical zoom 2 -> half 10.8 -> [138.2, 159.8].
        var data = CreateData(CreateBars(60));

        Assert.IsTrue(ChartPainter.TryComputeCrosshair(
            data, Bounds, null, new Point(100, PlotTop), out var top, verticalZoom: 2));
        Assert.AreEqual(159.8, top.Price, 1e-9);
        Assert.AreEqual(PlotTop, top.PriceY, 1e-9);

        Assert.IsTrue(ChartPainter.TryComputeCrosshair(
            data, Bounds, null, new Point(100, 94), out var mid, verticalZoom: 2));
        Assert.AreEqual(149, mid.Price, 1e-9);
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
