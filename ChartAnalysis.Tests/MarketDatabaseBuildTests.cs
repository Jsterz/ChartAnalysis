using ChartAnalysis.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class MarketDatabaseBuildTests
{
    [TestMethod]
    public void ParseArguments_Defaults_ReturnDefaultPathAndHsi()
    {
        var parsed = MarketDatabaseBuild.ParseArguments(new[] { "build-db" });

        Assert.AreEqual((MarketDataStore.DefaultPath, "hkHSI"), parsed);
    }

    [TestMethod]
    public void ParseArguments_DbAndSymbol_AreParsed()
    {
        var parsed = MarketDatabaseBuild.ParseArguments(new[]
        {
            "build-db", "--db", "C:\\tmp\\m.db", "--symbol", "hk00700"
        });

        Assert.AreEqual(("C:\\tmp\\m.db", "hk00700"), parsed);
    }

    [TestMethod]
    public void ParseArguments_MissingSymbolValue_KeepsDefaultSymbol()
    {
        var parsed = MarketDatabaseBuild.ParseArguments(new[] { "build-db", "--symbol" });

        Assert.AreEqual("hkHSI", parsed.Symbol);
    }
}
