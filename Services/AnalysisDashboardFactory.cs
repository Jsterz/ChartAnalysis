using System.Globalization;
using ChartAnalysis.Models;

namespace ChartAnalysis.Services;

/// <summary>
/// Builds the normalized, display-ready values the rebuilt dashboard cards share so every
/// surface quotes identical numbers: the bull/bear probability split behind the verdict
/// bar and the price-ladder rows arranged around the current price. Nothing is invented -
/// a response without usable evidence yields a null split or an empty ladder for the
/// caller to placeholder.
/// </summary>
public static class AnalysisDashboardFactory
{
    /// <summary>
    /// The bull/bear probability split for the verdict bar, normalized so the two sides
    /// always total exactly 100. Supplied sides are clamped to 0-100, values that arrived
    /// as 0-1 fractions are scaled to percentages first, and one supplied side implies the
    /// other. When both sides are absent - or carry no distribution at all - the split is
    /// derived from the legacy prediction probabilities on bull/bear-labelled scenarios,
    /// normalized the same way; with no usable evidence anywhere the result is null so the
    /// caller shows a placeholder instead of a made-up 50/50.
    /// </summary>
    public static (decimal Bull, decimal Bear)? GetBullBearSplit(AnalysisResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return GetBullBearSplitCore(result, legacyScenarios: null);
    }

    /// <summary>
    /// The same split, but deriving the legacy fallback from the supplied displayable
    /// scenarios instead of the result's raw prediction list. The prediction panel passes
    /// its floor-filtered, fraction-normalized scenario list here so the side totals agree
    /// with the composition and targets rendered beside them. The structured
    /// BullProbability/BearProbability path is unchanged and still wins when supplied.
    /// </summary>
    internal static (decimal Bull, decimal Bear)? GetBullBearSplit(
        AnalysisResult result, IReadOnlyList<PredictionScenario> displayableScenarios)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(displayableScenarios);
        return GetBullBearSplitCore(result, displayableScenarios);
    }

    private static (decimal Bull, decimal Bear)? GetBullBearSplitCore(
        AnalysisResult result, IEnumerable<PredictionScenario>? legacyScenarios)
    {
        var bull = result.BullProbability;
        var bear = result.BearProbability;

        if (bull.HasValue || bear.HasValue)
        {
            // The strict reader already scales fraction-style splits, but a hand-built or
            // lenient result may still carry them; keep the app-wide convention here too.
            if (LooksLikeFractionProbabilities(new[] { bull, bear }))
            {
                bull *= 100m;
                bear *= 100m;
            }

            bull = ClampPercent(bull);
            bear = ClampPercent(bear);

            if (bull.HasValue && bear.HasValue)
            {
                var total = bull.Value + bear.Value;
                if (total <= 0m)
                {
                    // An explicit 0/0 answer is not a distribution; look for evidence below.
                    return GetSplitFromLegacyPredictions(legacyScenarios ?? result.Predictions);
                }

                var normalizedBull = bull.Value * 100m / total;
                return (normalizedBull, 100m - normalizedBull);
            }

            // One supplied side implies the other.
            return bull.HasValue
                ? (bull.Value, 100m - bull.Value)
                : (100m - bear!.Value, bear.Value);
        }

        return GetSplitFromLegacyPredictions(legacyScenarios ?? result.Predictions);
    }

    /// <summary>
    /// The price-ladder rows for the ladder card, sorted top-down: the current price
    /// between the nearest two known levels above and below it. Structured ladder entries
    /// are preferred; without them the legacy prediction targets are flattened through the
    /// shared <see cref="AiAnalysisService.ParsePrice"/> parser, and without parseable
    /// targets the legacy support/resistance strings are used. Rows missing a side get it
    /// from the comparison with the current price, duplicates of the same price and side
    /// collapse, and rows sitting on the current price are discarded. Without a current
    /// price the ladder shows at most five rows, still top-down; an empty response yields
    /// the current row alone (or nothing without a current price) - levels are never
    /// invented.
    /// </summary>
    public static IReadOnlyList<PriceLadderDisplayItem> BuildPriceLadder(AnalysisResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        var candidates = GetStructuredLadderRows(result);
        if (candidates.Count == 0) candidates = GetPredictionTargetRows(result);
        if (candidates.Count == 0) candidates = GetSupportResistanceRows(result);

        var currentPrice = result.CurrentPrice;
        if (!currentPrice.HasValue)
        {
            return Deduplicate(candidates)
                .OrderByDescending(row => row.Price)
                .Take(5)
                .Select(ToDisplayItem)
                .ToList();
        }

        var current = currentPrice.Value;

        // Rows sitting exactly on the current price say nothing about levels above or
        // below, and rows whose side was not supplied get it from the comparison.
        var prepared = candidates
            .Where(row => row.Price != current)
            .Select(row => row.Side.Length > 0
                ? row
                : row with { Side = row.Price > current ? "resistance" : "support" })
            .ToList();
        var unique = Deduplicate(prepared);

        // The nearest two levels on each side of the current price.
        var items = unique
            .Where(row => row.Price > current)
            .OrderBy(row => Math.Abs(row.Price - current))
            .Take(2)
            .Concat(unique
                .Where(row => row.Price < current)
                .OrderBy(row => Math.Abs(row.Price - current))
                .Take(2))
            .Select(ToDisplayItem)
            .ToList();

        items.Add(BuildCurrentRow(current));
        return items
            .OrderByDescending(item => item.Price)
            .ToList();
    }

    /// <summary>
    /// The split implied by the legacy prediction scenarios: their probabilities are
    /// fraction-normalized with the same convention the prediction display uses, the
    /// bull- and bear-labelled setups are summed per side, and the two totals are scaled
    /// to 100. Scenarios labelled neither bull nor bear are ignored, and a total of zero
    /// is no evidence at all.
    /// </summary>
    private static (decimal Bull, decimal Bear)? GetSplitFromLegacyPredictions(
        IEnumerable<PredictionScenario>? sourceScenarios)
    {
        var scenarios = (sourceScenarios ?? Enumerable.Empty<PredictionScenario>())
            .Where(scenario => scenario is not null && scenario.Probability is > 0m)
            .Select(scenario => (Label: scenario.Label ?? string.Empty,
                Probability: scenario.Probability.GetValueOrDefault()))
            .ToList();

        // The legacy prediction display treats 0-1 fractions as percentages; keep that
        // convention before summing so a fractional response is not crushed to ~1%.
        if (scenarios.Count > 0 && scenarios.All(scenario => scenario.Probability <= 1m))
        {
            for (var i = 0; i < scenarios.Count; i++)
            {
                scenarios[i] = (scenarios[i].Label, scenarios[i].Probability * 100m);
            }
        }

        var bullTotal = 0m;
        var bearTotal = 0m;
        foreach (var scenario in scenarios)
        {
            var label = scenario.Label.ToLowerInvariant();
            if (label.Contains("bull")) bullTotal += scenario.Probability;
            else if (label.Contains("bear")) bearTotal += scenario.Probability;
        }

        var total = bullTotal + bearTotal;
        if (total <= 0m) return null;

        var bull = bullTotal * 100m / total;
        return (bull, 100m - bull);
    }

    /// <summary>Structured ladder entries; a row survives only when it carries a price.</summary>
    private static List<LadderRow> GetStructuredLadderRows(AnalysisResult result)
    {
        var rows = new List<LadderRow>();
        foreach (var level in result.PriceLadder ?? new List<PriceLadderLevel>())
        {
            if (level is null || !level.Price.HasValue) continue;
            rows.Add(new LadderRow(
                level.Price.Value,
                level.Label ?? string.Empty,
                RecognizeSide(level.Side),
                level.Probability,
                level.TargetPrice,
                level.PullbackPercent));
        }

        return rows;
    }

    /// <summary>Legacy prediction targets flattened into ladder rows through the shared parser.</summary>
    private static List<LadderRow> GetPredictionTargetRows(AnalysisResult result)
    {
        var rows = new List<LadderRow>();
        foreach (var scenario in result.Predictions ?? new List<PredictionScenario>())
        {
            if (scenario is null) continue;
            var label = scenario.Label ?? string.Empty;

            AddTarget(scenario.Target1, scenario.Target1Probability);
            AddTarget(scenario.Target2, scenario.Target2Probability);

            void AddTarget(string? target, decimal? probability)
            {
                var price = AiAnalysisService.ParsePrice(target);
                if (!price.HasValue) return;
                rows.Add(new LadderRow(price.Value, label, string.Empty, probability, null, null));
            }
        }

        return rows;
    }

    /// <summary>Legacy support/resistance strings; the source list names the side.</summary>
    private static List<LadderRow> GetSupportResistanceRows(AnalysisResult result)
    {
        var rows = new List<LadderRow>();
        AddLevels(result.ResistanceLevels, "resistance");
        AddLevels(result.SupportLevels, "support");
        return rows;

        void AddLevels(IEnumerable<string?>? levels, string side)
        {
            if (levels is null) return;
            foreach (var level in levels)
            {
                var price = AiAnalysisService.ParsePrice(level);
                if (!price.HasValue) continue;
                rows.Add(new LadderRow(price.Value, string.Empty, side, null, null, null));
            }
        }
    }

    /// <summary>Keeps the first row of every identical price + side pair.</summary>
    private static List<LadderRow> Deduplicate(IEnumerable<LadderRow> rows)
    {
        var seen = new HashSet<(decimal Price, string Side)>();
        var unique = new List<LadderRow>();
        foreach (var row in rows)
        {
            if (!seen.Add((row.Price, row.Side))) continue;
            unique.Add(row);
        }

        return unique;
    }

    private static PriceLadderDisplayItem ToDisplayItem(LadderRow row)
    {
        var probability = row.Probability.HasValue
            ? Math.Clamp(row.Probability.Value, 0m, 100m).ToString("0.#", CultureInfo.InvariantCulture) + "%"
            : string.Empty;
        var pullback = row.PullbackPercent is { } pullbackValue && double.IsFinite(pullbackValue)
            ? "(" + Math.Clamp(pullbackValue, 0d, 100d).ToString("0.#", CultureInfo.InvariantCulture) + "%)"
            : string.Empty;

        return new PriceLadderDisplayItem
        {
            Price = row.Price,
            PriceText = FormatPrice(row.Price),
            LabelText = ResolveLabelText(row),
            ProbabilityText = probability,
            PullbackText = pullback,
            TargetPriceText = row.TargetPrice.HasValue ? FormatPrice(row.TargetPrice.Value) : string.Empty,
            Side = row.Side,
            IsCurrent = false
        };
    }

    private static PriceLadderDisplayItem BuildCurrentRow(decimal price)
    {
        return new PriceLadderDisplayItem
        {
            Price = price,
            PriceText = FormatPrice(price),
            LabelText = "PRICE NOW",
            ProbabilityText = string.Empty,
            PullbackText = string.Empty,
            TargetPriceText = string.Empty,
            Side = "current",
            IsCurrent = true
        };
    }

    /// <summary>
    /// The row's caption. A row whose label was not supplied still names its own side;
    /// nothing beyond that is invented.
    /// </summary>
    private static string ResolveLabelText(LadderRow row)
    {
        var label = row.Label.Trim();
        if (label.Length > 0) return label;

        return row.Side switch
        {
            "resistance" => "Resistance",
            "support" => "Support",
            _ => string.Empty
        };
    }

    private static string FormatPrice(decimal price)
    {
        return price.ToString("N2", CultureInfo.InvariantCulture);
    }

    /// <summary>Maps a supplied side onto the app's lowercase vocabulary, or empty when unknown.</summary>
    private static string RecognizeSide(string? side)
    {
        var value = (side ?? string.Empty).Trim().ToLowerInvariant();
        return value is "resistance" or "support" ? value : string.Empty;
    }

    private static decimal? ClampPercent(decimal? value)
    {
        return value.HasValue ? Math.Clamp(value.Value, 0m, 100m) : null;
    }

    /// <summary>
    /// True when at least one probability is supplied and every supplied value sits in the
    /// 0-1 range, i.e. the provider answered with fractions instead of percentages. Absent
    /// values never disqualify the check.
    /// </summary>
    private static bool LooksLikeFractionProbabilities(IEnumerable<decimal?> values)
    {
        var supplied = false;
        foreach (var value in values)
        {
            if (!value.HasValue) continue;
            if (value.Value < 0m || value.Value > 1m) return false;
            supplied = true;
        }

        return supplied;
    }

    /// <summary>One ladder level before presentation: price, caption, side, reach chance, target and pullback.</summary>
    private sealed record LadderRow(
        decimal Price,
        string Label,
        string Side,
        decimal? Probability,
        decimal? TargetPrice,
        double? PullbackPercent);
}
