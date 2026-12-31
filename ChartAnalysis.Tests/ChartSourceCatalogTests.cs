using ChartAnalysis.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

/// <summary>
/// Contract tests pinning the chart source catalog: 22 sources in the documented order,
/// all search fields populated, and only the four keyless wired sources flagged as wired.
/// </summary>
[TestClass]
public sealed class ChartSourceCatalogTests
{
    private static readonly string[] ExpectedFirstFour =
    {
        "Yahoo Finance",
        "Stooq",
        "Tencent Finance",
        "Sina Finance",
    };

    private static readonly string[] ExpectedWired =
    {
        "Yahoo Finance",
        "Stooq",
        "Eastmoney",
        "Tencent Finance",
    };

    [TestMethod]
    public void All_ContainsExactly22Sources()
    {
        Assert.AreEqual(22, ChartSourceCatalog.All.Count);
    }

    [TestMethod]
    public void All_FirstFourAndLastAreInTheExpectedOrder()
    {
        var all = ChartSourceCatalog.All;
        for (var i = 0; i < ExpectedFirstFour.Length; i++)
        {
            Assert.AreEqual(ExpectedFirstFour[i], all[i].Name, $"Name at index {i}.");
        }

        Assert.AreEqual("TickDB", all[^1].Name);
    }

    [TestMethod]
    public void All_AccessIsKeylessForFirst12AndFreeApiKeyForLast10()
    {
        var all = ChartSourceCatalog.All;
        for (var i = 0; i < all.Count; i++)
        {
            var expected = i < 12 ? "Keyless" : "Free API key";
            Assert.AreEqual(expected, all[i].Access, $"Access for {all[i].Name}.");
        }
    }

    [TestMethod]
    public void All_WiredSetIsExactlyTheFourWiredSources()
    {
        var wired = ChartSourceCatalog.All
            .Where(s => s.Wired)
            .Select(s => s.Name)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();

        CollectionAssert.AreEqual(
            ExpectedWired.OrderBy(n => n, StringComparer.Ordinal).ToArray(),
            wired);
    }

    [TestMethod]
    public void All_EverySourceHasNonEmptyFields()
    {
        foreach (var source in ChartSourceCatalog.All)
        {
            Assert.IsFalse(string.IsNullOrWhiteSpace(source.Name), "Name is blank.");
            Assert.IsFalse(string.IsNullOrWhiteSpace(source.HsiSymbol), $"HsiSymbol is blank for {source.Name}.");
            Assert.IsFalse(string.IsNullOrWhiteSpace(source.Intervals), $"Intervals are blank for {source.Name}.");
            Assert.IsFalse(string.IsNullOrWhiteSpace(source.Volume), $"Volume is blank for {source.Name}.");
            Assert.IsFalse(string.IsNullOrWhiteSpace(source.Timing), $"Timing is blank for {source.Name}.");
        }
    }

    [TestMethod]
    public void Find_IsCaseInsensitive_AndReturnsNullForUnknownOrBlank()
    {
        var yahoo = ChartSourceCatalog.Find("yahoo finance");
        Assert.IsNotNull(yahoo);
        Assert.AreEqual("Yahoo Finance", yahoo.Name);

        Assert.IsNull(ChartSourceCatalog.Find("nope"));
        Assert.IsNull(ChartSourceCatalog.Find(""));
        Assert.IsNull(ChartSourceCatalog.Find("   "));
        Assert.IsNull(ChartSourceCatalog.Find(null));
    }

    [TestMethod]
    public void HsiVolumeNote_IsNonEmpty()
    {
        Assert.IsFalse(string.IsNullOrWhiteSpace(ChartSourceCatalog.HsiVolumeNote));
    }
}
