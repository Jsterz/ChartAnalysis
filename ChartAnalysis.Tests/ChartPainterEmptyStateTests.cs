using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ChartAnalysis.Controls;
using ChartAnalysis.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class ChartPainterEmptyStateTests
{
    private const int Width = 316;
    private const int Height = 200;

    internal static readonly Lazy<Dispatcher> UiThread = new(StartUiThread);

    private static Dispatcher StartUiThread()
    {
        Dispatcher? dispatcher = null;
        Exception? failure = null;
        using var ready = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            try
            {
                var app = new ChartAnalysis.App();
                app.InitializeComponent();
                app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                dispatcher = Dispatcher.CurrentDispatcher;
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                ready.Set();
            }

            if (failure is null)
            {
                Dispatcher.Run();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        ready.Wait();
        if (failure is not null)
        {
            throw new InvalidOperationException("Could not start the WPF test dispatcher.", failure);
        }
        return dispatcher!;
    }

    private static ChartRenderData SingleBarData()
    {
        var bars = new[]
        {
            new PriceBar(
                new DateTime(2026, 12, 30, 0, 0, 0, DateTimeKind.Utc),
                100,
                105,
                95,
                102,
                1000),
        };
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

    private static int RenderNonTransparentPixels(bool showEmptyMessage, ChartRenderData? data = null)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            ChartPainter.Draw(dc, data, new Rect(0, 0, Width, Height), showEmptyMessage: showEmptyMessage);
        }

        var bitmap = new RenderTargetBitmap(Width, Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var stride = Width * 4;
        var pixels = new byte[stride * Height];
        bitmap.CopyPixels(pixels, stride, 0);

        var count = 0;
        for (var i = 3; i < pixels.Length; i += 4)
        {
            if (pixels[i] != 0) count++;
        }
        return count;
    }

    [TestMethod]
    public void Draw_NullDataWithShowEmptyMessageFalse_PaintsNothing()
    {
        Assert.AreEqual(0, RenderNonTransparentPixels(showEmptyMessage: false));
    }

    [TestMethod]
    public void Draw_NullDataWithShowEmptyMessageTrue_PaintsPlaceholder()
    {
        Assert.IsTrue(RenderNonTransparentPixels(showEmptyMessage: true) > 0);
    }

    [TestMethod]
    public void Draw_SingleBarWithShowEmptyMessageFalse_PaintsNothing()
    {
        Assert.AreEqual(0, RenderNonTransparentPixels(showEmptyMessage: false, data: SingleBarData()));
    }

    [TestMethod]
    public void Draw_SingleBarWithShowEmptyMessageTrue_PaintsPlaceholder()
    {
        Assert.IsTrue(RenderNonTransparentPixels(showEmptyMessage: true, data: SingleBarData()) > 0);
    }

    [TestMethod]
    public void ChartView_DefaultStatus_IsUpdating()
    {
        var text = UiThread.Value.Invoke(() =>
        {
            var chart = new ChartView();
            return ((TextBlock)chart.FindName("ChartStatusText")).Text;
        });

        Assert.AreEqual("Updating…", text);
    }
}
