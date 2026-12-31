using ChartAnalysis.Models;
using ChartAnalysis.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class ChartSharedPriceTests
{
    private static readonly DateTime T0 = new(2026, 12, 30, 10, 0, 0);

    private static ChartPricePoint Point(
        string symbol = "hkHSI",
        double price = 100,
        DateTime? time = null,
        double? previousClose = null,
        int barMinutes = 5,
        string source = "Tencent") =>
        new(symbol, price, time, previousClose, barMinutes, source);

    private static PriceBar Bar(DateTime time, double close) =>
        new(time, close, close + 1, close - 1, close, 100);

    private static ChartSeries Series(
        IReadOnlyList<PriceBar> bars,
        double? previousClose = null,
        int barMinutes = 5,
        string source = "Tencent",
        string symbol = "hkHSI") =>
        new(
            symbol,
            "HSI",
            ChartTimeframe.OneDay,
            bars,
            source,
            new DateTime(2026, 12, 30, 0, 0, 0, DateTimeKind.Utc),
            isIntraday: true,
            barMinutes: barMinutes,
            previousClose: previousClose);

    [TestMethod]
    public void Resolve_NullOrEmptyList_ReturnsNull()
    {
        Assert.IsNull(ChartSharedPriceResolver.Resolve(null!));
        Assert.IsNull(ChartSharedPriceResolver.Resolve(Array.Empty<ChartPricePoint?>()));
        Assert.IsNull(ChartSharedPriceResolver.Resolve(new ChartPricePoint?[] { null, null }));
    }

    [TestMethod]
    public void Resolve_SingleValidPoint_ReturnsIt()
    {
        var shared = ChartSharedPriceResolver.Resolve(new ChartPricePoint?[] { Point(price: 123.45, time: T0) });

        Assert.IsNotNull(shared);
        Assert.AreEqual(123.45, shared.Value.Price);
        Assert.AreEqual(T0, shared.Value.Time);
    }

    [TestMethod]
    public void Resolve_FreshestTimeWins_RegardlessOfOrder()
    {
        var older = Point(price: 100, time: T0, source: "old");
        var newer = Point(price: 200, time: T0.AddMinutes(5), source: "new");
        var oldest = Point(price: 50, time: T0.AddMinutes(-5), source: "oldest");

        var forward = ChartSharedPriceResolver.Resolve(new ChartPricePoint?[] { older, newer, oldest });
        var reverse = ChartSharedPriceResolver.Resolve(new ChartPricePoint?[] { oldest, newer, older });

        Assert.IsNotNull(forward);
        Assert.AreEqual(200, forward.Value.Price);
        Assert.AreEqual("new", forward.Value.Source);
        Assert.AreEqual(forward, reverse);
    }

    [TestMethod]
    public void Resolve_NullTimeLosesToDatedPoint()
    {
        var undated = Point(price: 300, time: null, barMinutes: 1, source: "undated");
        var dated = Point(price: 100, time: T0, barMinutes: 60, source: "dated");

        var shared = ChartSharedPriceResolver.Resolve(new ChartPricePoint?[] { undated, dated });

        Assert.IsNotNull(shared);
        Assert.AreEqual(100, shared.Value.Price);
        Assert.AreEqual(T0, shared.Value.Time);
        Assert.AreEqual("dated", shared.Value.Source);
    }

    [TestMethod]
    public void Resolve_EqualTime_SmallerBarMinutesWins()
    {
        var daily = Point(price: 10, time: T0, barMinutes: 1440);
        var hourly = Point(price: 20, time: T0, barMinutes: 60);
        var five = Point(price: 30, time: T0, barMinutes: 5);

        var shared = ChartSharedPriceResolver.Resolve(new ChartPricePoint?[] { daily, hourly, five });

        Assert.IsNotNull(shared);
        Assert.AreEqual(30, shared.Value.Price);

        var hourlyOnly = ChartSharedPriceResolver.Resolve(new ChartPricePoint?[] { daily, hourly });
        Assert.IsNotNull(hourlyOnly);
        Assert.AreEqual(20, hourlyOnly.Value.Price);
    }

    [TestMethod]
    public void Resolve_EqualTimeAndBarMinutes_KeepsEarlierPoint()
    {
        var first = Point(price: 11, time: T0, barMinutes: 5, source: "first");
        var second = Point(price: 22, time: T0, barMinutes: 5, source: "second");

        var shared = ChartSharedPriceResolver.Resolve(new ChartPricePoint?[] { first, second });

        Assert.IsNotNull(shared);
        Assert.AreEqual(11, shared.Value.Price);
        Assert.AreEqual("first", shared.Value.Source);
    }

    [TestMethod]
    public void Resolve_FiltersBySymbolKey_WhenProvided()
    {
        var other = Point(symbol: "hk00700", price: 999, time: T0.AddMinutes(10));
        var matching = Point(symbol: "hkHSI", price: 100, time: T0);

        var shared = ChartSharedPriceResolver.Resolve(new ChartPricePoint?[] { other, matching }, "hkHSI");

        Assert.IsNotNull(shared);
        Assert.AreEqual(100, shared.Value.Price);
    }

    [TestMethod]
    public void Resolve_BlankSymbolKey_DoesNotFilter()
    {
        var other = Point(symbol: "hk00700", price: 999, time: T0.AddMinutes(5));
        var matching = Point(symbol: "hkHSI", price: 100, time: T0);

        var shared = ChartSharedPriceResolver.Resolve(new ChartPricePoint?[] { matching, other }, "  ");

        Assert.IsNotNull(shared);
        Assert.AreEqual(999, shared.Value.Price);
    }

    [TestMethod]
    public void Resolve_InvalidPrices_AreIgnored()
    {
        var bad = new ChartPricePoint?[]
        {
            Point(price: double.NaN, time: T0.AddMinutes(10)),
            Point(price: double.PositiveInfinity, time: T0.AddMinutes(10)),
            Point(price: double.NegativeInfinity, time: T0.AddMinutes(10)),
            Point(price: 0, time: T0.AddMinutes(10)),
            Point(price: -5, time: T0.AddMinutes(10)),
            Point(price: 42, time: T0),
        };

        var shared = ChartSharedPriceResolver.Resolve(bad);

        Assert.IsNotNull(shared);
        Assert.AreEqual(42, shared.Value.Price);
    }

    [TestMethod]
    public void Resolve_OnlyInvalidPrices_ReturnsNull()
    {
        var shared = ChartSharedPriceResolver.Resolve(new ChartPricePoint?[]
        {
            Point(price: double.NaN, time: T0),
            Point(price: 0, time: T0),
            Point(price: -1, time: T0),
        });

        Assert.IsNull(shared);
    }

    [TestMethod]
    public void Resolve_CarriesPreviousCloseAndSource()
    {
        var shared = ChartSharedPriceResolver.Resolve(new ChartPricePoint?[]
        {
            Point(price: 22717.89, time: T0, previousClose: 22600.5, source: "Tencent"),
        });

        Assert.IsNotNull(shared);
        Assert.AreEqual(22717.89, shared.Value.Price);
        Assert.AreEqual(22600.5, shared.Value.PreviousClose);
        Assert.AreEqual(T0, shared.Value.Time);
        Assert.AreEqual("Tencent", shared.Value.Source);
    }

    [TestMethod]
    public void FromSeries_NullOrEmptyOrInvalidClose_ReturnsNull()
    {
        Assert.IsNull(ChartSharedPriceResolver.FromSeries(null));
        Assert.IsNull(ChartSharedPriceResolver.FromSeries(Series(Array.Empty<PriceBar>())));
        Assert.IsNull(ChartSharedPriceResolver.FromSeries(Series(new[] { Bar(T0, double.NaN) })));
        Assert.IsNull(ChartSharedPriceResolver.FromSeries(Series(new[] { Bar(T0, double.PositiveInfinity) })));
        Assert.IsNull(ChartSharedPriceResolver.FromSeries(Series(new[] { Bar(T0, 0) })));
        Assert.IsNull(ChartSharedPriceResolver.FromSeries(Series(new[] { Bar(T0, -3) })));
    }

    [TestMethod]
    public void FromSeries_MapsLastBarAndMetadata()
    {
        var series = Series(
            new[] { Bar(T0, 90), Bar(T0.AddMinutes(5), 100) },
            previousClose: 95,
            barMinutes: 5,
            source: "Tencent",
            symbol: "hkHSI");

        var point = ChartSharedPriceResolver.FromSeries(series);

        Assert.IsNotNull(point);
        Assert.AreEqual("hkHSI", point.Value.SymbolKey);
        Assert.AreEqual(100, point.Value.Price);
        Assert.AreEqual(T0.AddMinutes(5), point.Value.Time);
        Assert.AreEqual(95, point.Value.PreviousClose);
        Assert.AreEqual(5, point.Value.BarMinutes);
        Assert.AreEqual("Tencent", point.Value.Source);
    }

    [TestMethod]
    public void FromSeries_NonPositiveOrNonFinitePreviousClose_BecomesNull()
    {
        var bars = new[] { Bar(T0, 100) };

        Assert.IsNull(ChartSharedPriceResolver.FromSeries(Series(bars, previousClose: 0))!.Value.PreviousClose);
        Assert.IsNull(ChartSharedPriceResolver.FromSeries(Series(bars, previousClose: -1))!.Value.PreviousClose);
        Assert.IsNull(ChartSharedPriceResolver.FromSeries(Series(bars, previousClose: double.NaN))!.Value.PreviousClose);
        Assert.IsNull(ChartSharedPriceResolver.FromSeries(Series(bars, previousClose: null))!.Value.PreviousClose);
    }
}
