using ChartAnalysis.Models;

namespace ChartAnalysis.Controls;

/// <summary>
/// A live viewport snapshot of one chart pane: the rendered data together with the
/// user's pan/zoom, stable price range and shared-price overrides, plus the pane size.
/// </summary>
public sealed record ChartPaneSnapshot(
    ChartRenderData Data,
    int OffsetFromLatest,
    int VisibleBars,
    double VerticalZoom,
    ChartPainter.PriceRange? StablePriceRange,
    double? LastPriceOverride,
    double? PreviousCloseOverride,
    double PaneWidth,
    double PaneHeight);
