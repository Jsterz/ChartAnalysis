using ChartAnalysis.Models;
using ChartAnalysis.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class MarketRealtimeWindowTests
{
    private static readonly MarketIndex Hsi = IndexCatalog.FindById("hsi")
        ?? throw new InvalidOperationException("HSI index is missing from the catalog.");

    private static readonly MarketIndex NoSessions = new()
    {
        Id = "none",
        TimeZoneId = "UTC",
        Sessions = Array.Empty<MarketSession>(),
    };

    // 2026-01-02 is a Friday and 2026-01-03 is a Saturday. HKT is UTC+8 with no DST.
    private static DateTime Hkt(int month, int day, int hour, int minute, int second = 0) =>
        new DateTime(2026, month, day, hour, minute, second, DateTimeKind.Utc).AddHours(-8);

    [TestMethod]
    public void IsRealtimeWindow_HsiWeekdayTimes_MatchExpectedWindow()
    {
        Assert.IsTrue(MarketTimeService.IsRealtimeWindow(Hsi, Hkt(1, 2, 10, 0, 0)), "10:00 HKT should be in window");
        Assert.IsTrue(MarketTimeService.IsRealtimeWindow(Hsi, Hkt(1, 2, 12, 30, 0)), "12:30 HKT lunch gap should be in window");
        Assert.IsTrue(MarketTimeService.IsRealtimeWindow(Hsi, Hkt(1, 2, 16, 0, 0)), "16:00 HKT close boundary should be in window");
        Assert.IsTrue(MarketTimeService.IsRealtimeWindow(Hsi, Hkt(1, 2, 16, 0, 30)), "16:00:30 HKT grace should be in window");
        Assert.IsFalse(MarketTimeService.IsRealtimeWindow(Hsi, Hkt(1, 2, 16, 1, 0)), "16:01 HKT should be past grace");
    }

    [TestMethod]
    public void IsRealtimeWindow_HsiWeekend_IsFalse()
    {
        Assert.IsFalse(MarketTimeService.IsRealtimeWindow(Hsi, Hkt(1, 3, 10, 0, 0)), "Saturday 10:00 HKT should be outside window");
    }

    [TestMethod]
    public void IsRealtimeWindow_IndexWithNoSessions_IsFalse()
    {
        Assert.IsFalse(MarketTimeService.IsRealtimeWindow(NoSessions, Hkt(1, 2, 10, 0, 0)), "No sessions should never be in window");
    }
}
