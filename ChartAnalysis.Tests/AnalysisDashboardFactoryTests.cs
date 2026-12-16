using ChartAnalysis.Models;
using ChartAnalysis.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ChartAnalysis.Tests;

/// <summary>
/// Presentation tests for the shared dashboard factory: the bull/bear split behind the
/// verdict bar is clamped, fraction-normalized, and always totals exactly 100 (or is null
/// when the response carries no usable evidence), and the price ladder picks the nearest
/// known levels around the current price from whichever source the response supplied -
/// structured ladder rows, legacy prediction targets, or legacy support/resistance
/// strings. No probability or level is ever invented.
/// </summary>
[TestClass]
public sealed class AnalysisDashboardFactoryTests
{
    // ---------------------------------------------------------- bull/bear split

    [TestMethod]
    public void GetBullBearSplit_BothSidesSupplied_IsNormalizedToTotalOneHundred()
    {
        var result = new AnalysisResult { BullProbability = 70m, BearProbability = 10m };

        var split = AnalysisDashboardFactory.GetBullBearSplit(result);

        // 70 + 10 scales proportionally to 87.5 + 12.5, summing to exactly 100.
        Assert.IsNotNull(split);
        Assert.AreEqual(87.5m, split.Value.Bull);
        Assert.AreEqual(12.5m, split.Value.Bear);
        Assert.AreEqual(100m, split.Value.Bull + split.Value.Bear);
    }

    [TestMethod]
    public void GetBullBearSplit_OutOfRangeSides_AreClampedBeforeNormalizing()
    {
        var overshoot = AnalysisDashboardFactory.GetBullBearSplit(
            new AnalysisResult { BullProbability = 150m });
        Assert.IsNotNull(overshoot);
        Assert.AreEqual(100m, overshoot.Value.Bull);
        Assert.AreEqual(0m, overshoot.Value.Bear);

        var negative = AnalysisDashboardFactory.GetBullBearSplit(
            new AnalysisResult { BullProbability = -10m, BearProbability = 60m });
        Assert.IsNotNull(negative);
        Assert.AreEqual(0m, negative.Value.Bull);
        Assert.AreEqual(100m, negative.Value.Bear);
    }

    [TestMethod]
    public void GetBullBearSplit_OneSideSupplied_ImpliesTheOther()
    {
        var bullOnly = AnalysisDashboardFactory.GetBullBearSplit(
            new AnalysisResult { BullProbability = 62.5m });
        Assert.IsNotNull(bullOnly);
        Assert.AreEqual(62.5m, bullOnly.Value.Bull);
        Assert.AreEqual(37.5m, bullOnly.Value.Bear);

        var bearOnly = AnalysisDashboardFactory.GetBullBearSplit(
            new AnalysisResult { BearProbability = 70m });
        Assert.IsNotNull(bearOnly);
        Assert.AreEqual(30m, bearOnly.Value.Bull);
        Assert.AreEqual(70m, bearOnly.Value.Bear);
    }

    [TestMethod]
    public void GetBullBearSplit_FractionSplit_IsScaledBeforeNormalizing()
    {
        var bothSides = AnalysisDashboardFactory.GetBullBearSplit(
            new AnalysisResult { BullProbability = 0.55m, BearProbability = 0.25m });
        Assert.IsNotNull(bothSides);
        Assert.AreEqual(68.75m, bothSides.Value.Bull);
        Assert.AreEqual(31.25m, bothSides.Value.Bear);

        // A one-sided fraction must not leave the implied side near 100%.
        var oneSided = AnalysisDashboardFactory.GetBullBearSplit(
            new AnalysisResult { BullProbability = 0.62m });
        Assert.IsNotNull(oneSided);
        Assert.AreEqual(62m, oneSided.Value.Bull);
        Assert.AreEqual(38m, oneSided.Value.Bear);
    }

    [TestMethod]
    public void GetBullBearSplit_MissingSplit_SumsLegacyBullAndBearPredictions()
    {
        var result = new AnalysisResult
        {
            Predictions =
            {
                new PredictionScenario { Label = "Continuation Bull", Probability = 62m },
                new PredictionScenario { Label = "Reversal Bull", Probability = 8m },
                new PredictionScenario { Label = "Reversal Bear", Probability = 30m },
                new PredictionScenario { Label = "Sideways range", Probability = 40m }
            }
        };

        var split = AnalysisDashboardFactory.GetBullBearSplit(result);

        // Only the bull/bear-labelled setups count - the sideways scenario is ignored and
        // the low-probability reversal still contributes because it carries the label.
        Assert.IsNotNull(split);
        Assert.AreEqual(70m, split.Value.Bull);
        Assert.AreEqual(30m, split.Value.Bear);
        Assert.AreEqual(100m, split.Value.Bull + split.Value.Bear);
    }

    [TestMethod]
    public void GetBullBearSplit_LegacyFractionProbabilities_AreScaledBeforeSumming()
    {
        var result = new AnalysisResult
        {
            Predictions =
            {
                new PredictionScenario { Label = "Continuation Bull", Probability = 0.62m },
                new PredictionScenario { Label = "Reversal Bull", Probability = 0.08m },
                new PredictionScenario { Label = "Reversal Bear", Probability = 0.30m }
            }
        };

        var split = AnalysisDashboardFactory.GetBullBearSplit(result);

        // Fractions are scaled to percentages first, so 0.62 + 0.08 is 70, not ~1%.
        Assert.IsNotNull(split);
        Assert.AreEqual(70m, split.Value.Bull);
        Assert.AreEqual(30m, split.Value.Bear);
    }

    [TestMethod]
    public void GetBullBearSplit_SuppliedSplit_WinsOverLegacyPredictions()
    {
        var result = new AnalysisResult
        {
            BullProbability = 60m,
            BearProbability = 40m,
            Predictions = { new PredictionScenario { Label = "Reversal Bear", Probability = 90m } }
        };

        var split = AnalysisDashboardFactory.GetBullBearSplit(result);

        Assert.IsNotNull(split);
        Assert.AreEqual(60m, split.Value.Bull);
        Assert.AreEqual(40m, split.Value.Bear);
    }

    [TestMethod]
    public void GetBullBearSplit_NoUsableEvidence_ReturnsNullInsteadOfFiftyFifty()
    {
        // A bare response has nothing to split.
        Assert.IsNull(AnalysisDashboardFactory.GetBullBearSplit(new AnalysisResult()));

        // Predictions without bull/bear labels carry no split evidence.
        Assert.IsNull(AnalysisDashboardFactory.GetBullBearSplit(new AnalysisResult
        {
            Predictions = { new PredictionScenario { Label = "Sideways range", Probability = 100m } }
        }));

        // Zero-probability scenarios are not evidence either.
        Assert.IsNull(AnalysisDashboardFactory.GetBullBearSplit(new AnalysisResult
        {
            Predictions = { new PredictionScenario { Label = "Bull reversal", Probability = 0m } }
        }));

        // An explicit 0/0 answer is not a distribution.
        Assert.IsNull(AnalysisDashboardFactory.GetBullBearSplit(new AnalysisResult
        {
            BullProbability = 0m,
            BearProbability = 0m
        }));
    }

    // ------------------------------------------------------------ price ladder

    [TestMethod]
    public void BuildPriceLadder_StructuredLadder_PicksNearestTwoPerSideAroundCurrentPrice()
    {
        var result = new AnalysisResult
        {
            CurrentPrice = 22354.21m,
            PriceLadder =
            {
                new PriceLadderLevel { Price = 22880m, Label = "Resistance 2", Side = "resistance", Probability = 20m },
                new PriceLadderLevel { Price = 22600.5m, Label = "Resistance 1", Side = "resistance", Probability = 45m },
                new PriceLadderLevel { Price = 22400m, Label = "Near resistance", Side = "resistance", Probability = 65m },
                new PriceLadderLevel { Price = 22100m, Label = "Support 1", Side = "support", Probability = 55m },
                new PriceLadderLevel { Price = 21800m, Label = "Support 2", Side = "support" },
                new PriceLadderLevel { Price = 21600m, Label = "Far support", Side = "support" }
            }
        };

        var ladder = AnalysisDashboardFactory.BuildPriceLadder(result);

        // Nearest two above (22400, 22600.5), nearest two below (22100, 21800), the
        // current row between them, everything sorted descending.
        Assert.AreEqual(5, ladder.Count);

        Assert.AreEqual(22600.5m, ladder[0].Price);
        Assert.AreEqual("22,600.50", ladder[0].PriceText);
        Assert.AreEqual("Resistance 1", ladder[0].LabelText);
        Assert.AreEqual("45%", ladder[0].ProbabilityText);
        Assert.AreEqual("resistance", ladder[0].Side);
        Assert.IsFalse(ladder[0].IsCurrent);

        Assert.AreEqual(22400m, ladder[1].Price);
        Assert.AreEqual("22,400.00", ladder[1].PriceText);
        Assert.AreEqual("65%", ladder[1].ProbabilityText);

        Assert.AreEqual(22354.21m, ladder[2].Price);
        Assert.AreEqual("22,354.21", ladder[2].PriceText);
        Assert.AreEqual("PRICE NOW", ladder[2].LabelText);
        Assert.AreEqual("current", ladder[2].Side);
        Assert.AreEqual(string.Empty, ladder[2].ProbabilityText);
        Assert.IsTrue(ladder[2].IsCurrent);

        Assert.AreEqual(22100m, ladder[3].Price);
        Assert.AreEqual("55%", ladder[3].ProbabilityText);
        Assert.AreEqual("support", ladder[3].Side);

        Assert.AreEqual(21800m, ladder[4].Price);
        Assert.AreEqual("Support 2", ladder[4].LabelText);
        Assert.AreEqual(string.Empty, ladder[4].ProbabilityText);
    }

    [TestMethod]
    public void BuildPriceLadder_StructuredRowOnCurrentPrice_IsDiscardedAndMissingSideDerived()
    {
        var result = new AnalysisResult
        {
            CurrentPrice = 100m,
            PriceLadder =
            {
                new PriceLadderLevel { Price = 100m, Label = "At price", Side = "resistance" },
                new PriceLadderLevel { Price = 108m, Label = "Unlabelled above" },
                new PriceLadderLevel { Price = 108m, Label = "Duplicate above", Side = "Resistance" },
                new PriceLadderLevel { Price = 95m, Side = "SUPPORT" }
            }
        };

        var ladder = AnalysisDashboardFactory.BuildPriceLadder(result);

        // The row sitting on the current price is dropped, the unlabelled row gets its
        // side from the comparison, and the duplicate price + side pair collapses.
        Assert.AreEqual(3, ladder.Count);
        Assert.AreEqual(108m, ladder[0].Price);
        Assert.AreEqual("Unlabelled above", ladder[0].LabelText);
        Assert.AreEqual("resistance", ladder[0].Side);

        Assert.AreEqual(100m, ladder[1].Price);
        Assert.IsTrue(ladder[1].IsCurrent);

        Assert.AreEqual(95m, ladder[2].Price);
        Assert.AreEqual("support", ladder[2].Side);
        // A row without a label still names its own side; nothing else is invented.
        Assert.AreEqual("Support", ladder[2].LabelText);
    }

    [TestMethod]
    public void BuildPriceLadder_WithoutStructuredLadder_FlattensPredictionTargets()
    {
        var result = new AnalysisResult
        {
            CurrentPrice = 22354.21m,
            Predictions =
            {
                new PredictionScenario
                {
                    Label = "Continuation Bull",
                    Probability = 62m,
                    Target1 = "22,600 (prior swing high)",
                    Target1Probability = 45m,
                    Target2 = "22,880",
                    Target2Probability = 20m
                },
                new PredictionScenario
                {
                    Label = "Reversal Bear",
                    Probability = 30m,
                    Target1 = "22,100",
                    Target1Probability = 55m,
                    Target2 = "21,800"
                },
                new PredictionScenario
                {
                    Label = "Unclear setup",
                    Target1 = "not readable",
                    Target2 = "-"
                }
            }
        };

        var ladder = AnalysisDashboardFactory.BuildPriceLadder(result);

        // Targets parse through the shared price parser, unreadable ones are skipped, and
        // the sides come from the comparison with the current price.
        Assert.AreEqual(5, ladder.Count);

        Assert.AreEqual(22880m, ladder[0].Price);
        Assert.AreEqual("22,880.00", ladder[0].PriceText);
        Assert.AreEqual("Continuation Bull", ladder[0].LabelText);
        Assert.AreEqual("resistance", ladder[0].Side);
        Assert.AreEqual("20%", ladder[0].ProbabilityText);

        Assert.AreEqual(22600m, ladder[1].Price);
        Assert.AreEqual("45%", ladder[1].ProbabilityText);

        Assert.AreEqual(22354.21m, ladder[2].Price);
        Assert.IsTrue(ladder[2].IsCurrent);

        Assert.AreEqual(22100m, ladder[3].Price);
        Assert.AreEqual("Reversal Bear", ladder[3].LabelText);
        Assert.AreEqual("support", ladder[3].Side);
        Assert.AreEqual("55%", ladder[3].ProbabilityText);

        Assert.AreEqual(21800m, ladder[4].Price);
        Assert.AreEqual(string.Empty, ladder[4].ProbabilityText);
    }

    [TestMethod]
    public void BuildPriceLadder_IdenticalPriceAndSideRows_AreDeduplicated()
    {
        var result = new AnalysisResult
        {
            CurrentPrice = 100m,
            Predictions =
            {
                new PredictionScenario { Label = "Continuation Bull", Target1 = "108", Target1Probability = 60m },
                new PredictionScenario { Label = "Reversal Bull", Target1 = "108", Target1Probability = 25m },
                new PredictionScenario { Label = "Continuation Bear", Target1 = "95", Target1Probability = 40m }
            }
        };

        var ladder = AnalysisDashboardFactory.BuildPriceLadder(result);

        // Both 108 targets land on the same price + side, so the first one wins.
        Assert.AreEqual(3, ladder.Count);
        Assert.AreEqual(108m, ladder[0].Price);
        Assert.AreEqual("Continuation Bull", ladder[0].LabelText);
        Assert.AreEqual("60%", ladder[0].ProbabilityText);

        Assert.IsTrue(ladder[1].IsCurrent);

        Assert.AreEqual(95m, ladder[2].Price);
    }

    [TestMethod]
    public void BuildPriceLadder_WithoutParseableTargets_FallsBackToSupportResistanceStrings()
    {
        var result = new AnalysisResult
        {
            CurrentPrice = 22354.21m,
            Predictions = { new PredictionScenario { Label = "Reversal Bear", Target1 = "not readable", Target2 = "-" } },
            ResistanceLevels = { "22,600", "22400", "22,600" },
            SupportLevels = { "22,100", "not readable", "21,800" }
        };

        var ladder = AnalysisDashboardFactory.BuildPriceLadder(result);

        // No target parsed, so the legacy level strings are used; the duplicated 22,600
        // collapses and the unreadable support is skipped.
        Assert.AreEqual(5, ladder.Count);

        Assert.AreEqual(22600m, ladder[0].Price);
        Assert.AreEqual("22,600.00", ladder[0].PriceText);
        Assert.AreEqual("Resistance", ladder[0].LabelText);
        Assert.AreEqual("resistance", ladder[0].Side);
        Assert.AreEqual(string.Empty, ladder[0].ProbabilityText);

        Assert.AreEqual(22400m, ladder[1].Price);
        Assert.AreEqual("22,400.00", ladder[1].PriceText);

        Assert.AreEqual(22354.21m, ladder[2].Price);
        Assert.IsTrue(ladder[2].IsCurrent);

        Assert.AreEqual(22100m, ladder[3].Price);
        Assert.AreEqual("22,100.00", ladder[3].PriceText);
        Assert.AreEqual("Support", ladder[3].LabelText);
        Assert.AreEqual("support", ladder[3].Side);

        Assert.AreEqual(21800m, ladder[4].Price);
        Assert.AreEqual("21,800.00", ladder[4].PriceText);
    }

    [TestMethod]
    public void BuildPriceLadder_StructuredRows_ArePreferredOverPredictionTargets()
    {
        var result = new AnalysisResult
        {
            CurrentPrice = 100m,
            PriceLadder = { new PriceLadderLevel { Price = 105m, Side = "resistance" } },
            Predictions = { new PredictionScenario { Label = "Continuation Bull", Target1 = "95", Target2 = "112" } }
        };

        var ladder = AnalysisDashboardFactory.BuildPriceLadder(result);

        // The structured row wins; the legacy targets are not merged into it.
        Assert.AreEqual(2, ladder.Count);
        Assert.AreEqual(105m, ladder[0].Price);
        Assert.AreEqual("resistance", ladder[0].Side);
        Assert.IsTrue(ladder[1].IsCurrent);
    }

    [TestMethod]
    public void BuildPriceLadder_WithoutCurrentPrice_TakesAtMostFiveRowsSortedDescending()
    {
        var result = new AnalysisResult
        {
            PriceLadder =
            {
                new PriceLadderLevel { Price = 130m, Side = "resistance" },
                new PriceLadderLevel { Price = 125m, Side = "resistance" },
                new PriceLadderLevel { Price = 120m, Side = "resistance" },
                new PriceLadderLevel { Price = 115m, Side = "support" },
                new PriceLadderLevel { Price = 110m, Side = "support" },
                new PriceLadderLevel { Price = 105m, Side = "support" },
                new PriceLadderLevel { Price = 100m, Side = "support" }
            }
        };

        var ladder = AnalysisDashboardFactory.BuildPriceLadder(result);

        // No current price means no current row: just the top five levels, descending.
        Assert.AreEqual(5, ladder.Count);
        Assert.AreEqual(130m, ladder[0].Price);
        Assert.AreEqual(125m, ladder[1].Price);
        Assert.AreEqual(120m, ladder[2].Price);
        Assert.AreEqual(115m, ladder[3].Price);
        Assert.AreEqual(110m, ladder[4].Price);
        Assert.IsTrue(ladder.All(row => !row.IsCurrent));

        // Fewer than five rows are all kept, still sorted descending.
        var sparse = AnalysisDashboardFactory.BuildPriceLadder(new AnalysisResult
        {
            PriceLadder =
            {
                new PriceLadderLevel { Price = 95m, Side = "support" },
                new PriceLadderLevel { Price = 108m, Side = "resistance" }
            }
        });
        Assert.AreEqual(2, sparse.Count);
        Assert.AreEqual(108m, sparse[0].Price);
        Assert.AreEqual("resistance", sparse[0].Side);
        Assert.AreEqual(95m, sparse[1].Price);
        Assert.AreEqual("support", sparse[1].Side);
    }

    [TestMethod]
    public void BuildPriceLadder_EmptyResult_ReturnsNoRows()
    {
        var ladder = AnalysisDashboardFactory.BuildPriceLadder(new AnalysisResult());

        Assert.AreEqual(0, ladder.Count);
    }

    [TestMethod]
    public void BuildPriceLadder_CurrentPriceOnly_ReturnsSingleCurrentRow()
    {
        var ladder = AnalysisDashboardFactory.BuildPriceLadder(
            new AnalysisResult { CurrentPrice = 22354.21m });

        Assert.AreEqual(1, ladder.Count);
        Assert.AreEqual(22354.21m, ladder[0].Price);
        Assert.AreEqual("22,354.21", ladder[0].PriceText);
        Assert.AreEqual("PRICE NOW", ladder[0].LabelText);
        Assert.AreEqual("current", ladder[0].Side);
        Assert.IsTrue(ladder[0].IsCurrent);
        Assert.AreEqual(string.Empty, ladder[0].ProbabilityText);
    }

    [TestMethod]
    public void BuildPriceLadder_OutOfRangeProbabilities_AreClampedForDisplay()
    {
        var result = new AnalysisResult
        {
            CurrentPrice = 100m,
            PriceLadder =
            {
                new PriceLadderLevel { Price = 105m, Side = "resistance", Probability = 150m },
                new PriceLadderLevel { Price = 95m, Side = "support", Probability = -5m }
            }
        };

        var ladder = AnalysisDashboardFactory.BuildPriceLadder(result);

        Assert.AreEqual(3, ladder.Count);
        Assert.AreEqual("100%", ladder[0].ProbabilityText);
        Assert.AreEqual("0%", ladder[2].ProbabilityText);
    }

    [TestMethod]
    public void BuildPriceLadder_FormatsPullbackAndTargetPrice()
    {
        var result = new AnalysisResult
        {
            CurrentPrice = 20500m,
            PriceLadder =
            {
                new PriceLadderLevel
                {
                    Price = 21000m,
                    Label = "Resistance 2",
                    Side = "resistance",
                    Probability = 20m,
                    TargetPrice = 22500m,
                    PullbackPercent = 45.5d
                },
                new PriceLadderLevel
                {
                    Price = 20000m,
                    Label = "Support 2",
                    Side = "support",
                    PullbackPercent = 20d
                }
            }
        };

        var ladder = AnalysisDashboardFactory.BuildPriceLadder(result);

        Assert.AreEqual(3, ladder.Count);

        var resistance = ladder[0];
        Assert.AreEqual(21000m, resistance.Price);
        Assert.AreEqual("(45.5%)", resistance.PullbackText);
        Assert.AreEqual("22,500.00", resistance.TargetPriceText);

        var current = ladder[1];
        Assert.AreEqual(string.Empty, current.PullbackText);
        Assert.AreEqual(string.Empty, current.TargetPriceText);

        var support = ladder[2];
        Assert.AreEqual("(20%)", support.PullbackText);
        Assert.AreEqual(string.Empty, support.TargetPriceText);
    }

    // ------------------------------------------------------------------- model

    [TestMethod]
    public void PriceLadderDisplayItem_NewInstance_HasNeutralDefaults()
    {
        var item = new PriceLadderDisplayItem();

        Assert.AreEqual(0m, item.Price);
        Assert.AreEqual(string.Empty, item.PriceText);
        Assert.AreEqual(string.Empty, item.LabelText);
        Assert.AreEqual(string.Empty, item.ProbabilityText);
        Assert.AreEqual(string.Empty, item.Side);
        Assert.IsFalse(item.IsCurrent);
    }
}
