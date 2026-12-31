using System;
using ChartAnalysis.Controls;
using ChartAnalysis.Models;
using ChartAnalysis.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class ChartViewRealtimeWindowTests
{
    private static readonly MarketIndex Hsi = IndexCatalog.FindById("hsi")
        ?? throw new InvalidOperationException("HSI index is missing from the catalog.");

    // 2026-01-02 is a Friday and 2026-01-03 is a Saturday. HKT is UTC+8 with no DST.
    private static DateTime Hkt(int month, int day, int hour, int minute, int second = 0) =>
        new DateTime(2026, month, day, hour, minute, second, DateTimeKind.Utc).AddHours(-8);

    [TestMethod]
    public void IsMarketClosedAt_NullMarket_IsFalse()
    {
        Assert.IsFalse(ChartView.IsMarketClosedAt(null, Hkt(1, 2, 10, 0, 0)));
        Assert.IsFalse(ChartView.IsMarketClosedAt(null, Hkt(1, 3, 10, 0, 0)));
    }

    [TestMethod]
    public void IsMarketClosedAt_HsiWeekdayTimes_MatchExpectedWindow()
    {
        Assert.IsFalse(ChartView.IsMarketClosedAt(Hsi, Hkt(1, 2, 10, 0, 0)), "10:00 HKT should be open");
        Assert.IsFalse(ChartView.IsMarketClosedAt(Hsi, Hkt(1, 2, 12, 30, 0)), "12:30 HKT lunch gap should be open");
        Assert.IsFalse(ChartView.IsMarketClosedAt(Hsi, Hkt(1, 2, 16, 0, 0)), "16:00 HKT close boundary should be open");
        Assert.IsFalse(ChartView.IsMarketClosedAt(Hsi, Hkt(1, 2, 16, 0, 30)), "16:00:30 HKT grace should be open");
        Assert.IsTrue(ChartView.IsMarketClosedAt(Hsi, Hkt(1, 2, 16, 1, 0)), "16:01 HKT should be closed");
    }

    [TestMethod]
    public void IsMarketClosedAt_HsiSaturday_IsTrue()
    {
        Assert.IsTrue(ChartView.IsMarketClosedAt(Hsi, Hkt(1, 3, 10, 0, 0)), "Saturday 10:00 HKT should be closed");
    }
}
