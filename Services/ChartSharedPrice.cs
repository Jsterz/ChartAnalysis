using System;
using System.Collections.Generic;
using ChartAnalysis.Models;

namespace ChartAnalysis.Services;

/// <summary>A pane's candidate current-price point, derived from its newest bar.</summary>
public readonly record struct ChartPricePoint(
    string SymbolKey,
    double Price,
    DateTime? Time,
    double? PreviousClose,
    int BarMinutes,
    string Source);

/// <summary>The canonical current price resolved across chart panes.</summary>
public readonly record struct ChartSharedPrice(
    double Price,
    double? PreviousClose,
    DateTime? Time,
    string Source);

/// <summary>Pure helpers that extract and reconcile a single current price from chart series.</summary>
public static class ChartSharedPriceResolver
{
    public static ChartPricePoint? FromSeries(ChartSeries? series)
    {
        if (series is null || series.Bars.Count == 0) return null;

        var last = series.Bars[series.Bars.Count - 1];
        if (!double.IsFinite(last.Close) || last.Close <= 0) return null;

        double? previousClose = series.PreviousClose is { } pc && double.IsFinite(pc) && pc > 0
            ? pc
            : null;

        return new ChartPricePoint(
            series.Symbol,
            last.Close,
            last.Time,
            previousClose,
            series.BarMinutes,
            series.Source ?? "");
    }

    public static ChartSharedPrice? Resolve(IReadOnlyList<ChartPricePoint?> points, string? symbolKey = null)
    {
        if (points is null) return null;

        var filterSymbol = !string.IsNullOrWhiteSpace(symbolKey);
        ChartPricePoint? best = null;

        for (var i = 0; i < points.Count; i++)
        {
            var point = points[i];
            if (point is not { } candidate) continue;
            if (filterSymbol && !string.Equals(candidate.SymbolKey, symbolKey, StringComparison.Ordinal)) continue;
            if (!double.IsFinite(candidate.Price) || candidate.Price <= 0) continue;

            if (best is not { } current || IsBetter(candidate, current))
            {
                best = candidate;
            }
        }

        if (best is not { } chosen) return null;
        return new ChartSharedPrice(chosen.Price, chosen.PreviousClose, chosen.Time, chosen.Source);
    }

    private static bool IsBetter(ChartPricePoint candidate, ChartPricePoint current)
    {
        var candidateTime = candidate.Time;
        var currentTime = current.Time;
        if (candidateTime.HasValue != currentTime.HasValue) return candidateTime.HasValue;
        if (candidateTime.HasValue && currentTime.HasValue && candidateTime.Value != currentTime.Value)
            return candidateTime.Value > currentTime.Value;
        if (candidate.BarMinutes != current.BarMinutes) return candidate.BarMinutes < current.BarMinutes;
        return false;
    }
}
