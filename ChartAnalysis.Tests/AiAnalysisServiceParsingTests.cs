using ChartAnalysis.Models;
using ChartAnalysis.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

/// <summary>
/// Parsing tests for the Slice 4 additions to the AI response contract: the strict JSON
/// reader fills the bull/bear probability split, the structured price ladder, and the
/// news highlight. Responses that predate the new fields keep parsing exactly as before,
/// and broken JSON still falls back to the lenient reader without throwing.
/// </summary>
[TestClass]
public sealed class AiAnalysisServiceParsingTests
{
    private const string FullNewResponse = """
        {
          "trend": "Bullish",
          "trendConfidence": "72",
          "reversalSignal": "None",
          "reversalProbability": "10",
          "currentPrice": 22354.21,
          "bullProbability": 62.5,
          "bearProbability": 37.5,
          "possibleSignals": ["Hidden bearish divergence"],
          "signalBias": "Bullish",
          "visibleTimeframes": ["1D", "1h"],
          "decisionTimeframe": "1h",
          "reversalTimeframe": "1h",
          "swingHorizon": "a few hours up to under 1 day",
          "timeframe": "1h",
          "dataQuality": "Good",
          "indicators": ["MA20", "RSI14"],
          "supportLevels": ["22100"],
          "resistanceLevels": ["22600"],
          "priceLadder": [
            { "price": 22600.5, "label": "Resistance 1", "side": "resistance", "probability": 45, "reason": "Prior swing high" },
            { "price": 22880, "label": "Resistance 2", "side": "Resistance", "probability": 20, "reason": "Measured move" },
            { "price": 22100, "label": "Support 1", "side": "support", "probability": 55, "reason": "Gap fill zone" },
            { "price": 21800, "label": "Support 2", "side": "support", "probability": null, "reason": "Weekly low" }
          ],
          "predictions": [
            {
              "label": "Continuation Bull",
              "probability": 62,
              "target1": "22600",
              "target1Probability": 45,
              "target1Reason": "Prior swing high",
              "target2": "22880",
              "target2Probability": 20,
              "target2Reason": "Measured move"
            }
          ],
          "evidence": ["Higher lows on 1h"],
          "newsContext": "CPI release tomorrow",
          "newsHighlight": {
            "headline": "Fed officials signal slower rate path",
            "source": "Reuters",
            "age": "2 hours ago",
            "summary": "Policymakers leaned dovish in latest remarks."
          },
          "rationale": "Price holds above the rising 1h 20 EMA.",
          "recommendation": "Buy pullbacks toward 22100 support.",
          "riskNote": "News risk around CPI."
        }
        """;

    private const string OldFieldOnlyResponse = """
        {
          "trend": "Bearish",
          "trendConfidence": "High",
          "reversalSignal": "Bullish reversal",
          "reversalProbability": "35%",
          "currentPrice": 22100.55,
          "possibleSignals": ["Failed breakout"],
          "signalBias": "Bearish",
          "visibleTimeframes": ["4h"],
          "decisionTimeframe": "4h",
          "reversalTimeframe": "4h",
          "swingHorizon": "a few hours up to under 1 day",
          "timeframe": "4h",
          "dataQuality": "Readable",
          "indicators": ["RSI14"],
          "supportLevels": ["21800"],
          "resistanceLevels": ["22600"],
          "predictions": [
            { "label": "Reversal Bull", "probability": 35, "target1": "22600" }
          ],
          "evidence": ["Lower highs"],
          "newsContext": "not provided",
          "rationale": "Sellers defended the 4h supply zone.",
          "recommendation": "Wait for a reclaim of 22600.",
          "riskNote": "Choppy tape."
        }
        """;

    [TestMethod]
    public void ParseResult_FullNewResponse_ParsesProbabilitiesLadderAndNews()
    {
        var result = AiAnalysisService.ParseResult(FullNewResponse);

        // Legacy contract keeps working alongside the new fields.
        Assert.AreEqual("Bullish", result.Trend);
        Assert.AreEqual(22354.21m, result.CurrentPrice);
        Assert.AreEqual(1, result.Predictions.Count);
        Assert.AreEqual(62m, result.Predictions[0].Probability);

        // Bull/bear split, exactly as returned (already percentages).
        Assert.AreEqual(62.5m, result.BullProbability);
        Assert.AreEqual(37.5m, result.BearProbability);

        // Structured ladder: every row with a price survives.
        Assert.AreEqual(4, result.PriceLadder.Count);
        Assert.AreEqual(22600.5m, result.PriceLadder[0].Price);
        Assert.AreEqual("Resistance 1", result.PriceLadder[0].Label);
        Assert.AreEqual("resistance", result.PriceLadder[0].Side);
        Assert.AreEqual(45m, result.PriceLadder[0].Probability);
        Assert.AreEqual("Prior swing high", result.PriceLadder[0].Reason);

        // Side is lowercased whatever casing the model used.
        Assert.AreEqual("resistance", result.PriceLadder[1].Side);

        // An explicit JSON null probability stays null rather than becoming 0.
        Assert.IsNull(result.PriceLadder[3].Probability);

        // News highlight copied from the response, not invented.
        Assert.IsNotNull(result.NewsHighlight);
        Assert.AreEqual("Fed officials signal slower rate path", result.NewsHighlight.Headline);
        Assert.AreEqual("Reuters", result.NewsHighlight.Source);
        Assert.AreEqual("2 hours ago", result.NewsHighlight.Age);
        Assert.AreEqual("Policymakers leaned dovish in latest remarks.", result.NewsHighlight.Summary);
    }

    [TestMethod]
    public void ParseResult_OldFieldOnlyResponse_KeepsNewFieldsAtDefaults()
    {
        var result = AiAnalysisService.ParseResult(OldFieldOnlyResponse);

        // Legacy parsing is untouched by the new schema.
        Assert.AreEqual("Bearish", result.Trend);
        Assert.AreEqual("High", result.TrendConfidence);
        Assert.AreEqual("Bullish reversal", result.ReversalSignal);
        Assert.AreEqual(22100.55m, result.CurrentPrice);
        CollectionAssert.AreEqual(new List<string> { "Failed breakout" }, result.PossibleSignals);
        CollectionAssert.AreEqual(new List<string> { "21800" }, result.SupportLevels);
        Assert.AreEqual(1, result.Predictions.Count);
        Assert.AreEqual(35m, result.Predictions[0].Probability);
        Assert.AreEqual("Sellers defended the 4h supply zone.", result.Rationale);

        // New fields stay at their null/empty defaults - nothing is invented.
        Assert.IsNull(result.BullProbability);
        Assert.IsNull(result.BearProbability);
        Assert.AreEqual(0, result.PriceLadder.Count);
        Assert.IsNull(result.NewsHighlight);
    }

    [TestMethod]
    public void ParseResult_StringNumerics_ParseLikePlainNumbers()
    {
        const string response = """
            {
              "currentPrice": "22,354.21",
              "bullProbability": "62.5%",
              "bearProbability": "37.5%",
              "priceLadder": [
                { "price": "22,600", "label": "R1", "side": "resistance", "probability": "45%" }
              ]
            }
            """;

        var result = AiAnalysisService.ParseResult(response);

        Assert.AreEqual(22354.21m, result.CurrentPrice);
        Assert.AreEqual(62.5m, result.BullProbability);
        Assert.AreEqual(37.5m, result.BearProbability);
        Assert.AreEqual(1, result.PriceLadder.Count);
        Assert.AreEqual(22600m, result.PriceLadder[0].Price);
        Assert.AreEqual(45m, result.PriceLadder[0].Probability);
    }

    [TestMethod]
    public void ParseResult_FractionProbabilities_AreScaledToPercentages()
    {
        const string fractionResponse = """
            {
              "bullProbability": 0.62,
              "bearProbability": 0.38,
              "priceLadder": [
                { "price": 22600, "label": "R1", "side": "resistance", "probability": 0.45 },
                { "price": 22100, "label": "S1", "side": "support", "probability": 0.55 }
              ]
            }
            """;

        var result = AiAnalysisService.ParseResult(fractionResponse);

        // 0-1 fractions are normalized to percentages before display, mirroring the
        // prediction-panel convention.
        Assert.AreEqual(62m, result.BullProbability);
        Assert.AreEqual(38m, result.BearProbability);
        Assert.AreEqual(45m, result.PriceLadder[0].Probability);
        Assert.AreEqual(55m, result.PriceLadder[1].Probability);

        // A single supplied fraction still counts as a fraction.
        var singleSide = AiAnalysisService.ParseResult("""{ "bullProbability": 0.62 }""");
        Assert.AreEqual(62m, singleSide.BullProbability);
        Assert.IsNull(singleSide.BearProbability);
    }

    [TestMethod]
    public void ParseResult_PredictionFractions_StayRawForTheDisplayConvention()
    {
        const string response = """
            {
              "predictions": [
                { "label": "Continuation Bull", "probability": 0.62 },
                { "label": "Continuation Bear", "probability": 0.38 }
              ]
            }
            """;

        var result = AiAnalysisService.ParseResult(response);

        // Predictions keep their raw 0-1 fractions: GetDisplayablePredictionScenarios
        // normalizes them at display time, and that existing convention is untouched.
        Assert.AreEqual(0.62m, result.Predictions[0].Probability);
        Assert.AreEqual(0.38m, result.Predictions[1].Probability);
    }

    [TestMethod]
    public void ParseResult_LadderRowsWithoutValidPrice_AreDiscarded()
    {
        const string response = """
            {
              "priceLadder": [
                { "label": "Missing price", "side": "support" },
                "not an object",
                { "price": "not readable", "label": "Unreadable", "side": "resistance" },
                { "price": 22600, "label": "Valid", "side": "resistance" }
              ]
            }
            """;

        var result = AiAnalysisService.ParseResult(response);

        Assert.AreEqual(1, result.PriceLadder.Count);
        Assert.AreEqual(22600m, result.PriceLadder[0].Price);
        Assert.AreEqual("Valid", result.PriceLadder[0].Label);
        Assert.AreEqual("resistance", result.PriceLadder[0].Side);
    }

    [TestMethod]
    public void ParseResult_LadderAliasesTrimmingAndSideCasing_AreNormalized()
    {
        const string response = """
            {
              "priceLadder": [
                {
                  "price": "22,600.50",
                  "name": "  Resistance 1  ",
                  "kind": "Resistance",
                  "percent": "45%",
                  "rationale": "  Prior swing high  "
                },
                { "price": 22100, "type": "Support", "chance": 55 }
              ]
            }
            """;

        var result = AiAnalysisService.ParseResult(response);

        Assert.AreEqual(2, result.PriceLadder.Count);

        var first = result.PriceLadder[0];
        Assert.AreEqual(22600.50m, first.Price);
        Assert.AreEqual("Resistance 1", first.Label);
        Assert.AreEqual("resistance", first.Side);
        Assert.AreEqual(45m, first.Probability);
        Assert.AreEqual("Prior swing high", first.Reason);

        // Unspecified optional strings default to empty instead of null.
        var second = result.PriceLadder[1];
        Assert.AreEqual(22100m, second.Price);
        Assert.AreEqual(string.Empty, second.Label);
        Assert.AreEqual("support", second.Side);
        Assert.AreEqual(55m, second.Probability);
        Assert.AreEqual(string.Empty, second.Reason);
    }

    [TestMethod]
    public void ParseResult_BlankOrMissingNewsHighlight_ReturnsNull()
    {
        // Missing, JSON null and non-object values all mean "no highlight".
        Assert.IsNull(AiAnalysisService.ParseResult("""{ "newsContext": "CPI tomorrow" }""").NewsHighlight);
        Assert.IsNull(AiAnalysisService.ParseResult("""{ "newsHighlight": null }""").NewsHighlight);
        Assert.IsNull(AiAnalysisService.ParseResult("""{ "newsHighlight": "not provided" }""").NewsHighlight);

        // An object whose four fields are all blank is treated like no highlight at all.
        const string allBlank = """
            { "newsHighlight": { "headline": "", "source": "", "age": "", "summary": "" } }
            """;
        Assert.IsNull(AiAnalysisService.ParseResult(allBlank).NewsHighlight);

        const string whitespaceOnly = """
            { "newsHighlight": { "headline": "   ", "source": "", "age": "" } }
            """;
        Assert.IsNull(AiAnalysisService.ParseResult(whitespaceOnly).NewsHighlight);
    }

    [TestMethod]
    public void ParseResult_PartialNewsHighlight_KeepsEmptyDefaultsForMissingFields()
    {
        const string response = """
            {
              "newsHighlight": {
                "headline": "  Fed officials signal slower rate path  ",
                "summary": "Policymakers leaned dovish."
              }
            }
            """;

        var result = AiAnalysisService.ParseResult(response);

        Assert.IsNotNull(result.NewsHighlight);
        Assert.AreEqual("Fed officials signal slower rate path", result.NewsHighlight.Headline);
        Assert.AreEqual(string.Empty, result.NewsHighlight.Source);
        Assert.AreEqual(string.Empty, result.NewsHighlight.Age);
        Assert.AreEqual("Policymakers leaned dovish.", result.NewsHighlight.Summary);
    }

    [TestMethod]
    public void ParseResult_MalformedJson_FallsBackToLenientWithoutNewFields()
    {
        const string malformed = """
            Here is the analysis you asked for.

            "trend": "Bullish",
            "trendConfidence": "High",
            "currentPrice": "22,354.21",
            "rationale": "Higher lows with rising volume on the 1h panel."
            """;

        var result = AiAnalysisService.ParseResult(malformed);

        // The lenient reader still recovers the legacy fields without throwing.
        Assert.AreEqual("Bullish", result.Trend);
        Assert.AreEqual("High", result.TrendConfidence);
        Assert.AreEqual(22354.21m, result.CurrentPrice);
        Assert.AreEqual("Higher lows with rising volume on the 1h panel.", result.Rationale);

        // Nested new fields stay empty; nothing is invented.
        Assert.IsNull(result.BullProbability);
        Assert.IsNull(result.BearProbability);
        Assert.AreEqual(0, result.PriceLadder.Count);
        Assert.IsNull(result.NewsHighlight);

        // The lenient defaults for a missing trend/reversal are unchanged too.
        var defaulted = AiAnalysisService.ParseResult("analysis text with no fields at all");
        Assert.AreEqual("Unknown", defaulted.Trend);
        Assert.AreEqual("None", defaulted.ReversalSignal);
    }

    [TestMethod]
    public void ParseResult_CodeFencedNewResponse_ParsesStrictly()
    {
        var fenced = "```json\n" + FullNewResponse + "\n```";

        var result = AiAnalysisService.ParseResult(fenced);

        Assert.AreEqual(62.5m, result.BullProbability);
        Assert.AreEqual(37.5m, result.BearProbability);
        Assert.AreEqual(4, result.PriceLadder.Count);
        Assert.IsNotNull(result.NewsHighlight);
        Assert.AreEqual("Fed officials signal slower rate path", result.NewsHighlight.Headline);
    }

    [TestMethod]
    public void ParseResult_SmartQuotesAndTrailingCommas_StillParseStrictly()
    {
        // The first strict parse fails on the smart quotes and trailing commas; the
        // sanitizing retry must clean both up and still fill the new fields.
        const string dirtyTemplate = """
            {
              "trend": %OPEN%Bullish%CLOSE%,
              "currentPrice": 22354.21,
              "bullProbability": 62.5,
              "bearProbability": 37.5,
              "priceLadder": [
                { "price": 22600, "side": "resistance", "label": "R1", }
              ],
            }
            """;
        var dirty = dirtyTemplate.Replace("%OPEN%", "\u201C").Replace("%CLOSE%", "\u201D");

        var result = AiAnalysisService.ParseResult(dirty);

        Assert.AreEqual("Bullish", result.Trend);
        Assert.AreEqual(22354.21m, result.CurrentPrice);
        Assert.AreEqual(62.5m, result.BullProbability);
        Assert.AreEqual(37.5m, result.BearProbability);
        Assert.AreEqual(1, result.PriceLadder.Count);
        Assert.AreEqual(22600m, result.PriceLadder[0].Price);
    }

    [TestMethod]
    public void ParseResult_LadderTargetPriceAndPullback_AliasesAndStrings()
    {
        const string response = """
            {
              "priceLadder": [
                {
                  "price": 20000,
                  "label": "Resistance 2",
                  "side": "resistance",
                  "probability": 25,
                  "targetPrice": "21,000",
                  "pullbackPercent": "20%"
                },
                {
                  "price": 19500,
                  "label": "Support 2",
                  "side": "support",
                  "target": 21000,
                  "pullback": 15.5
                },
                { "price": 19000, "label": "Support 3", "side": "support" }
              ]
            }
            """;

        var result = AiAnalysisService.ParseResult(response);

        Assert.AreEqual(3, result.PriceLadder.Count);

        Assert.AreEqual(21000m, result.PriceLadder[0].TargetPrice);
        Assert.AreEqual(20d, result.PriceLadder[0].PullbackPercent);

        Assert.AreEqual(21000m, result.PriceLadder[1].TargetPrice);
        Assert.AreEqual(15.5d, result.PriceLadder[1].PullbackPercent);

        // Missing new fields stay null rather than defaulting to zero.
        Assert.IsNull(result.PriceLadder[2].TargetPrice);
        Assert.IsNull(result.PriceLadder[2].PullbackPercent);
    }

    [TestMethod]
    public void ParsePrice_AcceptsFormattedNumericTextAndRejectsTheRest()
    {
        Assert.AreEqual(22354.21m, AiAnalysisService.ParsePrice("22354.21"));
        Assert.AreEqual(22354.21m, AiAnalysisService.ParsePrice("22,354.21"));
        Assert.AreEqual(22354.21m, AiAnalysisService.ParsePrice("22354.21 (last price)"));
        Assert.IsNull(AiAnalysisService.ParsePrice("not readable"));
        Assert.IsNull(AiAnalysisService.ParsePrice("   "));
        Assert.IsNull(AiAnalysisService.ParsePrice(null));
    }
}
