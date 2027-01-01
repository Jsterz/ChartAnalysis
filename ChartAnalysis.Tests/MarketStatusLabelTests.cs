using ChartAnalysis.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class MarketStatusLabelTests
{
    [TestMethod]
    public void MarketStatusLabel_MarketOpen_ReturnsOpen()
    {
        Assert.AreEqual("OPEN", MainWindow.MarketStatusLabel(true));
    }

    [TestMethod]
    public void MarketStatusLabel_MarketClosed_ReturnsClosed()
    {
        Assert.AreEqual("CLOSED", MainWindow.MarketStatusLabel(false));
    }

    [TestMethod]
    public void FindHeavyweightRow_MatchesIndexAndConstituentRowsCaseInsensitively()
    {
        var indexRow = new IndexConstituent { IsIndex = true, QuoteSymbol = "hkHSI", ChangePercent = 0.22 };
        var tencent = new IndexConstituent { Code = "0700", QuoteSymbol = "hk00700", ChangePercent = -0.62 };
        var rows = new[] { indexRow, tencent };

        Assert.AreSame(indexRow, MainWindow.FindHeavyweightRow(rows, "hkHSI"));
        Assert.AreSame(tencent, MainWindow.FindHeavyweightRow(rows, "HK00700"));
        Assert.AreSame(indexRow, MainWindow.FindHeavyweightRow(rows, " hkHSI "));
    }

    [TestMethod]
    public void FindHeavyweightRow_NoMatchOrBlankKey_ReturnsNull()
    {
        var rows = new[] { new IndexConstituent { QuoteSymbol = "hk00700" } };

        Assert.IsNull(MainWindow.FindHeavyweightRow(rows, "hk00005"));
        Assert.IsNull(MainWindow.FindHeavyweightRow(rows, ""));
        Assert.IsNull(MainWindow.FindHeavyweightRow(rows, null));
        Assert.IsNull(MainWindow.FindHeavyweightRow(rows, "  "));
    }
}
