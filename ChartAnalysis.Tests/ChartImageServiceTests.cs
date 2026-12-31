using System;
using System.Collections.Generic;
using System.Windows.Threading;
using ChartAnalysis.Controls;
using ChartAnalysis.Models;
using ChartAnalysis.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class ChartImageServiceTests
{
    private static readonly Lazy<Dispatcher> UiThread = ChartPainterEmptyStateTests.UiThread;

    private static ChartRenderData RenderData(int barCount = 120)
    {
        var start = new DateTime(2026, 12, 28, 0, 0, 0, DateTimeKind.Utc);
        var bars = new List<PriceBar>(barCount);
        var price = 100.0;
        for (var i = 0; i < barCount; i++)
        {
            price += ((i % 7) - 3) * 0.5;
            var open = price - 0.5;
            var close = price;
            bars.Add(new PriceBar(
                start.AddMinutes(i * 5),
                open,
                Math.Max(open, close) + 1,
                Math.Min(open, close) - 1,
                close,
                100 + i));
        }

        var series = new ChartSeries(
            "TEST",
            "Test",
            ChartTimeframe.ThreeMonths,
            bars,
            "Test",
            start,
            isIntraday: true,
            barMinutes: 5,
            previousClose: 95);
        return TechnicalIndicators.BuildRenderData(series, new ChartRenderOptions(true, true, true));
    }

    private static ChartPaneSnapshot Snapshot(
        ChartRenderData data,
        int offset = 0,
        int visibleBars = 50,
        double paneWidth = 640,
        double paneHeight = 700) =>
        new(data, offset, visibleBars, 1.0, null, null, null, paneWidth, paneHeight);

    private static int ReadInt32BigEndian(byte[] png, int offset) =>
        (png[offset] << 24) | (png[offset + 1] << 16) | (png[offset + 2] << 8) | png[offset + 3];

    private static void AssertPng(byte[] png)
    {
        Assert.IsTrue(png.Length > 24, "PNG bytes should not be empty.");
        CollectionAssert.AreEqual(
            new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A },
            png[..8]);
    }

    [TestMethod]
    public void CombinedThreePanes_DefaultHeightUsesPanelWidthAndAverageAspect()
    {
        var data = RenderData();
        var snapshots = new[]
        {
            Snapshot(data, paneWidth: 640, paneHeight: 720),
            Snapshot(data, paneWidth: 640, paneHeight: 700),
            Snapshot(data, paneWidth: 640, paneHeight: 740),
        };

        var panelWidth = ChartImageService.CombinedPanelWidth(1920, 3);
        Assert.AreEqual(640.0, panelWidth, 1e-9);

        // Average ratio is 720/640 = 1.125, so the canvas height is 640 * 1.125 = 720.
        Assert.AreEqual(1.125, ChartImageService.AverageAspectRatio(snapshots), 1e-9);
        Assert.AreEqual(720, ChartImageService.ComputeCanvasHeight(panelWidth, snapshots));

        UiThread.Value.Invoke(() =>
        {
            var png = ChartImageService.RenderCombinedSnapshotPng(
                snapshots,
                new[] { "Daily", "Hourly", "5min" },
                1920);
            AssertPng(png);
            Assert.AreEqual(1920, ReadInt32BigEndian(png, 16));
            Assert.AreEqual(720, ReadInt32BigEndian(png, 20));
            return true;
        });
    }

    [TestMethod]
    public void SinglePane_DefaultHeightUsesWidthAndPaneAspect()
    {
        var data = RenderData();
        var snapshot = Snapshot(data, paneWidth: 440, paneHeight: 500);
        var expectedHeight = (int)Math.Round(960 * (500.0 / 440.0), MidpointRounding.AwayFromZero);

        Assert.AreEqual(expectedHeight, ChartImageService.ComputeCanvasHeight(960, new[] { snapshot }));

        UiThread.Value.Invoke(() =>
        {
            var png = ChartImageService.RenderSnapshotPng(snapshot, 960);
            AssertPng(png);
            Assert.AreEqual(960, ReadInt32BigEndian(png, 16));
            Assert.AreEqual(expectedHeight, ReadInt32BigEndian(png, 20));
            return true;
        });
    }

    [TestMethod]
    public void AspectRatio_FallsBackTo150ForNonPositivePaneSizes_AndClamps()
    {
        var data = RenderData();
        var missing = new[]
        {
            Snapshot(data, paneWidth: 0, paneHeight: 0),
            Snapshot(data, paneWidth: -10, paneHeight: 500),
        };

        Assert.AreEqual(1.5, ChartImageService.AverageAspectRatio(missing), 1e-9);
        Assert.AreEqual(
            (int)Math.Round(960 * 1.5, MidpointRounding.AwayFromZero),
            ChartImageService.ComputeCanvasHeight(960, missing));

        Assert.AreEqual(
            1.6,
            ChartImageService.AverageAspectRatio(new[] { Snapshot(data, paneWidth: 100, paneHeight: 900) }),
            1e-9);
        Assert.AreEqual(
            0.8,
            ChartImageService.AverageAspectRatio(new[] { Snapshot(data, paneWidth: 100, paneHeight: 20) }),
            1e-9);
    }

    [TestMethod]
    public void AspectRatio_CountsInvalidPanesAsFallbackInMixedAverage()
    {
        var data = RenderData();
        var mixed = new[]
        {
            Snapshot(data, paneWidth: 640, paneHeight: 720),
            Snapshot(data, paneWidth: 0, paneHeight: 0),
        };

        // (1.125 + 1.5) / 2 = 1.3125; the unmeasured pane must not be skipped.
        Assert.AreEqual(
            1.3125,
            ChartImageService.AverageAspectRatio(mixed),
            1e-9);
        Assert.AreEqual(
            (int)Math.Round(640 * 1.3125, MidpointRounding.AwayFromZero),
            ChartImageService.ComputeCanvasHeight(640, mixed));

        var withNaN = new[]
        {
            Snapshot(data, paneWidth: double.NaN, paneHeight: 720),
            Snapshot(data, paneWidth: 100, paneHeight: 120),
        };
        Assert.AreEqual(1.35, ChartImageService.AverageAspectRatio(withNaN), 1e-9);
    }

    [TestMethod]
    public void SlotWidth_DividesPlotWidthByVisibleBars()
    {
        // 562 - 6 - 56 = 500 plot width, so 50 visible bars gives a slot of 10.
        const double panelWidth = 562.0;
        var plotWidth = ChartPainter.PlotWidth(panelWidth);

        Assert.AreEqual(500.0, plotWidth, 1e-9);
        Assert.AreEqual(10.0, ChartImageService.ComputeSlotWidth(panelWidth, 50), 1e-9);
        Assert.AreEqual(plotWidth, ChartImageService.ComputeSlotWidth(panelWidth, 0), 1e-9);

        var slot = ChartImageService.ComputeSlotWidth(panelWidth, 50);
        var window = ChartPainter.GetWindow(400, plotWidth, offsetFromLatest: 0, slotWidth: slot);
        Assert.AreEqual(50, window.Visible);
    }

    [TestMethod]
    public void RenderSnapshotPng_ReturnsDifferentNonEmptyPngForDifferentOffsets()
    {
        var data = RenderData();
        var near = Snapshot(data, offset: 0, paneWidth: 440, paneHeight: 500);
        var past = Snapshot(data, offset: 20, paneWidth: 440, paneHeight: 500);

        UiThread.Value.Invoke(() =>
        {
            var nearPng = ChartImageService.RenderSnapshotPng(near, 640, 480);
            var pastPng = ChartImageService.RenderSnapshotPng(past, 640, 480);
            AssertPng(nearPng);
            AssertPng(pastPng);
            CollectionAssert.AreNotEqual(nearPng, pastPng);
            return true;
        });
    }

    [TestMethod]
    public void RenderCombinedSnapshotPng_ReturnsDifferentNonEmptyPngForDifferentOffsets()
    {
        var data = RenderData();
        var labels = new[] { "Daily", "Hourly", "5min" };
        var near = new[]
        {
            Snapshot(data, offset: 0, paneWidth: 440, paneHeight: 500),
            Snapshot(data, offset: 0, paneWidth: 440, paneHeight: 500),
            Snapshot(data, offset: 0, paneWidth: 440, paneHeight: 500),
        };
        var past = new[]
        {
            Snapshot(data, offset: 15, paneWidth: 440, paneHeight: 500),
            Snapshot(data, offset: 15, paneWidth: 440, paneHeight: 500),
            Snapshot(data, offset: 15, paneWidth: 440, paneHeight: 500),
        };

        UiThread.Value.Invoke(() =>
        {
            var nearPng = ChartImageService.RenderCombinedSnapshotPng(near, labels, 960, 480);
            var pastPng = ChartImageService.RenderCombinedSnapshotPng(past, labels, 960, 480);
            AssertPng(nearPng);
            AssertPng(pastPng);
            CollectionAssert.AreNotEqual(nearPng, pastPng);
            return true;
        });
    }

    [TestMethod]
    public void LegacyRenderMethods_StillReturnNonEmptyPng()
    {
        var data = RenderData();
        UiThread.Value.Invoke(() =>
        {
            var single = ChartImageService.RenderPng(data);
            AssertPng(single);
            Assert.AreEqual(1280, ReadInt32BigEndian(single, 16));
            Assert.AreEqual(720, ReadInt32BigEndian(single, 20));

            var combined = ChartImageService.RenderCombinedPng(new[] { data, data, data });
            AssertPng(combined);
            Assert.AreEqual(1920, ReadInt32BigEndian(combined, 16));
            Assert.AreEqual(720, ReadInt32BigEndian(combined, 20));
            return true;
        });
    }
}
