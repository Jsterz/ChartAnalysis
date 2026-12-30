using ChartAnalysis.Controls;
using ChartAnalysis.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class ChartViewLiveRefreshTests
{
    private static readonly DateTime Now = new(2026, 1, 5, 10, 0, 0, DateTimeKind.Utc);

    [TestMethod]
    public void IsSeriesStale_NullTimestamp_IsStale()
    {
        Assert.IsTrue(ChartView.IsSeriesStale(null, TimeSpan.FromSeconds(60), Now));
    }

    [TestMethod]
    public void IsSeriesStale_TenSecondsOldWithSixtySecondInterval_IsNotStale()
    {
        Assert.IsFalse(ChartView.IsSeriesStale(Now.AddSeconds(-10), TimeSpan.FromSeconds(60), Now));
    }

    [TestMethod]
    public void IsSeriesStale_SixtyOneSecondsOldWithSixtySecondInterval_IsStale()
    {
        Assert.IsTrue(ChartView.IsSeriesStale(Now.AddSeconds(-61), TimeSpan.FromSeconds(60), Now));
    }

    [TestMethod]
    public void IsSeriesStale_ExactlySixtySecondsOldWithSixtySecondInterval_IsStale()
    {
        Assert.IsTrue(ChartView.IsSeriesStale(Now.AddSeconds(-60), TimeSpan.FromSeconds(60), Now));
    }

    [TestMethod]
    public void IsSeriesStale_NonNullTimestampWithZeroInterval_IsNotStale()
    {
        Assert.IsFalse(ChartView.IsSeriesStale(Now.AddHours(-1), TimeSpan.Zero, Now));
    }

    [TestMethod]
    public void FormatSourceLabel_YahooFinanceIntraday_ShowsDelayed()
    {
        Assert.AreEqual("Yahoo Finance (delayed)", ChartView.FormatSourceLabel("Yahoo Finance", true));
    }

    [TestMethod]
    public void FormatSourceLabel_YahooFinanceDaily_Unchanged()
    {
        Assert.AreEqual("Yahoo Finance", ChartView.FormatSourceLabel("Yahoo Finance", false));
    }

    [TestMethod]
    public void FormatSourceLabel_EastmoneyIntraday_Unchanged()
    {
        Assert.AreEqual("Eastmoney", ChartView.FormatSourceLabel("Eastmoney", true));
    }

    [TestMethod]
    public void FormatSourceLabel_NullSource_ShowsPending()
    {
        Assert.AreEqual("Data source pending", ChartView.FormatSourceLabel(null, true));
    }

    [TestMethod]
    public void IsDelayedSource_YahooFinanceIntraday_IsDelayed()
    {
        Assert.IsTrue(ChartView.IsDelayedSource("Yahoo Finance", true));
    }

    [TestMethod]
    public void IsDelayedSource_YahooFinanceDaily_IsNotDelayed()
    {
        Assert.IsFalse(ChartView.IsDelayedSource("Yahoo Finance", false));
    }

    [TestMethod]
    public void IsDelayedSource_EastmoneyIntraday_IsNotDelayed()
    {
        Assert.IsFalse(ChartView.IsDelayedSource("Eastmoney", true));
    }

    [TestMethod]
    public void IsDelayedSource_TencentIntraday_IsNotDelayed()
    {
        Assert.IsFalse(ChartView.IsDelayedSource("Tencent", true));
    }

    [TestMethod]
    public void IsDelayedSource_NullSource_IsNotDelayed()
    {
        Assert.IsFalse(ChartView.IsDelayedSource(null, true));
    }

    [TestMethod]
    public void ShouldAutoRetry_MarketOpenUnderLimit_IsTrue()
    {
        Assert.IsTrue(ChartView.ShouldAutoRetry(marketOpen: true, superseded: false, attempts: 0));
        Assert.IsTrue(ChartView.ShouldAutoRetry(marketOpen: true, superseded: false, attempts: 1));
    }

    [TestMethod]
    public void ShouldAutoRetry_MarketClosed_IsFalse()
    {
        Assert.IsFalse(ChartView.ShouldAutoRetry(marketOpen: false, superseded: false, attempts: 0));
    }

    [TestMethod]
    public void ShouldAutoRetry_Superseded_IsFalse()
    {
        Assert.IsFalse(ChartView.ShouldAutoRetry(marketOpen: true, superseded: true, attempts: 0));
    }

    [TestMethod]
    public void ShouldAutoRetry_AtLimit_IsFalse()
    {
        Assert.IsFalse(ChartView.ShouldAutoRetry(marketOpen: true, superseded: false, attempts: 2));
    }

    [TestMethod]
    public void AutoRetryDelay_IsThreeSeconds()
    {
        Assert.AreEqual(TimeSpan.FromSeconds(3), ChartView.AutoRetryDelay);
    }

    [TestMethod]
    public void ShouldAutoRetryEmptyChart_MarketOpen_IsTrue()
    {
        Assert.IsTrue(ChartView.ShouldAutoRetryEmptyChart(marketOpen: true));
    }

    [TestMethod]
    public void ShouldAutoRetryEmptyChart_MarketClosed_IsFalse()
    {
        Assert.IsFalse(ChartView.ShouldAutoRetryEmptyChart(marketOpen: false));
    }

    [TestMethod]
    public void ShouldReloadSeriesOnTick_NoSeries_IsTrue()
    {
        var now = new DateTime(2026, 1, 5, 10, 0, 0);
        Assert.IsTrue(ChartTimeframes.ShouldReloadSeriesOnTick(
            ChartTimeframe.ThreeMonths, hasSeries: false, lastFullLoadAtLocal: now, nowLocal: now));
        Assert.IsTrue(ChartTimeframes.ShouldReloadSeriesOnTick(
            ChartTimeframe.ThreeMonths, hasSeries: true, lastFullLoadAtLocal: null, nowLocal: now));
    }

    [TestMethod]
    public void ShouldReloadSeriesOnTick_FiveMinutePane_IsAlwaysTrue()
    {
        var now = new DateTime(2026, 1, 5, 10, 0, 0);
        Assert.IsTrue(ChartTimeframes.ShouldReloadSeriesOnTick(
            ChartTimeframe.OneDay, hasSeries: true, lastFullLoadAtLocal: now, nowLocal: now));
        Assert.IsTrue(ChartTimeframes.ShouldReloadSeriesOnTick(
            ChartTimeframe.FiveDays, hasSeries: true, lastFullLoadAtLocal: now, nowLocal: now));
    }

    [TestMethod]
    public void ShouldReloadSeriesOnTick_HourlyPane_SameClockHour_IsFalse()
    {
        var last = new DateTime(2026, 1, 5, 10, 0, 0);
        var now = new DateTime(2026, 1, 5, 10, 59, 59);
        Assert.IsFalse(ChartTimeframes.ShouldReloadSeriesOnTick(
            ChartTimeframe.OneMonth, hasSeries: true, lastFullLoadAtLocal: last, nowLocal: now));
    }

    [TestMethod]
    public void ShouldReloadSeriesOnTick_HourlyPane_NextClockHour_IsTrue()
    {
        var last = new DateTime(2026, 1, 5, 10, 59, 0);
        var now = new DateTime(2026, 1, 5, 11, 0, 0);
        Assert.IsTrue(ChartTimeframes.ShouldReloadSeriesOnTick(
            ChartTimeframe.OneMonth, hasSeries: true, lastFullLoadAtLocal: last, nowLocal: now));
    }

    [TestMethod]
    public void ShouldReloadSeriesOnTick_HourlyPane_NextDay_IsTrue()
    {
        var last = new DateTime(2026, 1, 5, 10, 0, 0);
        var now = new DateTime(2026, 1, 6, 10, 0, 0);
        Assert.IsTrue(ChartTimeframes.ShouldReloadSeriesOnTick(
            ChartTimeframe.OneMonth, hasSeries: true, lastFullLoadAtLocal: last, nowLocal: now));
    }

    [TestMethod]
    public void ShouldReloadSeriesOnTick_DailyPane_SameLocalDay_IsFalse()
    {
        var last = new DateTime(2026, 1, 5, 0, 5, 0);
        var now = new DateTime(2026, 1, 5, 23, 59, 0);
        Assert.IsFalse(ChartTimeframes.ShouldReloadSeriesOnTick(
            ChartTimeframe.ThreeMonths, hasSeries: true, lastFullLoadAtLocal: last, nowLocal: now));
    }

    [TestMethod]
    public void ShouldReloadSeriesOnTick_DailyPane_NextLocalDay_IsTrue()
    {
        var last = new DateTime(2026, 1, 5, 23, 0, 0);
        var now = new DateTime(2026, 1, 6, 0, 1, 0);
        Assert.IsTrue(ChartTimeframes.ShouldReloadSeriesOnTick(
            ChartTimeframe.ThreeMonths, hasSeries: true, lastFullLoadAtLocal: last, nowLocal: now));
    }
}
