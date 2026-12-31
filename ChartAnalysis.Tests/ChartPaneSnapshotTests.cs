using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using ChartAnalysis.Controls;
using ChartAnalysis.Models;
using ChartAnalysis.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class ChartPaneSnapshotTests
{
    private static readonly DateTime T0 = new(2026, 12, 30, 10, 0, 0);
    private static readonly Lazy<Dispatcher> UiThread = ChartPainterEmptyStateTests.UiThread;

    private static ChartSeries Series(int barCount = 60)
    {
        var bars = new List<PriceBar>(barCount);
        var price = 100.0;
        for (var i = 0; i < barCount; i++)
        {
            price += ((i % 7) - 3) * 0.5;
            var open = price - 0.5;
            var close = price;
            bars.Add(new PriceBar(T0.AddMinutes(i * 5), open, Math.Max(open, close) + 1, Math.Min(open, close) - 1, close, 100 + i));
        }

        return new ChartSeries(
            "hkHSI",
            "HSI",
            ChartTimeframe.OneDay,
            bars,
            "Tencent",
            new DateTime(2026, 12, 30, 0, 0, 0, DateTimeKind.Utc),
            isIntraday: true,
            barMinutes: 5,
            previousClose: 95);
    }

    private static ChartRenderData RenderData(ChartSeries series) =>
        TechnicalIndicators.BuildRenderData(series, new ChartRenderOptions(true, true, true));

    private static void SetField<T>(CandlestickChart chart, string name, T value)
    {
        var field = typeof(CandlestickChart).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.IsNotNull(field, $"Missing field {name}");
        field!.SetValue(chart, value);
    }

    private static T GetField<T>(CandlestickChart chart, string name)
    {
        var field = typeof(CandlestickChart).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.IsNotNull(field, $"Missing field {name}");
        return (T)field!.GetValue(chart)!;
    }

    private static void RenderAt(CandlestickChart chart, double width, double height)
    {
        chart.Measure(new Size(width, height));
        chart.Arrange(new Rect(0, 0, width, height));
        chart.UpdateLayout();
        var onRender = typeof(CandlestickChart).GetMethod("OnRender", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.IsNotNull(onRender);
        var visual = new DrawingVisual();
        using var dc = visual.RenderOpen();
        onRender!.Invoke(chart, new object[] { dc });
    }

    [TestMethod]
    public void CaptureSnapshot_NullWhenNoData()
    {
        UiThread.Value.Invoke(() =>
        {
            var chart = new CandlestickChart();
            Assert.IsNull(chart.CaptureSnapshot());
            return true;
        });
    }

    [TestMethod]
    public void CaptureSnapshot_PropagatesOffsetZoomStableRangeSharedPriceAndFallbackSize()
    {
        UiThread.Value.Invoke(() =>
        {
            var chart = new CandlestickChart();
            var data = RenderData(Series(80));
            var stable = new ChartPainter.PriceRange(90, 130);
            chart.SetData(data);
            chart.SetSharedPrice(123.5, 120.25);
            SetField(chart, "_offsetFromLatest", 7);
            SetField(chart, "_slotWidth", 16.0);
            SetField(chart, "_verticalZoom", 2.5);
            SetField(chart, "_stableRange", (ChartPainter.PriceRange?)stable);

            var snapshot = chart.CaptureSnapshot();

            Assert.IsNotNull(snapshot);
            Assert.AreSame(data, snapshot!.Data);
            Assert.AreEqual(7, snapshot.OffsetFromLatest);
            Assert.AreEqual(
                ChartPainter.GetWindow(80, ChartPainter.PlotWidth(440), 7, 16.0).Visible,
                snapshot.VisibleBars);
            Assert.AreEqual(2.5, snapshot.VerticalZoom);
            Assert.AreEqual(stable, snapshot.StablePriceRange);
            Assert.AreEqual(123.5, snapshot.LastPriceOverride);
            Assert.AreEqual(120.25, snapshot.PreviousCloseOverride);
            Assert.AreEqual(440, snapshot.PaneWidth);
            Assert.AreEqual(700, snapshot.PaneHeight);
            return true;
        });
    }

    [TestMethod]
    public void CaptureSnapshot_UsesRenderedSizeAfterOnRender()
    {
        UiThread.Value.Invoke(() =>
        {
            var chart = new CandlestickChart();
            chart.SetData(RenderData(Series(80)));
            RenderAt(chart, 900, 500);

            Assert.AreEqual(900, GetField<double>(chart, "_lastRenderedWidth"));
            Assert.AreEqual(500, GetField<double>(chart, "_lastRenderedHeight"));

            var snapshot = chart.CaptureSnapshot();

            Assert.IsNotNull(snapshot);
            Assert.AreEqual(900, snapshot!.PaneWidth);
            Assert.AreEqual(500, snapshot.PaneHeight);
            Assert.AreEqual(
                ChartPainter.GetWindow(80, ChartPainter.PlotWidth(900), 0, ChartPainter.DefaultSlotWidth).Visible,
                snapshot.VisibleBars);
            return true;
        });
    }

    [TestMethod]
    public void CaptureSnapshot_RecordsPartialSizeBelowRenderGuard()
    {
        UiThread.Value.Invoke(() =>
        {
            var chart = new CandlestickChart();
            chart.SetData(RenderData(Series(80)));
            RenderAt(chart, 15, 100);

            Assert.AreEqual(15, GetField<double>(chart, "_lastRenderedWidth"));
            Assert.AreEqual(100, GetField<double>(chart, "_lastRenderedHeight"));

            // Losing the layout size must keep the last rendered dimensions, even below the 20px draw guard.
            chart.Measure(new Size(0, 0));
            chart.Arrange(new Rect(0, 0, 0, 0));
            chart.UpdateLayout();

            var snapshot = chart.CaptureSnapshot();

            Assert.IsNotNull(snapshot);
            Assert.AreEqual(15, snapshot!.PaneWidth);
            Assert.AreEqual(100, snapshot.PaneHeight);
            return true;
        });
    }

    [TestMethod]
    public void GetPaneSnapshotAsync_FallsBackToRenderDataWhenChartHasNoData()
    {
        UiThread.Value.Invoke(() =>
        {
            var view = new ChartView();
            var series = Series(60);
            view.ApplySeriesForTests(series);
            view.ApplySharedPrice(new ChartSharedPrice(123.5, 120, T0, "Tencent"));

            var snapshot = view.GetPaneSnapshotAsync(CancellationToken.None).GetAwaiter().GetResult();

            Assert.IsNotNull(snapshot);
            Assert.AreEqual(series.Symbol, snapshot!.Data.Series.Symbol);
            Assert.AreEqual(0, snapshot.OffsetFromLatest);
            Assert.AreEqual(1.0, snapshot.VerticalZoom);
            Assert.IsNull(snapshot.StablePriceRange);
            Assert.AreEqual(123.5, snapshot.LastPriceOverride);
            Assert.AreEqual(120, snapshot.PreviousCloseOverride);
            Assert.AreEqual(440, snapshot.PaneWidth);
            Assert.AreEqual(700, snapshot.PaneHeight);
            Assert.AreEqual(
                ChartPainter.GetWindow(60, ChartPainter.PlotWidth(440), 0, ChartPainter.DefaultSlotWidth).Visible,
                snapshot.VisibleBars);
            return true;
        });
    }

    [TestMethod]
    public void GetPaneSnapshotAsync_ReturnsChartSnapshotWhenAvailable()
    {
        UiThread.Value.Invoke(() =>
        {
            var view = new ChartView();
            var series = Series(60);
            var data = RenderData(series);
            view.ApplySeriesForTests(series);
            view.Chart.SetData(data);
            view.ApplySharedPrice(new ChartSharedPrice(111, 100, T0, "Tencent"));
            SetField(view.Chart, "_offsetFromLatest", 4);

            var snapshot = view.GetPaneSnapshotAsync(CancellationToken.None).GetAwaiter().GetResult();

            Assert.IsNotNull(snapshot);
            Assert.AreSame(data, snapshot!.Data);
            Assert.AreEqual(4, snapshot.OffsetFromLatest);
            Assert.AreEqual(111, snapshot.LastPriceOverride);
            Assert.AreEqual(100, snapshot.PreviousCloseOverride);
            Assert.AreEqual(440, snapshot.PaneWidth);
            Assert.AreEqual(700, snapshot.PaneHeight);
            return true;
        });
    }

    [TestMethod]
    public void GetPaneSnapshotAsync_BlankSymbol_ReturnsNull()
    {
        UiThread.Value.Invoke(() =>
        {
            var view = new ChartView();
            Assert.IsNull(view.GetPaneSnapshotAsync(CancellationToken.None).GetAwaiter().GetResult());
            return true;
        });
    }
}
