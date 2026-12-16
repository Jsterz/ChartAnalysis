using ChartAnalysis.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

[TestClass]
public sealed class ContractSmokeTests
{
    [TestMethod]
    public void AnalysisResult_NewInstance_HasEmptyPredictions()
    {
        var result = new AnalysisResult();

        Assert.IsNotNull(result.Predictions);
        Assert.AreEqual(0, result.Predictions.Count);
    }
}
