using System.Collections.ObjectModel;
using ChartAnalysis.Models;
using ChartAnalysis.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

/// <summary>
/// Tests for Slice 10: the synthetic index row helpers. IndexCatalog builds
/// the row, WithIndexRow prepends it to a constituent list, and
/// HeavyweightSync must keep the bound row instances when both sides start
/// with the index row.
/// </summary>
[TestClass]
public sealed class IndexRowTests
{
    private static List<string> TrackChanges(IndexConstituent constituent)
    {
        var raised = new List<string>();
        constituent.PropertyChanged += (_, e) => raised.Add(e.PropertyName ?? string.Empty);
        return raised;
    }

    // ----------------------------------------------------------- CreateIndexRow

    [TestMethod]
    public void CreateIndexRow_DefaultIndex_HasExpectedFields()
    {
        var row = IndexCatalog.CreateIndexRow(IndexCatalog.DefaultIndex);

        Assert.AreEqual(0, row.Rank);
        Assert.AreEqual("HSI", row.Code);
        Assert.AreEqual("Hang Seng Index", row.Name);
        Assert.AreEqual(0, row.Weight);
        Assert.AreEqual("hkHSI", row.QuoteSymbol);
        Assert.IsTrue(row.IsIndex);
        Assert.AreEqual("★", row.RankText);
        Assert.AreEqual(string.Empty, row.WeightText);
        Assert.AreEqual(row.Name, row.NameWithWeight);
    }

    // ------------------------------------------------------------ WithIndexRow

    [TestMethod]
    public void WithIndexRow_PrependsIndexRowInOrder()
    {
        var index = IndexCatalog.DefaultIndex;
        var constituents = index.Heavyweights.Take(3).ToArray();

        var rows = IndexCatalog.WithIndexRow(index, constituents);

        Assert.AreEqual(constituents.Length + 1, rows.Count);
        Assert.IsTrue(rows[0].IsIndex);
        Assert.AreEqual(index.ShortName, rows[0].Code);
        Assert.AreEqual(index.ChartQuoteSymbol, rows[0].QuoteSymbol);
        for (var i = 0; i < constituents.Length; i++)
        {
            Assert.IsFalse(rows[i + 1].IsIndex);
            Assert.AreSame(constituents[i], rows[i + 1]);
        }
    }

    [TestMethod]
    public void WithIndexRow_NullConstituents_ReturnsIndexRowOnly()
    {
        var index = IndexCatalog.DefaultIndex;

        var rows = IndexCatalog.WithIndexRow(index, null!);

        Assert.AreEqual(1, rows.Count);
        Assert.IsTrue(rows[0].IsIndex);
        Assert.AreEqual(index.ShortName, rows[0].Code);
    }

    // --------------------------------------------------------- HeavyweightSync

    [TestMethod]
    public void Sync_WithIndexRowFirst_KeepsExistingRowInstancesAndCopiesIsIndex()
    {
        var index = IndexCatalog.DefaultIndex;
        var constituents = index.Heavyweights.Take(3).ToArray();
        var target = new ObservableCollection<IndexConstituent>(
            IndexCatalog.WithIndexRow(index, constituents).Select(row => row.Clone()));
        target[0].IsIndex = false;
        target[1].IsIndex = false;
        var originalRows = target.ToArray();

        var source = IndexCatalog.WithIndexRow(
            index,
            constituents.Select(row => row.Clone()).ToList());
        source[1].IsIndex = true;

        HeavyweightSync.Sync(target, source);

        Assert.AreEqual(originalRows.Length, target.Count);
        for (var i = 0; i < originalRows.Length; i++)
        {
            Assert.IsTrue(ReferenceEquals(originalRows[i], target[i]), $"row {i} instance replaced");
        }
        Assert.IsTrue(target[0].IsIndex);
        Assert.IsTrue(target[1].IsIndex);
        Assert.IsFalse(target[2].IsIndex);
        Assert.AreEqual("★", target[0].RankText);
        Assert.AreEqual(target[1].Name, target[1].NameWithWeight);
    }

    // ------------------------------------------------------ Notifications

    [TestMethod]
    public void IsIndex_Changed_RaisesPropertyChangedForRankTextAndNameWithWeight()
    {
        var row = new IndexConstituent { Rank = 4, Name = "HSBC Holdings", Weight = 8.91 };
        var raised = TrackChanges(row);

        row.IsIndex = true;

        CollectionAssert.AreEquivalent(
            new[]
            {
                nameof(IndexConstituent.IsIndex),
                nameof(IndexConstituent.RankText),
                nameof(IndexConstituent.NameWithWeight),
            },
            raised);
        Assert.AreEqual("★", row.RankText);
        Assert.AreEqual("HSBC Holdings", row.NameWithWeight);

        // Reassigning the same value stays quiet.
        raised.Clear();
        row.IsIndex = true;
        Assert.AreEqual(0, raised.Count);

        raised.Clear();
        row.IsIndex = false;
        CollectionAssert.AreEquivalent(
            new[]
            {
                nameof(IndexConstituent.IsIndex),
                nameof(IndexConstituent.RankText),
                nameof(IndexConstituent.NameWithWeight),
            },
            raised);
        Assert.AreEqual("4", row.RankText);
        Assert.AreEqual("8.91% - HSBC Holdings", row.NameWithWeight);
    }

    [TestMethod]
    public void Rank_Changed_RaisesRankText_AndCopyFromCopiesIsIndex()
    {
        var row = new IndexConstituent { Rank = 1 };
        var raised = TrackChanges(row);

        row.Rank = 2;

        CollectionAssert.AreEquivalent(
            new[] { nameof(IndexConstituent.Rank), nameof(IndexConstituent.RankText) },
            raised);
        Assert.AreEqual("2", row.RankText);

        var source = IndexCatalog.CreateIndexRow(IndexCatalog.DefaultIndex);
        var copy = new IndexConstituent();
        copy.CopyFrom(source);

        Assert.IsTrue(copy.IsIndex);
        Assert.AreEqual("★", copy.RankText);
        Assert.AreEqual(source.Name, copy.NameWithWeight);
    }
}
