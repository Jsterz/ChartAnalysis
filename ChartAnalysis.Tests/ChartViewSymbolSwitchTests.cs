using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ChartAnalysis.Controls;
using ChartAnalysis.Models;
using ChartAnalysis.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class ChartViewSymbolSwitchTests
{
    private static readonly DateTime T0 = new(2026, 12, 30, 10, 0, 0, DateTimeKind.Utc);
    private static readonly Lazy<Dispatcher> UiThread = ChartPainterEmptyStateTests.UiThread;

    private static T GetField<T>(ChartView chart, string name) =>
        (T)typeof(ChartView).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(chart)!;

    /// <summary>Pumps the UI dispatcher so posted async continuations can run.</summary>
    private static void PumpDispatcher(TimeSpan duration)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = duration };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    private static ChartSeries ThreeBarSeries() =>
        new(
            "hkHSI",
            "HSI",
            ChartTimeframe.OneDay,
            new[]
            {
                new PriceBar(T0, 99, 101, 98, 99, 100),
                new PriceBar(T0.AddMinutes(5), 100, 102, 99, 100, 100),
                new PriceBar(T0.AddMinutes(10), 101, 103, 100, 102, 100),
            },
            "Tencent",
            T0,
            isIntraday: true,
            barMinutes: 5,
            previousClose: 98);

    [TestMethod]
    public void ClearChartDisplay_WithSeriesLoaded_BlanksChartAndPriceHeader()
    {
        UiThread.Value.Invoke(() =>
        {
            var chart = new ChartView();
            chart.ApplySeriesForTests(ThreeBarSeries());

            var surface = (CandlestickChart)chart.FindName("Chart");
            Assert.IsNotNull(surface.Data);
            Assert.AreNotEqual("-", chart.LastPriceDisplay);

            chart.ClearChartDisplay();

            Assert.IsNull(surface.Data);
            Assert.IsNull(chart.SharedPrice);
            Assert.IsNull(chart.PricePoint);
            Assert.IsNull(chart.ReferenceSeries);
            Assert.AreEqual("-", chart.LastPriceDisplay);
            Assert.AreEqual("-", chart.ChangeDisplay);
            Assert.AreEqual(Visibility.Collapsed, ((FrameworkElement)chart.FindName("LiveBadge")).Visibility);
            Assert.AreEqual(Visibility.Collapsed, ((FrameworkElement)chart.FindName("DelayBadge")).Visibility);
            Assert.AreEqual(Visibility.Collapsed, ((FrameworkElement)chart.FindName("PaneDelayBadge")).Visibility);
            return true;
        });
    }

    [TestMethod]
    public void ApplySharedPrice_WithNoSeries_LeavesPriceHeaderBlank()
    {
        UiThread.Value.Invoke(() =>
        {
            var chart = new ChartView();
            chart.ApplySeriesForTests(ThreeBarSeries());
            chart.ClearChartDisplay();

            chart.ApplySharedPrice(new ChartSharedPrice(123.4, 120.0, T0, "Test"));

            Assert.AreEqual("-", chart.LastPriceDisplay);
            Assert.AreEqual("-", chart.ChangeDisplay);
            Assert.IsNull(chart.PricePoint);
            return true;
        });
    }

    [TestMethod]
    public void ClearChartDisplay_DuringInFlightLoad_AllowsFreshLoadWithoutDisposedCts()
    {
        UiThread.Value.Invoke(() =>
        {
            var chart = new ChartView();
            var symbol = new ChartSymbol("TEST", "Test", string.Empty, string.Empty, string.Empty);
            chart.SetSymbol(symbol);

            var firstCts = GetField<CancellationTokenSource?>(chart, "_loadCts");
            Assert.IsNotNull(firstCts);
            Assert.IsTrue(GetField<bool>(chart, "_refreshing"));
            var firstRequestId = GetField<int>(chart, "_requestId");

            // Clear while the first load is still queued; its CTS must be released and cancelled.
            chart.ClearChartDisplay();
            Assert.IsNull(GetField<object?>(chart, "_loadCts"));

            // Let the cancelled first load run its finally block, which disposes the old CTS.
            PumpDispatcher(TimeSpan.FromMilliseconds(100));
            Assert.IsTrue(firstCts!.IsCancellationRequested);

            // A subsequent clear and refresh must not touch the disposed CTS and must start fresh.
            chart.ClearChartDisplay();
            chart.SetSymbol(symbol);

            var secondCts = GetField<CancellationTokenSource?>(chart, "_loadCts");
            Assert.IsNotNull(secondCts);
            Assert.AreNotSame(firstCts, secondCts);
            Assert.IsFalse(secondCts!.IsCancellationRequested);
            Assert.IsTrue(GetField<int>(chart, "_requestId") > firstRequestId);
            Assert.IsTrue(GetField<bool>(chart, "_refreshing"));

            // Cancel the queued second load before the scheduler's settle delay starts work.
            chart.ClearChartDisplay();
            Assert.IsNull(GetField<object?>(chart, "_loadCts"));
            return true;
        });
    }

    [TestMethod]
    public void SetSymbol_BlankKey_SetsSelectPromptAndClearsChart()
    {
        UiThread.Value.Invoke(() =>
        {
            var chart = new ChartView();
            chart.ApplySeriesForTests(ThreeBarSeries());
            var headerChanges = 0;
            chart.HeaderChanged += (_, _) => headerChanges++;

            chart.SetSymbol(new ChartSymbol(string.Empty, "None", string.Empty, string.Empty, string.Empty));

            Assert.IsNull(((CandlestickChart)chart.FindName("Chart")).Data);
            Assert.AreEqual(
                "Select a stock to load its chart.",
                ((TextBlock)chart.FindName("ChartStatusText")).Text);
            Assert.AreEqual(0, headerChanges);
            return true;
        });
    }
}
