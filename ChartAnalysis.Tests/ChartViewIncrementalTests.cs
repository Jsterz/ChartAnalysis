using System;
using ChartAnalysis.Controls;
using ChartAnalysis.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class ChartViewIncrementalTests
{
    private static readonly DateTime FetchedAt = new(2026, 1, 5, 10, 0, 0, DateTimeKind.Utc);

    private static ChartSymbol Symbol(string key = "AAPL") =>
        new(key, "Apple", "AAPL", "aapl", "aapl");

    private static ChartSeries Series(string symbol, ChartTimeframe timeframe) =>
        new(symbol, "Apple", timeframe, Array.Empty<PriceBar>(), "Test", FetchedAt, false, 0);

    [TestMethod]
    public void KnownSeriesFor_NullCurrent_ReturnsNull()
    {
        Assert.IsNull(ChartView.KnownSeriesFor(null, Symbol(), ChartTimeframe.OneDay));
    }

    [TestMethod]
    public void KnownSeriesFor_MatchingSymbolAndTimeframe_ReturnsCurrent()
    {
        var current = Series("AAPL", ChartTimeframe.OneDay);

        var result = ChartView.KnownSeriesFor(current, Symbol("AAPL"), ChartTimeframe.OneDay);

        Assert.AreSame(current, result);
    }

    [TestMethod]
    public void KnownSeriesFor_DifferentSymbolKey_ReturnsNull()
    {
        var current = Series("AAPL", ChartTimeframe.OneDay);

        Assert.IsNull(ChartView.KnownSeriesFor(current, Symbol("MSFT"), ChartTimeframe.OneDay));
    }

    [TestMethod]
    public void KnownSeriesFor_DifferentSymbolKeyCase_ReturnsNull()
    {
        var current = Series("AAPL", ChartTimeframe.OneDay);

        Assert.IsNull(ChartView.KnownSeriesFor(current, Symbol("aapl"), ChartTimeframe.OneDay));
    }

    [TestMethod]
    public void KnownSeriesFor_DifferentTimeframe_ReturnsNull()
    {
        var current = Series("AAPL", ChartTimeframe.OneDay);

        Assert.IsNull(ChartView.KnownSeriesFor(current, Symbol("AAPL"), ChartTimeframe.OneMonth));
    }
}
