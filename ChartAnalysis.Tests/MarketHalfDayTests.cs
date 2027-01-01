using ChartAnalysis.Models;
using ChartAnalysis.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class MarketHalfDayTests
{
    private static readonly MarketIndex Hsi = IndexCatalog.FindById("hsi")
        ?? throw new InvalidOperationException("HSI index is missing from the catalog.");

    private static readonly MarketIndex Dow = IndexCatalog.FindById("dow")
        ?? throw new InvalidOperationException("Dow index is missing from the catalog.");

    // 2026-12-31 is a Thursday and a modelled HSI half-day (12:00 HKT close).
    // HKT is UTC+8 with no DST, so the UTC instant is the local time minus eight hours.
    private static DateTime HktIn(int year, int month, int day, int hour, int minute, int second = 0) =>
        new DateTime(year, month, day, hour, minute, second, DateTimeKind.Utc).AddHours(-8);

    private static DateTime Hkt(int month, int day, int hour, int minute, int second = 0) =>
        HktIn(2026, month, day, hour, minute, second);

    [TestMethod]
    public void IsMarketOpen_HsiHalfDay_ClosesAtNoon()
    {
        Assert.IsTrue(MarketTimeService.IsMarketOpen(Hsi, Hkt(12, 31, 10, 0, 0)), "10:00 HKT half-day morning should be open");
        Assert.IsFalse(MarketTimeService.IsMarketOpen(Hsi, Hkt(12, 31, 12, 0, 0)), "12:00 HKT half-day close should be closed");
        Assert.IsFalse(MarketTimeService.IsMarketOpen(Hsi, Hkt(12, 31, 13, 30, 0)), "13:30 HKT dropped afternoon session should be closed");
    }

    [TestMethod]
    public void IsRealtimeWindow_HsiHalfDay_EndsAt1201Hkt()
    {
        Assert.IsTrue(MarketTimeService.IsRealtimeWindow(Hsi, Hkt(12, 31, 12, 0, 30)), "12:00:30 HKT half-day grace should be in window");
        Assert.IsFalse(MarketTimeService.IsRealtimeWindow(Hsi, Hkt(12, 31, 12, 1, 0)), "12:01 HKT half-day should be past grace");
        Assert.IsFalse(MarketTimeService.IsRealtimeWindow(Hsi, Hkt(12, 31, 15, 0, 0)), "15:00 HKT half-day afternoon should be out of window");
    }

    [TestMethod]
    public void IsRealtimeWindow_HsiChristmasEve2026_IsHalfDay()
    {
        Assert.IsTrue(MarketTimeService.IsRealtimeWindow(Hsi, Hkt(12, 24, 12, 0, 30)), "Dec 24 12:00:30 HKT grace should be in window");
        Assert.IsFalse(MarketTimeService.IsRealtimeWindow(Hsi, Hkt(12, 24, 12, 1, 0)), "Dec 24 12:01 HKT should be past grace");
        Assert.IsFalse(MarketTimeService.IsRealtimeWindow(Hsi, Hkt(12, 24, 16, 0, 0)), "Dec 24 16:00 HKT should be out of window");
    }

    [TestMethod]
    public void IsRealtimeWindow_HsiNormalDay_IsUnaffected()
    {
        Assert.IsTrue(MarketTimeService.IsRealtimeWindow(Hsi, Hkt(12, 30, 16, 0, 30)), "Dec 30 16:00:30 HKT grace should be in window");
        Assert.IsFalse(MarketTimeService.IsRealtimeWindow(Hsi, Hkt(12, 30, 16, 1, 0)), "Dec 30 16:01 HKT should be past grace");
    }

    [TestMethod]
    public void GetNextMarketOpenUtc_AfterHsiHalfDayClose_SkipsDroppedAfternoonSession()
    {
        // 2026-12-31 is a Thursday half-day. The 13:00 HKT afternoon session is dropped, so the
        // next open is the next weekday's 09:30 HKT (Friday 2027-01-01 is a public holiday, but
        // public holidays are not modelled, so it is returned as the next weekday).
        var next = MarketTimeService.GetNextMarketOpenUtc(Hsi, Hkt(12, 31, 12, 30, 0));
        Assert.IsNotNull(next, "Half-day close should still have a next open");
        var local = MarketTimeService.ToMarketLocalTime(Hsi, next.Value);
        Assert.AreEqual(new DateTime(2027, 1, 1, 9, 30, 0), local, "Next open after the half-day close should be the next weekday 09:30 HKT");
        Assert.AreNotEqual(new DateTime(2026, 12, 31, 13, 0, 0), local, "Dropped afternoon session must never be returned");
    }

    [TestMethod]
    public void GetNextMarketOpenUtc_AfterHsiHalfDayCloseOnFriday_SkipsWeekend()
    {
        // 2027-12-31 is a Friday half-day; the next weekday is Monday 2028-01-03 (Sat/Sun skipped).
        var next = MarketTimeService.GetNextMarketOpenUtc(Hsi, HktIn(2027, 12, 31, 12, 30, 0));
        Assert.IsNotNull(next, "Half-day close should still have a next open");
        var local = MarketTimeService.ToMarketLocalTime(Hsi, next.Value);
        Assert.AreEqual(new DateTime(2028, 1, 3, 9, 30, 0), local, "Next open after the Friday half-day should be Monday 09:30 HKT");
    }

    [TestMethod]
    public void NonHsiIndex_OnDec31_KeepsFullDayWindow()
    {
        Assert.AreEqual(0, Dow.EarlyCloses.Count, "Non-HSI indices should have no early closes");

        // 2026-12-31 16:00:30 ET (EST, UTC-5) is 21:00:30 UTC; 16:01 ET is 21:01 UTC.
        var dowGrace = new DateTime(2026, 12, 31, 21, 0, 30, DateTimeKind.Utc);
        var dowPastGrace = new DateTime(2026, 12, 31, 21, 1, 0, DateTimeKind.Utc);
        Assert.IsTrue(MarketTimeService.IsRealtimeWindow(Dow, dowGrace), "Dow 16:00:30 ET grace should be in window on Dec 31");
        Assert.IsFalse(MarketTimeService.IsRealtimeWindow(Dow, dowPastGrace), "Dow 16:01 ET should be past grace on Dec 31");
    }
}
