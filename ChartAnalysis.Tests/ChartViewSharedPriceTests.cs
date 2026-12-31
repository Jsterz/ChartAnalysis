using System.Windows.Threading;
using ChartAnalysis.Controls;
using ChartAnalysis.Models;
using ChartAnalysis.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class ChartViewSharedPriceTests
{
    private static readonly DateTime T0 = new(2026, 12, 30, 10, 0, 0);
    private static readonly Lazy<Dispatcher> UiThread = ChartPainterEmptyStateTests.UiThread;

    private static ChartSeries Series()
    {
        var bars = new[]
        {
            new PriceBar(T0, 99, 101, 98, 99, 100),
            new PriceBar(T0.AddMinutes(5), 100, 102, 99, 100, 100),
        };
        return new ChartSeries(
            "hkHSI",
            "HSI",
            ChartTimeframe.OneDay,
            bars,
            "Tencent",
            new DateTime(2026, 12, 30, 0, 0, 0, DateTimeKind.Utc),
            isIntraday: true,
            barMinutes: 5,
            previousClose: 90);
    }

    [TestMethod]
    public void ApplySharedPrice_Set_DisplaysSharedPriceWithoutRaisingHeaderChanged()
    {
        UiThread.Value.Invoke(() =>
        {
            var chart = new ChartView();
            chart.ApplySeriesForTests(Series());
            var raised = 0;
            chart.HeaderChanged += (_, _) => raised++;

            var shared = new ChartSharedPrice(150, 120, T0, "Tencent");
            chart.ApplySharedPrice(shared);

            Assert.AreEqual("150", chart.LastPriceDisplay);
            Assert.AreEqual("+25.00%", chart.ChangeDisplay);
            Assert.AreEqual(shared, chart.SharedPrice);
            Assert.AreEqual(0, raised);
            return true;
        });
    }

    [TestMethod]
    public void ApplySharedPrice_Null_RestoresSeriesCloseWithoutRaisingHeaderChanged()
    {
        UiThread.Value.Invoke(() =>
        {
            var chart = new ChartView();
            chart.ApplySeriesForTests(Series());
            chart.ApplySharedPrice(new ChartSharedPrice(150, 120, T0, "Tencent"));

            var raised = 0;
            chart.HeaderChanged += (_, _) => raised++;
            chart.ApplySharedPrice(null);

            Assert.AreEqual("100", chart.LastPriceDisplay);
            Assert.IsNull(chart.SharedPrice);
            Assert.AreEqual(0, raised);
            return true;
        });
    }

    [TestMethod]
    public void PricePoint_NullWhenFresh_AndMatchesSeriesAfterApplySeriesForTests()
    {
        UiThread.Value.Invoke(() =>
        {
            var fresh = new ChartView();
            Assert.IsNull(fresh.PricePoint);

            var chart = new ChartView();
            var series = Series();
            chart.ApplySeriesForTests(series);

            Assert.AreEqual(ChartSharedPriceResolver.FromSeries(series), chart.PricePoint);
            Assert.IsNotNull(chart.PricePoint);
            return true;
        });
    }

    private static ChartSeries DailySeries() => new(
        "hkHSI",
        "HSI",
        ChartTimeframe.ThreeMonths,
        new[]
        {
            new PriceBar(new DateTime(2026, 12, 29), 100, 102, 98, 101, 500),
        },
        "Tencent",
        new DateTime(2026, 12, 30, 0, 0, 0, DateTimeKind.Utc),
        isIntraday: false,
        barMinutes: 0,
        previousClose: 90);

    private static ChartView CreateDailyChart()
    {
        var chart = new ChartView();
        chart.ConfigureFixedTimeframe(ChartTimeframe.ThreeMonths, "Daily");
        chart.ApplySeriesForTests(DailySeries());
        return chart;
    }

    [TestMethod]
    public void ReferenceSeries_NullWhenNoSeries_AndMirrorsBarsAfterApplySeriesForTests()
    {
        UiThread.Value.Invoke(() =>
        {
            var fresh = new ChartView();
            Assert.IsNull(fresh.ReferenceSeries);

            var chart = new ChartView();
            chart.ApplySeriesForTests(Series());

            Assert.IsNotNull(chart.ReferenceSeries);
            Assert.AreEqual(5, chart.ReferenceSeries.Value.BarMinutes);
            Assert.AreEqual(2, chart.ReferenceSeries.Value.Bars.Count);
            return true;
        });
    }

    [TestMethod]
    public void ApplySharedPrice_WithDailyReferenceBars_AppendsCandleWithIntradayWicks()
    {
        UiThread.Value.Invoke(() =>
        {
            var chart = CreateDailyChart();
            var shared = new ChartSharedPrice(110, 90, new DateTime(2026, 12, 30, 15, 0, 0), "Tencent");
            var references = new[]
            {
                new ChartReferenceSeries(5, new[]
                {
                    new PriceBar(new DateTime(2026, 12, 30, 9, 30, 0), 102, 115, 95, 108, 10),
                }),
            };

            chart.ApplySharedPrice(shared, references);

            Assert.AreEqual("110", chart.LastPriceDisplay);
            Assert.AreEqual(shared, chart.SharedPrice);
            Assert.IsNotNull(chart.ReferenceSeries);
            var bars = chart.ReferenceSeries.Value.Bars;
            Assert.AreEqual(2, bars.Count);
            Assert.AreEqual(new PriceBar(new DateTime(2026, 12, 30), 102, 115, 95, 110, 10), bars[^1]);
            return true;
        });
    }

    [TestMethod]
    public void ApplySharedPrice_WithoutReferences_KeepsPreviousBehaviour()
    {
        UiThread.Value.Invoke(() =>
        {
            var chart = CreateDailyChart();
            var shared = new ChartSharedPrice(110, 90, new DateTime(2026, 12, 30, 15, 0, 0), "Tencent");

            chart.ApplySharedPrice(shared);

            Assert.AreEqual("110", chart.LastPriceDisplay);
            Assert.IsNotNull(chart.ReferenceSeries);
            var bars = chart.ReferenceSeries.Value.Bars;
            Assert.AreEqual(2, bars.Count);
            Assert.AreEqual(new PriceBar(new DateTime(2026, 12, 30), 101, 110, 101, 110, 0), bars[^1]);
            return true;
        });
    }
}
