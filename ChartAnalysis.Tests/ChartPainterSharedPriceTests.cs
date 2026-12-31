using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ChartAnalysis.Controls;
using ChartAnalysis.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class ChartPainterSharedPriceTests
{
    private const int Width = 316;
    private const int Height = 200;

    private static ChartRenderData MultiBarData()
    {
        var start = new DateTime(2026, 12, 28, 0, 0, 0, DateTimeKind.Utc);
        var bars = new[]
        {
            new PriceBar(start, 100, 105, 95, 102, 1000),
            new PriceBar(start.AddDays(1), 102, 108, 99, 106, 1200),
            new PriceBar(start.AddDays(2), 106, 110, 101, 104, 900),
            new PriceBar(start.AddDays(3), 104, 109, 100, 107, 1100),
        };
        var series = new ChartSeries(
            "TEST",
            "Test",
            ChartTimeframe.ThreeMonths,
            bars,
            "Test",
            start.AddDays(4),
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

    private static byte[] RenderPixels(ChartRenderData data, double? lastPriceOverride = null)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            ChartPainter.Draw(
                dc,
                data,
                new Rect(0, 0, Width, Height),
                showEmptyMessage: false,
                lastPriceOverride: lastPriceOverride);
        }

        var bitmap = new RenderTargetBitmap(Width, Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var stride = Width * 4;
        var pixels = new byte[stride * Height];
        bitmap.CopyPixels(pixels, stride, 0);
        return pixels;
    }

    private static int NonTransparentPixelCount(byte[] pixels)
    {
        var count = 0;
        for (var i = 3; i < pixels.Length; i += 4)
        {
            if (pixels[i] != 0) count++;
        }
        return count;
    }

    [TestMethod]
    public void Draw_LastPriceOverrideFarFromLastClose_ChangesRenderedPixels()
    {
        var data = MultiBarData();
        var baseline = RenderPixels(data);
        var overridden = RenderPixels(data, lastPriceOverride: 500);

        CollectionAssert.AreNotEqual(baseline, overridden);
    }

    [TestMethod]
    public void Draw_LastPriceOverrideNaN_DoesNotThrowAndMatchesBaselinePixelCount()
    {
        var data = MultiBarData();
        var baseline = RenderPixels(data);
        byte[] overridden = Array.Empty<byte>();
        try
        {
            overridden = RenderPixels(data, lastPriceOverride: double.NaN);
        }
        catch (Exception ex)
        {
            Assert.Fail($"Rendering with NaN override threw: {ex}");
        }

        Assert.AreEqual(NonTransparentPixelCount(baseline), NonTransparentPixelCount(overridden));
    }

    [TestMethod]
    public void SetSharedPrice_ThenSetData_PreservesSharedPrice()
    {
        ChartPainterEmptyStateTests.UiThread.Value.Invoke(() =>
        {
            var chart = new CandlestickChart();
            chart.SetSharedPrice(150, 140);
            Assert.AreEqual(150d, chart.SharedLastPrice);

            chart.SetData(MultiBarData());
            Assert.AreEqual(150d, chart.SharedLastPrice);
        });
    }

    [TestMethod]
    public void SetSharedPrice_RepeatedNaNValues_KeepNaNState()
    {
        ChartPainterEmptyStateTests.UiThread.Value.Invoke(() =>
        {
            var chart = new CandlestickChart();
            chart.SetSharedPrice(double.NaN, double.NaN);
            chart.SetSharedPrice(double.NaN, double.NaN);

            Assert.IsTrue(double.IsNaN(chart.SharedLastPrice ?? 0));
        });
    }
}
