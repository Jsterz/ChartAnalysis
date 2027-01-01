using System;
using System.Linq;
using ChartAnalysis.Controls;
using ChartAnalysis.Models;
using ChartAnalysis.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class MarketIndexSwitchTests
{
    private static readonly MarketIndex Hsi = IndexCatalog.FindById("hsi")
        ?? throw new InvalidOperationException("HSI index is missing from the catalog.");
    private static readonly MarketIndex Dow = IndexCatalog.FindById("dow")
        ?? throw new InvalidOperationException("Dow index is missing from the catalog.");

    [TestMethod]
    public void SwitchTargetMarkets_HaveDifferentSessionStateAtSameInstant()
    {
        // Monday 2026-01-05 02:00 UTC: 10:00 HKT Monday (HSI morning session)
        // and 21:00 EST Sunday (New York closed).
        var utc = new DateTime(2026, 1, 5, 2, 0, 0, DateTimeKind.Utc);

        Assert.IsTrue(MarketTimeService.IsMarketOpen(Hsi, utc), "10:00 HKT Monday should be in the HSI morning session");
        Assert.IsTrue(MarketTimeService.IsRealtimeWindow(Hsi, utc), "10:00 HKT Monday should be in the HSI real-time window");
        Assert.IsFalse(MarketTimeService.IsMarketOpen(Dow, utc), "21:00 EST Sunday should be closed for the Dow");
        Assert.IsFalse(MarketTimeService.IsRealtimeWindow(Dow, utc), "21:00 EST Sunday should be outside the Dow real-time window");

        Assert.IsTrue(ChartView.IsMarketClosedAt(Dow, utc), "Dow chart panes should be closed at 21:00 EST Sunday");
        Assert.IsFalse(ChartView.IsMarketClosedAt(Hsi, utc), "HSI chart panes should be open at 10:00 HKT Monday");

        var date = new DateOnly(2026, 1, 5);
        Assert.AreEqual(2, MarketTimeService.SessionsForDate(Hsi, date).Count, "HSI has its lunch split (morning + afternoon)");
        Assert.AreEqual(1, MarketTimeService.SessionsForDate(Dow, date).Count, "Dow trades one continuous session");
    }

    [TestMethod]
    public void NextOpen_UsesEachMarketSessionsAndTimeZone()
    {
        // Monday 2026-01-05 22:00 UTC is 17:00 EST (after the Dow's 16:00 close).
        var dowUtc = new DateTime(2026, 1, 5, 22, 0, 0, DateTimeKind.Utc);
        var dowNext = MarketTimeService.GetNextMarketOpenUtc(Dow, dowUtc);
        Assert.IsTrue(dowNext.HasValue, "Dow should have a next open");
        Assert.AreEqual(
            new DateTime(2026, 1, 6, 14, 30, 0, DateTimeKind.Utc),
            dowNext!.Value,
            "Dow should open next at 09:30 EST on 6 Jan 2026");

        // Monday 2026-01-05 09:00 UTC is 17:00 HKT (after the HSI's 16:00 close).
        var hsiUtc = new DateTime(2026, 1, 5, 9, 0, 0, DateTimeKind.Utc);
        var hsiNext = MarketTimeService.GetNextMarketOpenUtc(Hsi, hsiUtc);
        Assert.IsTrue(hsiNext.HasValue, "HSI should have a next open");
        Assert.AreEqual(
            new DateTime(2026, 1, 6, 1, 30, 0, DateTimeKind.Utc),
            hsiNext!.Value,
            "HSI should open next at 09:30 HKT on 6 Jan 2026");
    }

    [TestMethod]
    public void IndexConstituents_SwitchReplacesHeadingSubtitleAndRows()
    {
        Assert.AreEqual(30, Dow.Heavyweights.Count, "Dow Jones has 30 constituents");
        Assert.AreEqual("Dow Jones heavyweights", $"{Dow.ShortName} heavyweights");
        Assert.AreEqual(
            "Change distribution of 30 constituents",
            $"Change distribution of {Dow.Heavyweights.Count} constituents");

        var rows = IndexCatalog.WithIndexRow(Dow, Dow.Heavyweights);
        Assert.AreEqual(Dow.Heavyweights.Count + 1, rows.Count, "The star index row sits ahead of the constituents");
        Assert.IsTrue(rows[0].IsIndex, "Row 0 is the synthetic index row");

        var expectedCodes = Dow.Heavyweights.Select(constituent => constituent.Code).ToArray();
        var actualCodes = rows.Skip(1).Select(row => row.Code).ToArray();
        CollectionAssert.AreEqual(expectedCodes, actualCodes, "Constituent rows keep the Dow order");
    }
}
