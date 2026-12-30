using System.Text.Json;
using ChartAnalysis.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class NewsfeedImportantOnlyTests
{
    [TestMethod]
    public void ImportantOnly_DefaultsToTrue()
    {
        Assert.IsTrue(new NewsfeedSettings().ImportantOnly);
    }

    [TestMethod]
    public void ImportantOnly_LegacyDocumentWithoutProperty_DeserializesAsTrue()
    {
        var settings = JsonSerializer.Deserialize<NewsfeedSettings>(
            "{\"Version\":1,\"RefreshIntervalSeconds\":60}")!;

        Assert.IsTrue(settings.ImportantOnly);
    }

    [TestMethod]
    public void ImportantOnly_FalseInJson_DeserializesAsFalse()
    {
        var settings = JsonSerializer.Deserialize<NewsfeedSettings>(
            "{\"ImportantOnly\":false}")!;

        Assert.IsFalse(settings.ImportantOnly);
    }

    [TestMethod]
    public void ImportantOnly_False_RoundTripsThroughSerialization()
    {
        var json = JsonSerializer.Serialize(new NewsfeedSettings { ImportantOnly = false });
        var settings = JsonSerializer.Deserialize<NewsfeedSettings>(json)!;

        Assert.IsFalse(settings.ImportantOnly);
    }

    [TestMethod]
    public void Clone_PreservesImportantOnly_TrueAndFalse()
    {
        Assert.IsTrue(new NewsfeedSettings { ImportantOnly = true }.Clone().ImportantOnly);
        Assert.IsFalse(new NewsfeedSettings { ImportantOnly = false }.Clone().ImportantOnly);
    }
}
