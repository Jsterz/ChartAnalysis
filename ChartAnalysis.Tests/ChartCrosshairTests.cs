using System;
using System.Collections.Generic;
using System.Windows;
using ChartAnalysis.Controls;
using ChartAnalysis.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class ChartCrosshairTests
{
    // bounds (0,0,300,200): plotLeft=6, plotRight=244, plotTop=6, plotBottom=182,
    // plotWidth=238, plotHeight=176.
    private static readonly Rect Bounds = new(0, 0, 300, 200);
    private const double PlotLeft = 6;
    private const double PlotRight = 244;
    private const double PlotTop = 6;
    private const double PlotBottom = 182;

    [TestMethod]
    public void Price_CursorTopMiddleBottomMapsToMaxMidMinWithLabels()
    {
        var data = CreateData(CreateBars(4, 90, 110, intraday: false, new DateTime(2026, 12, 1, 9, 30, 0)), intraday: false);

        // Padded range over [90, 110]: 4% of 20 = 0.8 -> [89.2, 110.8].
        Assert.IsTrue(ChartPainter.TryComputeCrosshair(data, Bounds, null, new Point(100, PlotTop), out var top));
        Assert.AreEqual(110.8, top.Price, 1e-9);
        Assert.AreEqual(PlotTop, top.PriceY, 1e-9);
        Assert.AreEqual("110.8", top.PriceLabel);

        Assert.IsTrue(ChartPainter.TryComputeCrosshair(data, Bounds, null, new Point(100, 94), out var mid));
        Assert.AreEqual(100, mid.Price, 1e-9);
        Assert.AreEqual(94, mid.PriceY, 1e-9);
        Assert.AreEqual("100", mid.PriceLabel);

        Assert.IsTrue(ChartPainter.TryComputeCrosshair(data, Bounds, null, new Point(100, PlotBottom), out var bottom));
        Assert.AreEqual(89.2, bottom.Price, 1e-9);
        Assert.AreEqual(PlotBottom, bottom.PriceY, 1e-9);
        Assert.AreEqual("89.2", bottom.PriceLabel);
    }

    [TestMethod]
    public void Bars_LeftAndRightPlotEdgesMapToFirstAndLastVisibleBars()
    {
        var data = CreateData(CreateBars(10, 90, 110, intraday: false, new DateTime(2026, 12, 1, 9, 30, 0)), intraday: false);
        var slot = (PlotRight - PlotLeft) / 10.0;

        Assert.IsTrue(ChartPainter.TryComputeCrosshair(data, Bounds, null, new Point(PlotLeft, 94), out var left));
        Assert.AreEqual(0, left.BarIndex);
        Assert.AreEqual(PlotLeft + (0.5 * slot), left.BarX, 1e-9);

        Assert.IsTrue(ChartPainter.TryComputeCrosshair(data, Bounds, null, new Point(PlotRight, 94), out var right));
        Assert.AreEqual(9, right.BarIndex);
        Assert.AreEqual(PlotLeft + (9.5 * slot), right.BarX, 1e-9);
    }

    [TestMethod]
    public void Bars_TruncatedWindowMapsEdgesToLastVisibleBars()
    {
        var data = CreateData(CreateBars(400, 90, 110, intraday: false, new DateTime(2026, 12, 1, 9, 30, 0)), intraday: false);

        // 400 bars over plotWidth 238 with the 8 px minimum slot: only the last 29 bars are visible.
        var window = ChartPainter.GetWindow(400, PlotRight - PlotLeft, 0);
        Assert.AreEqual(29, window.Visible);
        Assert.AreEqual(371, window.Start);

        Assert.IsTrue(ChartPainter.TryComputeCrosshair(data, Bounds, null, new Point(PlotLeft, 94), out var left));
        Assert.AreEqual(window.Start, left.BarIndex);
        Assert.AreEqual(PlotLeft + (0.5 * window.Slot), left.BarX, 1e-9);

        Assert.IsTrue(ChartPainter.TryComputeCrosshair(data, Bounds, null, new Point(PlotRight, 94), out var right));
        Assert.AreEqual(399, right.BarIndex);
        Assert.AreEqual(PlotLeft + (28.5 * window.Slot), right.BarX, 1e-9);
    }

    [TestMethod]
    public void Hover_OutsidePricePaneReturnsFalse()
    {
        var data = CreateData(CreateBars(10, 90, 110, intraday: false, new DateTime(2026, 12, 1, 9, 30, 0)), intraday: false);

        // Right gutter.
        Assert.IsFalse(ChartPainter.TryComputeCrosshair(data, Bounds, null, new Point(PlotRight + 6, 94), out _));
        // Bottom time axis.
        Assert.IsFalse(ChartPainter.TryComputeCrosshair(data, Bounds, null, new Point(100, PlotBottom + 8), out _));
        // Left inset and top inset.
        Assert.IsFalse(ChartPainter.TryComputeCrosshair(data, Bounds, null, new Point(PlotLeft - 1, 94), out _));
        Assert.IsFalse(ChartPainter.TryComputeCrosshair(data, Bounds, null, new Point(100, PlotTop - 1), out _));

        // RSI pane: plotHeight 176, rsiHeight max(30, 22.88) = 30, priceBottom = 6 + 146 = 152.
        var rsi = new double?[10];
        for (var i = 0; i < rsi.Length; i++) rsi[i] = 50;
        var withRsi = CreateData(
            CreateBars(10, 90, 110, intraday: false, new DateTime(2026, 12, 1, 9, 30, 0)),
            intraday: false,
            showRsi: true,
            rsi: rsi);

        Assert.IsTrue(ChartPainter.TryComputeCrosshair(withRsi, Bounds, null, new Point(100, 150), out _));
        Assert.IsFalse(ChartPainter.TryComputeCrosshair(withRsi, Bounds, null, new Point(100, 153), out _));
        Assert.IsFalse(ChartPainter.TryComputeCrosshair(withRsi, Bounds, null, new Point(100, 175), out _));
    }

    [TestMethod]
    public void NullOrSingleBarDataReturnsFalse()
    {
        Assert.IsFalse(ChartPainter.TryComputeCrosshair(null, Bounds, null, new Point(100, 94), out _));

        var single = CreateData(CreateBars(1, 90, 110, intraday: false, new DateTime(2026, 12, 1, 9, 30, 0)), intraday: false);
        Assert.IsFalse(ChartPainter.TryComputeCrosshair(single, Bounds, null, new Point(100, 94), out _));
    }

    [TestMethod]
    public void FixedPriceRange_OverridesDataRange()
    {
        var data = CreateData(CreateBars(10, 90, 110, intraday: false, new DateTime(2026, 12, 1, 9, 30, 0)), intraday: false);
        var range = new ChartPainter.PriceRange(50, 150);

        Assert.IsTrue(ChartPainter.TryComputeCrosshair(data, Bounds, range, new Point(100, 94), out var mid));
        Assert.AreEqual(100, mid.Price, 1e-9);
        Assert.AreEqual("100", mid.PriceLabel);

        Assert.IsTrue(ChartPainter.TryComputeCrosshair(data, Bounds, range, new Point(100, PlotTop), out var top));
        Assert.AreEqual(150, top.Price, 1e-9);
        Assert.AreEqual("150", top.PriceLabel);

        Assert.IsTrue(ChartPainter.TryComputeCrosshair(data, Bounds, range, new Point(100, PlotBottom), out var bottom));
        Assert.AreEqual(50, bottom.Price, 1e-9);
        Assert.AreEqual("50", bottom.PriceLabel);
    }

    [TestMethod]
    public void TimeLabel_FormatsIntradayAndDailyDifferently()
    {
        var start = new DateTime(2026, 12, 29, 9, 30, 0);
        var intraday = CreateData(CreateBars(2, 90, 110, intraday: true, start), intraday: true);
        Assert.IsTrue(ChartPainter.TryComputeCrosshair(intraday, Bounds, null, new Point(PlotLeft, 94), out var firstIntraday));
        Assert.AreEqual(0, firstIntraday.BarIndex);
        Assert.AreEqual("09:30", firstIntraday.TimeLabel);

        Assert.IsTrue(ChartPainter.TryComputeCrosshair(intraday, Bounds, null, new Point(PlotRight, 94), out var lastIntraday));
        Assert.AreEqual(1, lastIntraday.BarIndex);
        Assert.AreEqual("09:35", lastIntraday.TimeLabel);

        var daily = CreateData(CreateBars(2, 90, 110, intraday: false, start), intraday: false);
        Assert.IsTrue(ChartPainter.TryComputeCrosshair(daily, Bounds, null, new Point(PlotLeft, 94), out var firstDaily));
        Assert.AreEqual("29 Dec", firstDaily.TimeLabel);

        Assert.IsTrue(ChartPainter.TryComputeCrosshair(daily, Bounds, null, new Point(PlotRight, 94), out var lastDaily));
        Assert.AreEqual("30 Dec", lastDaily.TimeLabel);
    }

    private static IReadOnlyList<PriceBar> CreateBars(int count, double low, double high, bool intraday, DateTime start)
    {
        var bars = new PriceBar[count];
        for (var i = 0; i < count; i++)
        {
            var time = intraday ? start.AddMinutes(i * 5) : start.AddDays(i);
            bars[i] = new PriceBar(time, (low + high) / 2, high, low, (low + high) / 2, 1000);
        }

        return bars;
    }

    private static ChartRenderData CreateData(
        IReadOnlyList<PriceBar> bars,
        bool intraday,
        bool showRsi = false,
        IReadOnlyList<double?>? rsi = null)
    {
        var series = new ChartSeries(
            "TEST",
            "Test",
            intraday ? ChartTimeframe.OneDay : ChartTimeframe.ThreeMonths,
            bars,
            "Test",
            new DateTime(2026, 12, 30, 0, 0, 0, DateTimeKind.Utc),
            intraday,
            intraday ? 5 : 0);
        return new ChartRenderData(
            series,
            new ChartRenderOptions(false, showRsi, false),
            Array.Empty<double?>(),
            Array.Empty<double?>(),
            Array.Empty<double?>(),
            Array.Empty<double?>(),
            rsi ?? Array.Empty<double?>(),
            Array.Empty<double?>(),
            Array.Empty<double?>(),
            Array.Empty<double?>());
    }
}
