using ChartAnalysis.Models;
using ChartAnalysis.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

/// <summary>
/// Contract tests for the JSON instruction sent to the AI. Slice 3 extends the
/// instruction so the redesigned Analysis sections are requested explicitly while
/// keeping the existing request pipeline untouched.
/// </summary>
[TestClass]
public sealed class AiPromptContractTests
{
    private static string Instruction => AiAnalysisService.BuildJsonInstruction(AnalysisStrategy.Swing);

    [TestMethod]
    public void BuildJsonInstruction_RequiresBullAndBearProbabilitiesSummingTo100()
    {
        var instruction = Instruction;

        StringAssert.Contains(instruction, "bullProbability");
        StringAssert.Contains(instruction, "bearProbability");
        StringAssert.Contains(instruction, "0-100");
        StringAssert.Contains(instruction, "sum to 100");
    }

    [TestMethod]
    public void BuildJsonInstruction_RequiresStructuredPriceLadder()
    {
        var instruction = Instruction;

        StringAssert.Contains(instruction, "priceLadder");
        StringAssert.Contains(instruction, "\"price\"");
        StringAssert.Contains(instruction, "\"label\"");
        StringAssert.Contains(instruction, "\"side\"");
        StringAssert.Contains(instruction, "\"probability\"");
        StringAssert.Contains(instruction, "\"reason\"");
        StringAssert.Contains(instruction, "resistance");
        StringAssert.Contains(instruction, "support");
        StringAssert.Contains(instruction, "two nearest meaningful levels above");
        StringAssert.Contains(instruction, "two nearest meaningful levels below");
        StringAssert.Contains(instruction, "Do not duplicate the current price as a ladder row");
    }

    [TestMethod]
    public void BuildJsonInstruction_RequiresNullableNewsHighlightWithoutInventedCitations()
    {
        var instruction = Instruction;

        StringAssert.Contains(instruction, "newsHighlight");
        StringAssert.Contains(instruction, "headline");
        StringAssert.Contains(instruction, "source");
        StringAssert.Contains(instruction, "age");
        StringAssert.Contains(instruction, "summary");
        StringAssert.Contains(instruction, "Copy headline, source and age only from the supplied news context");
        StringAssert.Contains(instruction, "Use null when no relevant supplied item exists");
        StringAssert.Contains(instruction, "never invent headlines, sources, ages or citations");
    }

    [TestMethod]
    public void BuildJsonInstruction_DocumentsDisplayMappingsForRedesignedSections()
    {
        var instruction = Instruction;

        StringAssert.Contains(instruction, "AI Executive Insight");
        StringAssert.Contains(instruction, "Recommendation");
        StringAssert.Contains(instruction, "bullets");
        StringAssert.Contains(instruction, "chips");
        StringAssert.Contains(instruction, "PRICE NOW");
        StringAssert.Contains(instruction, "verdict badges");
    }

    [TestMethod]
    public void BuildJsonInstruction_ReplacesDecisionTimeframeForEveryStrategy()
    {
        foreach (var strategy in new[]
                 {
                     AnalysisStrategy.Swing,
                     AnalysisStrategy.Scalping,
                     AnalysisStrategy.Investing
                 })
        {
            var instruction = AiAnalysisService.BuildJsonInstruction(strategy);

            Assert.IsFalse(instruction.Contains("__DECISION_TIMEFRAME__"), $"Placeholder left for {strategy}.");
            StringAssert.Contains(instruction, "bullProbability");
            StringAssert.Contains(instruction, "priceLadder");
            StringAssert.Contains(instruction, "newsHighlight");
        }
    }
}
