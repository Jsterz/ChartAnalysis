using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ChartAnalysis.Controls;
using ChartAnalysis.Models;
using ChartAnalysis.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class ChartViewLiveRefreshTests
{
    private static readonly DateTime Now = new(2026, 1, 5, 10, 0, 0, DateTimeKind.Utc);
    private static readonly MarketIndex Hsi = IndexCatalog.FindById("hsi")
        ?? throw new InvalidOperationException("HSI index is missing from the catalog.");
    private const string DelayedTooltip = "This data source is delayed and not real-time.";

    // Share the single WPF Application/STA dispatcher with the other UI test class:
    // WPF permits only one Application per AppDomain.
    private static readonly Lazy<Dispatcher> UiThread = ChartPainterEmptyStateTests.UiThread;

    private static T OnUiThread<T>(Func<ChartView, T> action) =>
        UiThread.Value.Invoke(() => action(new ChartView()));

    private static ChartSeries SeriesWithSource(string? source) =>
        new("AAPL", "Apple", ChartTimeframe.OneDay, Array.Empty<PriceBar>(), source!, Now, false, 0);

    [TestMethod]
    public void UpdateSubtitle_DelayedSources_ShowBothDelayBadgesWithTooltip()
    {
        foreach (var source in new[] { "Yahoo Finance", "Stooq" })
        {
            OnUiThread(chart =>
            {
                chart.ApplySeriesForTests(SeriesWithSource(source));
                var delayBadge = (Border)chart.FindName("DelayBadge");
                var paneDelayBadge = (Border)chart.FindName("PaneDelayBadge");

                Assert.AreEqual(Visibility.Visible, delayBadge.Visibility, $"{source} header badge");
                Assert.AreEqual(Visibility.Visible, paneDelayBadge.Visibility, $"{source} pane badge");
                Assert.AreEqual(DelayedTooltip, delayBadge.ToolTip);
                Assert.AreEqual(DelayedTooltip, paneDelayBadge.ToolTip);
                Assert.AreEqual(source, chart.DataSourceLabel);
                return true;
            });
        }
    }

    [TestMethod]
    public void UpdateSubtitle_NonDelayedSources_HideBothDelayBadges()
    {
        foreach (var source in new[] { "Eastmoney", "Tencent", null })
        {
            OnUiThread(chart =>
            {
                chart.ApplySeriesForTests(source is null ? null : SeriesWithSource(source));
                var delayBadge = (Border)chart.FindName("DelayBadge");
                var paneDelayBadge = (Border)chart.FindName("PaneDelayBadge");

                Assert.AreEqual(Visibility.Collapsed, delayBadge.Visibility, $"{source ?? "<null>"} header badge");
                Assert.AreEqual(Visibility.Collapsed, paneDelayBadge.Visibility, $"{source ?? "<null>"} pane badge");
                Assert.AreEqual(DelayedTooltip, delayBadge.ToolTip);
                Assert.AreEqual(DelayedTooltip, paneDelayBadge.ToolTip);

                if (source is null)
                {
                    chart.ApplySeriesForTests(SeriesWithSource(null));
                    Assert.AreEqual(Visibility.Collapsed, delayBadge.Visibility, "null source header badge");
                    Assert.AreEqual(Visibility.Collapsed, paneDelayBadge.Visibility, "null source pane badge");
                }
                return true;
            });
        }
    }

    [TestMethod]
    public void SetPaneMode_ShowsPaneHeaderPanelAndLabel()
    {
        OnUiThread(chart =>
        {
            var panel = (StackPanel)chart.FindName("PaneHeaderPanel");
            var label = (TextBlock)chart.FindName("PaneLabelText");
            var headerRow = (Grid)chart.FindName("HeaderRow");

            Assert.AreEqual(Visibility.Collapsed, panel.Visibility);

            chart.SetPaneMode("Daily");

            Assert.AreEqual(Visibility.Visible, panel.Visibility);
            Assert.AreEqual("Daily", label.Text);
            Assert.AreEqual(Visibility.Collapsed, headerRow.Visibility);
            return true;
        });
    }

    [TestMethod]
    public void ChartViewXaml_PaneHeaderAndDelayBadges_UseDelayTextAndTrimming()
    {
        OnUiThread(chart =>
        {
            var panel = (StackPanel)chart.FindName("PaneHeaderPanel");
            var label = (TextBlock)chart.FindName("PaneLabelText");
            var paneDelayBadge = (Border)chart.FindName("PaneDelayBadge");
            var delayBadge = (Border)chart.FindName("DelayBadge");

            Assert.AreEqual(Orientation.Horizontal, panel.Orientation);
            Assert.AreSame(label, panel.Children[0]);
            Assert.AreSame(paneDelayBadge, panel.Children[1]);
            Assert.AreEqual(120, label.MaxWidth);
            Assert.AreEqual(TextTrimming.CharacterEllipsis, label.TextTrimming);
            Assert.AreEqual(Visibility.Collapsed, paneDelayBadge.Visibility);
            Assert.AreEqual("DELAY", ((TextBlock)paneDelayBadge.Child).Text);
            Assert.AreEqual("DELAY", ((TextBlock)delayBadge.Child).Text);
            return true;
        });
    }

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
    public void FormatSourceLabel_YahooFinance_Unchanged()
    {
        Assert.AreEqual("Yahoo Finance", ChartView.FormatSourceLabel("Yahoo Finance"));
    }

    [TestMethod]
    public void FormatSourceLabel_Stooq_Unchanged()
    {
        Assert.AreEqual("Stooq", ChartView.FormatSourceLabel("Stooq"));
    }

    [TestMethod]
    public void FormatSourceLabel_Eastmoney_Unchanged()
    {
        Assert.AreEqual("Eastmoney", ChartView.FormatSourceLabel("Eastmoney"));
    }

    [TestMethod]
    public void FormatSourceLabel_NullSource_ShowsPending()
    {
        Assert.AreEqual("Data source pending", ChartView.FormatSourceLabel(null));
    }

    [TestMethod]
    public void FormatSourceLabel_BlankSource_ShowsPending()
    {
        Assert.AreEqual("Data source pending", ChartView.FormatSourceLabel("  "));
    }

    [TestMethod]
    public void IsDelayedSource_YahooFinance_IsDelayed()
    {
        Assert.IsTrue(ChartView.IsDelayedSource("Yahoo Finance"));
    }

    [TestMethod]
    public void IsDelayedSource_Stooq_IsDelayed()
    {
        Assert.IsTrue(ChartView.IsDelayedSource("Stooq"));
    }

    [TestMethod]
    public void IsDelayedSource_CaseInsensitive_IsDelayed()
    {
        Assert.IsTrue(ChartView.IsDelayedSource("yahoo finance"));
        Assert.IsTrue(ChartView.IsDelayedSource("STOOQ"));
    }

    [TestMethod]
    public void IsDelayedSource_Eastmoney_IsNotDelayed()
    {
        Assert.IsFalse(ChartView.IsDelayedSource("Eastmoney"));
    }

    [TestMethod]
    public void IsDelayedSource_Tencent_IsNotDelayed()
    {
        Assert.IsFalse(ChartView.IsDelayedSource("Tencent"));
    }

    [TestMethod]
    public void IsDelayedSource_NullSource_IsNotDelayed()
    {
        Assert.IsFalse(ChartView.IsDelayedSource(null));
    }

    [TestMethod]
    public void IsDelayedSource_BlankSource_IsNotDelayed()
    {
        Assert.IsFalse(ChartView.IsDelayedSource("  "));
    }

    [TestMethod]
    public void IsDelayedSource_CompositeYahooFirst_IsDelayed()
    {
        Assert.IsTrue(ChartView.IsDelayedSource("Yahoo Finance + Eastmoney 5m→60m"));
    }

    [TestMethod]
    public void IsDelayedSource_CompositeYahooSecond_IsDelayed()
    {
        Assert.IsTrue(ChartView.IsDelayedSource("Eastmoney + Yahoo Finance"));
    }

    [TestMethod]
    public void IsDelayedSource_CompositeStooq_IsDelayed()
    {
        Assert.IsTrue(ChartView.IsDelayedSource("Eastmoney + Stooq"));
    }

    [TestMethod]
    public void IsDelayedSource_CompositeWithoutDelayedSource_IsNotDelayed()
    {
        Assert.IsFalse(ChartView.IsDelayedSource("Eastmoney + Tencent 1m→60m"));
    }

    [TestMethod]
    public void IsDelayedSource_TencentCompositeArrowLabel_IsNotDelayed()
    {
        Assert.IsFalse(ChartView.IsDelayedSource("Tencent 1m→60m"));
    }

    [TestMethod]
    public void IsDataDelayed_ClosedMarketYahoo_IsFalse()
    {
        Assert.IsFalse(ChartView.IsDataDelayed("Yahoo Finance", marketClosed: true, Now.AddHours(-2), 5, Now));
    }

    [TestMethod]
    public void IsDataDelayed_ClosedMarketStaleEastmoney_IsFalse()
    {
        Assert.IsFalse(ChartView.IsDataDelayed("Eastmoney", marketClosed: true, Now.AddHours(-2), 5, Now));
    }

    [TestMethod]
    public void IsDataDelayed_OpenMarketYahoo_IsTrue()
    {
        Assert.IsTrue(ChartView.IsDataDelayed("Yahoo Finance", marketClosed: false, null, 0, Now));
    }

    [TestMethod]
    public void IsDataDelayed_OpenMarketFreshEastmoney_IsFalse()
    {
        Assert.IsFalse(ChartView.IsDataDelayed("Eastmoney", marketClosed: false, Now.AddMinutes(-2), 5, Now));
    }

    [TestMethod]
    public void IsDataDelayed_OpenMarketOneMinuteBarPastBarEnd_IsTrue()
    {
        Assert.IsTrue(ChartView.IsDataDelayed("Eastmoney", marketClosed: false, Now.AddMinutes(-3), 1, Now));
    }

    [TestMethod]
    public void IsDataDelayed_OpenMarketFiveMinuteBarInsideBucket_IsFalse()
    {
        Assert.IsFalse(ChartView.IsDataDelayed("Eastmoney", marketClosed: false, Now.AddMinutes(-4), 5, Now));
    }

    [TestMethod]
    public void IsDataDelayed_OpenMarketDailyBarSameDay_IsFalse()
    {
        Assert.IsFalse(ChartView.IsDataDelayed("Eastmoney", marketClosed: false, Now.Date, 0, Now));
    }

    [TestMethod]
    public void IsDataDelayed_OpenMarketRealtimeFedDelayedCompositeFreshHourlyBar_IsFalse()
    {
        var barTime = new DateTime(2026, 1, 5, 9, 30, 0);
        var now = new DateTime(2026, 1, 5, 10, 0, 0);
        Assert.IsFalse(ChartView.IsDataDelayed(
            "Yahoo Finance + Eastmoney", marketClosed: false, barTime, 60, now, isRealtimeFed: true));
    }

    [TestMethod]
    public void IsDataDelayed_OpenMarketRealtimeFedDelayedCompositeStaleHourlyBar_IsTrue()
    {
        var barTime = new DateTime(2026, 1, 5, 9, 30, 0);
        var now = new DateTime(2026, 1, 5, 11, 0, 0);
        Assert.IsTrue(ChartView.IsDataDelayed(
            "Yahoo Finance + Eastmoney", marketClosed: false, barTime, 60, now, isRealtimeFed: true));
    }

    [TestMethod]
    public void IsDataDelayed_OpenMarketRealtimeFedStooqFresh_IsFalse()
    {
        Assert.IsFalse(ChartView.IsDataDelayed(
            "Stooq", marketClosed: false, Now.AddMinutes(-5), 5, Now, isRealtimeFed: true));
    }

    [TestMethod]
    public void IsDataDelayed_OpenMarketRealtimeFedEastmoneyFiveMinuteBarPastBarEnd_IsTrue()
    {
        var barTime = new DateTime(2026, 1, 5, 9, 55, 0);
        var now = new DateTime(2026, 1, 5, 10, 2, 0);
        Assert.IsTrue(ChartView.IsDataDelayed(
            "Eastmoney", marketClosed: false, barTime, 5, now, isRealtimeFed: true));
    }

    [TestMethod]
    public void IsDataDelayed_ClosedMarketRealtimeFedStale_IsFalse()
    {
        Assert.IsFalse(ChartView.IsDataDelayed(
            "Eastmoney", marketClosed: true, Now.AddHours(-2), 5, Now, isRealtimeFed: true));
        Assert.IsFalse(ChartView.IsDataDelayed(
            "Yahoo Finance + Eastmoney", marketClosed: true, Now.AddHours(-2), 60, Now, isRealtimeFed: true));
    }

    [TestMethod]
    public void ExchangeNowLocal_Hsi_ConvertsUtcToChinaStandardTime()
    {
        var utc = new DateTime(2026, 1, 2, 2, 0, 0, DateTimeKind.Utc);
        Assert.AreEqual(new DateTime(2026, 1, 2, 10, 0, 0), ChartView.ExchangeNowLocal(Hsi, utc));
    }

    [TestMethod]
    public void UpdateSubtitle_ClosedMarketYahoo_HidesBothDelayBadgesAndShowsSourceOnly()
    {
        OnUiThread(chart =>
        {
            chart.SetMarket(new MarketIndex { Id = "none", Sessions = Array.Empty<MarketSession>() });
            chart.ApplySeriesForTests(SeriesWithSource("Yahoo Finance"));
            var delayBadge = (Border)chart.FindName("DelayBadge");
            var paneDelayBadge = (Border)chart.FindName("PaneDelayBadge");

            Assert.AreEqual(Visibility.Collapsed, delayBadge.Visibility);
            Assert.AreEqual(Visibility.Collapsed, paneDelayBadge.Visibility);
            Assert.AreEqual("Yahoo Finance", chart.DataSourceLabel);
            return true;
        });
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
