using System.Text.Json;
using ChartAnalysis.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

/// <summary>
/// Schema tests for the Slice 2 additions to the AI analysis contract: the bull/bear
/// probabilities, the structured price ladder, and the news highlight. The new fields
/// are additive - every legacy property keeps its name, default, and JSON shape.
/// </summary>
[TestClass]
public sealed class AnalysisSchemaTests
{
    [TestMethod]
    public void AnalysisResult_NewInstance_HasNewSchemaDefaults()
    {
        var result = new AnalysisResult();

        // New schema fields default to null/empty, never to invented values.
        Assert.IsNull(result.BullProbability);
        Assert.IsNull(result.BearProbability);
        Assert.IsNotNull(result.PriceLadder);
        Assert.AreEqual(0, result.PriceLadder.Count);
        Assert.IsNull(result.NewsHighlight);

        // The schema addition retains the legacy defaults untouched.
        Assert.AreEqual("Unknown", result.Trend);
        Assert.AreEqual("None", result.ReversalSignal);
        Assert.AreEqual(string.Empty, result.TrendConfidence);
        Assert.AreEqual(string.Empty, result.ReversalProbability);
        Assert.IsNull(result.CurrentPrice);
        Assert.IsNotNull(result.Predictions);
        Assert.AreEqual(0, result.Predictions.Count);
        Assert.AreEqual(string.Empty, result.NewsContext);
        Assert.AreEqual(string.Empty, result.Rationale);
        Assert.AreEqual(string.Empty, result.Recommendation);
        Assert.AreEqual(string.Empty, result.RiskNote);
        Assert.AreEqual(string.Empty, result.RawJson);
    }

    [TestMethod]
    public void PriceLadderLevel_NewInstance_HasEmptyDefaults()
    {
        var level = new PriceLadderLevel();

        Assert.IsNull(level.Price);
        Assert.AreEqual(string.Empty, level.Label);
        Assert.AreEqual(string.Empty, level.Side);
        Assert.IsNull(level.Probability);
        Assert.AreEqual(string.Empty, level.Reason);
    }

    [TestMethod]
    public void NewsHighlight_NewInstance_HasEmptyDefaults()
    {
        var highlight = new NewsHighlight();

        Assert.AreEqual(string.Empty, highlight.Headline);
        Assert.AreEqual(string.Empty, highlight.Source);
        Assert.AreEqual(string.Empty, highlight.Age);
        Assert.AreEqual(string.Empty, highlight.Summary);
    }

    [TestMethod]
    public void AnalysisResult_RoundTripsNewAndLegacyFieldsThroughSystemTextJson()
    {
        var source = new AnalysisResult
        {
            // Legacy fields, unchanged by the schema addition.
            Trend = "Bullish",
            TrendConfidence = "High",
            ReversalSignal = "Bearish reversal",
            ReversalProbability = "35%",
            CurrentPrice = 123.45m,
            PossibleSignals = { "Hidden divergence" },
            SignalBias = "Cautiously bullish",
            VisibleTimeframes = { "1D", "4H" },
            DecisionTimeframe = "4H",
            ReversalTimeframe = "1H",
            SwingHorizon = "2-5 days",
            Timeframe = "15m",
            DataQuality = "Good",
            Indicators = { "RSI", "MACD" },
            SupportLevels = { "120.00" },
            ResistanceLevels = { "130.00" },
            Evidence = { "Higher lows" },
            NewsContext = "CPI release tomorrow",
            Predictions =
            {
                new PredictionScenario
                {
                    Label = "Bull continuation",
                    Probability = 65m,
                    Target1 = "130.00",
                    Target1Probability = 55m,
                    Target1Reason = "Prior swing high",
                    Target2 = "140.00",
                    Target2Probability = 25m,
                    Target2Reason = "Measured move"
                }
            },
            Rationale = "Trend intact above rising 20 EMA.",
            Recommendation = "Buy pullbacks toward support.",
            RiskNote = "News risk around CPI.",
            RawJson = "raw response text",

            // New schema fields.
            BullProbability = 62.5m,
            BearProbability = 37.5m,
            PriceLadder =
            {
                new PriceLadderLevel
                {
                    Price = 130.00m,
                    Label = "Resistance 1",
                    Side = "resistance",
                    Probability = 55m,
                    Reason = "Prior swing high"
                },
                new PriceLadderLevel
                {
                    Price = 118.00m,
                    Label = "Support 1",
                    Side = "support",
                    Reason = "Gap fill zone"
                }
            },
            NewsHighlight = new NewsHighlight
            {
                Headline = "Fed signals slower rate path",
                Source = "Reuters",
                Age = "2 hours ago",
                Summary = "Policymakers leaned dovish in latest remarks."
            }
        };

        var json = JsonSerializer.Serialize(source);

        // Legacy names keep their exact spelling; the new fields appear alongside them.
        StringAssert.Contains(json, "\"Trend\"");
        StringAssert.Contains(json, "\"CurrentPrice\"");
        StringAssert.Contains(json, "\"Predictions\"");
        StringAssert.Contains(json, "\"Rationale\"");
        StringAssert.Contains(json, "\"BullProbability\"");
        StringAssert.Contains(json, "\"BearProbability\"");
        StringAssert.Contains(json, "\"PriceLadder\"");
        StringAssert.Contains(json, "\"NewsHighlight\"");

        // RawJson stays ignored by serialization, exactly as before the schema addition.
        Assert.IsFalse(json.Contains("RawJson"));

        var roundTripped = JsonSerializer.Deserialize<AnalysisResult>(json);

        Assert.IsNotNull(roundTripped);

        // Legacy fields survive the round trip unchanged.
        Assert.AreEqual(source.Trend, roundTripped.Trend);
        Assert.AreEqual(source.TrendConfidence, roundTripped.TrendConfidence);
        Assert.AreEqual(source.ReversalSignal, roundTripped.ReversalSignal);
        Assert.AreEqual(source.ReversalProbability, roundTripped.ReversalProbability);
        Assert.AreEqual(source.CurrentPrice, roundTripped.CurrentPrice);
        CollectionAssert.AreEqual(source.PossibleSignals, roundTripped.PossibleSignals);
        Assert.AreEqual(source.SignalBias, roundTripped.SignalBias);
        CollectionAssert.AreEqual(source.VisibleTimeframes, roundTripped.VisibleTimeframes);
        Assert.AreEqual(source.DecisionTimeframe, roundTripped.DecisionTimeframe);
        Assert.AreEqual(source.ReversalTimeframe, roundTripped.ReversalTimeframe);
        Assert.AreEqual(source.SwingHorizon, roundTripped.SwingHorizon);
        Assert.AreEqual(source.Timeframe, roundTripped.Timeframe);
        Assert.AreEqual(source.DataQuality, roundTripped.DataQuality);
        CollectionAssert.AreEqual(source.Indicators, roundTripped.Indicators);
        CollectionAssert.AreEqual(source.SupportLevels, roundTripped.SupportLevels);
        CollectionAssert.AreEqual(source.ResistanceLevels, roundTripped.ResistanceLevels);
        CollectionAssert.AreEqual(source.Evidence, roundTripped.Evidence);
        Assert.AreEqual(source.NewsContext, roundTripped.NewsContext);
        Assert.AreEqual(1, roundTripped.Predictions.Count);
        Assert.AreEqual("Bull continuation", roundTripped.Predictions[0].Label);
        Assert.AreEqual(65m, roundTripped.Predictions[0].Probability);
        Assert.AreEqual("130.00", roundTripped.Predictions[0].Target1);
        Assert.AreEqual(55m, roundTripped.Predictions[0].Target1Probability);
        Assert.AreEqual("Prior swing high", roundTripped.Predictions[0].Target1Reason);
        Assert.AreEqual("140.00", roundTripped.Predictions[0].Target2);
        Assert.AreEqual(25m, roundTripped.Predictions[0].Target2Probability);
        Assert.AreEqual("Measured move", roundTripped.Predictions[0].Target2Reason);
        Assert.AreEqual(source.Rationale, roundTripped.Rationale);
        Assert.AreEqual(source.Recommendation, roundTripped.Recommendation);
        Assert.AreEqual(source.RiskNote, roundTripped.RiskNote);

        // New fields round trip with their values, including nullables left unset.
        Assert.AreEqual(62.5m, roundTripped.BullProbability);
        Assert.AreEqual(37.5m, roundTripped.BearProbability);

        Assert.IsNotNull(roundTripped.PriceLadder);
        Assert.AreEqual(2, roundTripped.PriceLadder.Count);
        Assert.AreEqual(130.00m, roundTripped.PriceLadder[0].Price);
        Assert.AreEqual("Resistance 1", roundTripped.PriceLadder[0].Label);
        Assert.AreEqual("resistance", roundTripped.PriceLadder[0].Side);
        Assert.AreEqual(55m, roundTripped.PriceLadder[0].Probability);
        Assert.AreEqual("Prior swing high", roundTripped.PriceLadder[0].Reason);
        Assert.AreEqual(118.00m, roundTripped.PriceLadder[1].Price);
        Assert.AreEqual("Support 1", roundTripped.PriceLadder[1].Label);
        Assert.AreEqual("support", roundTripped.PriceLadder[1].Side);
        Assert.IsNull(roundTripped.PriceLadder[1].Probability);
        Assert.AreEqual("Gap fill zone", roundTripped.PriceLadder[1].Reason);

        Assert.IsNotNull(roundTripped.NewsHighlight);
        Assert.AreEqual("Fed signals slower rate path", roundTripped.NewsHighlight.Headline);
        Assert.AreEqual("Reuters", roundTripped.NewsHighlight.Source);
        Assert.AreEqual("2 hours ago", roundTripped.NewsHighlight.Age);
        Assert.AreEqual("Policymakers leaned dovish in latest remarks.", roundTripped.NewsHighlight.Summary);

        // RawJson remains ignored: the copy comes back empty and the source keeps its value.
        Assert.AreEqual(string.Empty, roundTripped.RawJson);
        Assert.AreEqual("raw response text", source.RawJson);
    }

    [TestMethod]
    public void AnalysisResult_RoundTripsDefaultNewFieldsAsNullsAndEmptyList()
    {
        var json = JsonSerializer.Serialize(new AnalysisResult());

        // Default options emit compact JSON: an empty array and an explicit null.
        StringAssert.Contains(json, "\"PriceLadder\":[]");
        StringAssert.Contains(json, "\"NewsHighlight\":null");

        var roundTripped = JsonSerializer.Deserialize<AnalysisResult>(json);

        Assert.IsNotNull(roundTripped);
        Assert.IsNull(roundTripped.BullProbability);
        Assert.IsNull(roundTripped.BearProbability);
        Assert.IsNotNull(roundTripped.PriceLadder);
        Assert.AreEqual(0, roundTripped.PriceLadder.Count);
        Assert.IsNull(roundTripped.NewsHighlight);
    }
}
