using System;
using ChartAnalysis.Controls;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class ChartViewMarketClosedTests
{
    private static readonly DateTime Now = new(2026, 1, 5, 10, 0, 0, DateTimeKind.Utc);

    [TestMethod]
    public void ShouldRunLiveTimer_ClosedWithPositiveInterval_ReturnsFalse()
    {
        Assert.IsFalse(ChartView.ShouldRunLiveTimer(marketClosed: true, TimeSpan.FromSeconds(60)));
    }

    [TestMethod]
    public void ShouldRunLiveTimer_ClosedWithZeroInterval_ReturnsFalse()
    {
        Assert.IsFalse(ChartView.ShouldRunLiveTimer(marketClosed: true, TimeSpan.Zero));
    }

    [TestMethod]
    public void ShouldRunLiveTimer_OpenWithZeroInterval_ReturnsFalse()
    {
        Assert.IsFalse(ChartView.ShouldRunLiveTimer(marketClosed: false, TimeSpan.Zero));
    }

    [TestMethod]
    public void ShouldRunLiveTimer_OpenWithPositiveInterval_ReturnsTrue()
    {
        Assert.IsTrue(ChartView.ShouldRunLiveTimer(marketClosed: false, TimeSpan.FromSeconds(60)));
    }

    [TestMethod]
    public void MarketWakeDelay_NullNextOpen_ReturnsOneSecond()
    {
        Assert.AreEqual(TimeSpan.FromSeconds(1), ChartView.MarketWakeDelay(Now, null));
    }

    [TestMethod]
    public void MarketWakeDelay_NextOpenInThePast_ReturnsOneSecond()
    {
        Assert.AreEqual(TimeSpan.FromSeconds(1), ChartView.MarketWakeDelay(Now, Now.AddMinutes(-5)));
    }

    [TestMethod]
    public void MarketWakeDelay_NextOpenFiveHundredMillisecondsAhead_ReturnsOneSecond()
    {
        Assert.AreEqual(TimeSpan.FromSeconds(1), ChartView.MarketWakeDelay(Now, Now.AddMilliseconds(500)));
    }

    [TestMethod]
    public void MarketWakeDelay_NextOpenFiveMinutesAhead_ReturnsFiveMinutes()
    {
        Assert.AreEqual(TimeSpan.FromMinutes(5), ChartView.MarketWakeDelay(Now, Now.AddMinutes(5)));
    }

    [TestMethod]
    public void MarketWakeDelay_NextOpenTwoDaysAhead_ReturnsTwoDays()
    {
        Assert.AreEqual(TimeSpan.FromDays(2), ChartView.MarketWakeDelay(Now, Now.AddDays(2)));
    }

    [TestMethod]
    public void ShouldShowLiveBadge_ClosedWithFreshBar_ReturnsFalse()
    {
        Assert.IsFalse(ChartView.ShouldShowLiveBadge(
            isIntraday: true,
            lastBarUtc: Now.AddMinutes(-1),
            exchangeNow: Now,
            marketClosed: true));
    }

    [TestMethod]
    public void ShouldShowLiveBadge_OpenWithIntradayBarFiveMinutesOld_ReturnsTrue()
    {
        Assert.IsTrue(ChartView.ShouldShowLiveBadge(
            isIntraday: true,
            lastBarUtc: Now.AddMinutes(-5),
            exchangeNow: Now,
            marketClosed: false));
    }

    [TestMethod]
    public void ShouldShowLiveBadge_OpenWithBarTwentyOneMinutesOld_ReturnsFalse()
    {
        Assert.IsFalse(ChartView.ShouldShowLiveBadge(
            isIntraday: true,
            lastBarUtc: Now.AddMinutes(-21),
            exchangeNow: Now,
            marketClosed: false));
    }

    [TestMethod]
    public void ShouldShowLiveBadge_OpenNonIntraday_ReturnsFalse()
    {
        Assert.IsFalse(ChartView.ShouldShowLiveBadge(
            isIntraday: false,
            lastBarUtc: Now.AddMinutes(-1),
            exchangeNow: Now,
            marketClosed: false));
    }

    [TestMethod]
    public void ShouldShowLiveBadge_OpenWithNullBar_ReturnsFalse()
    {
        Assert.IsFalse(ChartView.ShouldShowLiveBadge(
            isIntraday: true,
            lastBarUtc: null,
            exchangeNow: Now,
            marketClosed: false));
    }
}
