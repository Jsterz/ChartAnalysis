using ChartAnalysis.Models;
using ChartAnalysis.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class ChartSeriesCacheTests
{
    private static ChartSymbol Symbol(string key) =>
        new(key, key + " display", key + ".Y", key, key + ".S");

    private static ChartSeries Series(string symbolKey, ChartTimeframe timeframe, string source = "test") =>
        new(
            symbolKey,
            symbolKey + " display",
            timeframe,
            new[]
            {
                new PriceBar(new DateTime(2026, 1, 5, 10, 0, 0), 10, 11, 9, 10.5, 100),
            },
            source,
            new DateTime(2026, 1, 5, 10, 5, 0, DateTimeKind.Utc),
            isIntraday: false,
            barMinutes: 0);

    [TestMethod]
    public void Store_ThenTryGet_SameSymbolAndTimeframe_ReturnsStoredSeries()
    {
        var cache = new ChartSeriesCache();
        var symbol = Symbol("hk00700");
        var series = Series("hk00700", ChartTimeframe.OneDay);

        cache.Store(symbol, ChartTimeframe.OneDay, series);

        Assert.AreEqual(1, cache.Count);
        Assert.IsTrue(cache.TryGet(symbol, ChartTimeframe.OneDay, out var found));
        Assert.AreSame(series, found);
    }

    [TestMethod]
    public void TryGet_DifferentSymbolOrTimeframe_Misses()
    {
        var cache = new ChartSeriesCache();
        var symbol = Symbol("hk00700");
        cache.Store(symbol, ChartTimeframe.OneDay, Series("hk00700", ChartTimeframe.OneDay));

        Assert.IsFalse(cache.TryGet(Symbol("usAAPL"), ChartTimeframe.OneDay, out var otherSymbol));
        Assert.IsNull(otherSymbol);
        Assert.IsFalse(cache.TryGet(symbol, ChartTimeframe.OneYear, out var otherTimeframe));
        Assert.IsNull(otherTimeframe);
        Assert.AreEqual(1, cache.Count);
    }

    [TestMethod]
    public void KeyComparison_IsOrdinal_SoCaseVariantsAreDistinct()
    {
        var cache = new ChartSeriesCache();
        var lower = Symbol("hk00700");
        var upper = Symbol("HK00700");
        var series = Series("hk00700", ChartTimeframe.OneDay);

        cache.Store(lower, ChartTimeframe.OneDay, series);

        Assert.IsFalse(cache.TryGet(upper, ChartTimeframe.OneDay, out _));
        Assert.IsTrue(cache.TryGet(lower, ChartTimeframe.OneDay, out _));
    }

    [TestMethod]
    public void Store_SameKey_ReplacesExistingEntry()
    {
        var cache = new ChartSeriesCache();
        var symbol = Symbol("hk00700");
        var original = Series("hk00700", ChartTimeframe.OneDay, "first");
        var replacement = Series("hk00700", ChartTimeframe.OneDay, "second");

        cache.Store(symbol, ChartTimeframe.OneDay, original);
        cache.Store(symbol, ChartTimeframe.OneDay, replacement);

        Assert.AreEqual(1, cache.Count);
        Assert.IsTrue(cache.TryGet(symbol, ChartTimeframe.OneDay, out var found));
        Assert.AreSame(replacement, found);
        Assert.AreEqual("second", found.Source);
    }

    [TestMethod]
    public void Clear_RemovesAllEntries()
    {
        var cache = new ChartSeriesCache();
        var first = Symbol("hk00700");
        var second = Symbol("usAAPL");
        cache.Store(first, ChartTimeframe.OneDay, Series("hk00700", ChartTimeframe.OneDay));
        cache.Store(second, ChartTimeframe.OneYear, Series("usAAPL", ChartTimeframe.OneYear));
        Assert.AreEqual(2, cache.Count);

        cache.Clear();

        Assert.AreEqual(0, cache.Count);
        Assert.IsFalse(cache.TryGet(first, ChartTimeframe.OneDay, out _));
        Assert.IsFalse(cache.TryGet(second, ChartTimeframe.OneYear, out _));

        // The cache stays usable after clearing.
        var after = Series("hk00700", ChartTimeframe.OneDay);
        cache.Store(first, ChartTimeframe.OneDay, after);
        Assert.IsTrue(cache.TryGet(first, ChartTimeframe.OneDay, out var found));
        Assert.AreSame(after, found);
    }

    [TestMethod]
    public void TryGet_NullSymbolOrBlankKey_ReturnsFalse()
    {
        var cache = new ChartSeriesCache();

        Assert.IsFalse(cache.TryGet(null, ChartTimeframe.OneDay, out var nullSymbol));
        Assert.IsNull(nullSymbol);

        Assert.IsFalse(cache.TryGet(Symbol(""), ChartTimeframe.OneDay, out var emptyKey));
        Assert.IsNull(emptyKey);

        Assert.IsFalse(cache.TryGet(Symbol("   "), ChartTimeframe.OneDay, out var whitespaceKey));
        Assert.IsNull(whitespaceKey);

        Assert.IsFalse(cache.TryGet(new ChartSymbol(null!, "null key", "", "", ""), ChartTimeframe.OneDay, out var nullKey));
        Assert.IsNull(nullKey);
    }

    [TestMethod]
    public void Store_BlankKey_IsNoOp()
    {
        var cache = new ChartSeriesCache();
        var series = Series("", ChartTimeframe.OneDay);

        cache.Store(Symbol(""), ChartTimeframe.OneDay, series);
        cache.Store(Symbol("   "), ChartTimeframe.OneDay, series);
        cache.Store(new ChartSymbol(null!, "null key", "", "", ""), ChartTimeframe.OneDay, series);

        Assert.AreEqual(0, cache.Count);
        Assert.IsFalse(cache.TryGet(Symbol(""), ChartTimeframe.OneDay, out _));
    }

    [TestMethod]
    public void Store_NullSymbol_ThrowsArgumentNullException()
    {
        var cache = new ChartSeriesCache();

        Assert.ThrowsException<ArgumentNullException>(
            () => cache.Store(null!, ChartTimeframe.OneDay, Series("hk00700", ChartTimeframe.OneDay)));
        Assert.AreEqual(0, cache.Count);
    }

    [TestMethod]
    public void Store_NullSeries_ThrowsArgumentNullException()
    {
        var cache = new ChartSeriesCache();

        Assert.ThrowsException<ArgumentNullException>(
            () => cache.Store(Symbol("hk00700"), ChartTimeframe.OneDay, null!));
        Assert.AreEqual(0, cache.Count);
    }
}
