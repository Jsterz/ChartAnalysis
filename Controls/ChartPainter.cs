using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using ChartAnalysis.Models;

namespace ChartAnalysis.Controls;

/// <summary>
/// Stateless, element-free renderer for a <see cref="ChartRenderData"/>: candlesticks,
/// volume histogram, optional moving averages, RSI and MACD panes, and price/time axes.
/// The caller paints the background; this class only draws foreground content inside the
/// supplied bounds. All brushes and pens are static and frozen, so it works with any
/// <see cref="DrawingContext"/> (a control's OnRender or a RenderTargetBitmap).
/// </summary>
public static class ChartPainter
{
    private const double LeftInset = 6;
    private const double TopInset = 6;
    private const double RightGutter = 56;
    private const double BottomAxis = 18;
    internal const double MinSlotWidth = 8.0;
    internal const double DefaultSlotWidth = MinSlotWidth;
    internal const double MinZoomSlotWidth = 2.0;
    internal const double MaxZoomSlotWidth = 64.0;
    internal const int MaxVisibleCandles = 200;
    internal const double ZoomStep = 1.25;
    internal const double MinVerticalZoom = 0.25;
    internal const double MaxVerticalZoom = 8.0;
    private const double PaneFraction = 0.13;
    private const double MinPaneHeight = 30;
    private const double VolumeFraction = 0.20;
    private const double VolumeOpacity = 0.16;
    private const string EmptyMessage = "No chart data. Press Refresh to retry.";

    private static readonly Typeface LabelTypeface = new("Segoe UI");
    private static readonly Typeface BoldTypeface = new(
        new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

    // Brushes (declared before the pens that reference them; static initializers run in order).
    private static readonly Brush AxisTextBrush = CreateBrush("#888888");
    private static readonly Brush GridBrush = CreateBrush("#2A2A2A");
    private static readonly Brush UpBrush = CreateBrush("#4ADE80");
    private static readonly Brush DownBrush = CreateBrush("#F87171");
    private static readonly Brush CloseUpLabelBrush = CreateBrush("#3DD68C");
    private static readonly Brush Ema5Brush = CreateBrush("#FDE047");
    private static readonly Brush Ema20Brush = CreateBrush("#FB923C");
    private static readonly Brush Ema50Brush = CreateBrush("#A855F7");
    private static readonly Brush Ema200Brush = CreateBrush("#60A5FA");
    private static readonly Brush LastPriceBrush = CreateBrush("#8A8A8A");
    private static readonly Brush RsiBrush = CreateBrush("#E879F9");
    private static readonly Brush GuideBrush = CreateBrush("#444444");
    private static readonly Brush WhiteBrush = CreateBrush("#FFFFFF");
    private static readonly Brush CrosshairBrush = CreateBrush("#6B7280");
    private static readonly Brush CrosshairBadgeBrush = CreateBrush("#2A2E39");

    // Pens.
    private static readonly Pen GridPen = CreatePen(GridBrush, 1);
    private static readonly Pen UpWickPen = CreatePen(UpBrush, 1);
    private static readonly Pen DownWickPen = CreatePen(DownBrush, 1);
    private static readonly Pen Ema5Pen = CreatePen(Ema5Brush, 1.2);
    private static readonly Pen Ema20Pen = CreatePen(Ema20Brush, 1.2);
    private static readonly Pen Ema50Pen = CreatePen(Ema50Brush, 1.4);
    private static readonly Pen Ema200Pen = CreatePen(Ema200Brush, 1.4);
    private static readonly Pen LastPricePen = CreatePen(LastPriceBrush, 1, dashed: true);
    private static readonly Pen RsiPen = CreatePen(RsiBrush, 1.2);
    private static readonly Pen RsiGuidePen = CreatePen(GuideBrush, 1, dashed: true);
    private static readonly Pen MacdPen = CreatePen(Ema5Brush, 1.2);
    private static readonly Pen SignalPen = CreatePen(Ema20Brush, 1.2);
    private static readonly Pen ZeroPen = CreatePen(GuideBrush, 1);
    private static readonly Pen CrosshairPen = CreatePen(CrosshairBrush, 1, dashed: true);

    private static readonly double[] RsiGuides = { 30.0, 70.0 };

    /// <summary>A padded price-axis range used to keep redraws visually stable.</summary>
    public readonly record struct PriceRange(double Min, double Max);

    /// <summary>Which chart axis a mouse-wheel zoom gesture targets.</summary>
    internal enum ChartZoomTarget
    {
        None,
        TimeAxis,
        ValueAxis,
    }

    /// <summary>One label and colour swatch for an indicator legend.</summary>
    public readonly record struct LegendEntry(string Label, string ColorHex);

    /// <summary>Legend entries for the moving-average overlay on the price pane.</summary>
    public static readonly IReadOnlyList<LegendEntry> EmaLegend = new[]
    {
        new LegendEntry("EMA 5", "#FDE047"),
        new LegendEntry("EMA 20", "#FB923C"),
        new LegendEntry("EMA 50", "#A855F7"),
        new LegendEntry("EMA 200", "#60A5FA"),
    };

    /// <summary>Legend entries for the RSI pane.</summary>
    public static readonly IReadOnlyList<LegendEntry> RsiLegend = new[]
    {
        new LegendEntry("RSI 14", "#E879F9"),
        new LegendEntry("Guides 30 / 70", "#444444"),
    };

    /// <summary>Legend entries for the MACD pane.</summary>
    public static readonly IReadOnlyList<LegendEntry> MacdLegend = new[]
    {
        new LegendEntry("MACD 12,26", "#FDE047"),
        new LegendEntry("Signal 9", "#FB923C"),
        new LegendEntry("Histogram up", "#4ADE80"),
        new LegendEntry("Histogram down", "#F87171"),
    };

    private static void IncludeEmaExtremes(ChartRenderData data, int start, int visible, ref double min, ref double max)
    {
        if (!data.Options.ShowMovingAverages || visible <= 0) return;
        IncludeSeriesExtremes(data.Ema5, start, visible, ref min, ref max);
        IncludeSeriesExtremes(data.Ema20, start, visible, ref min, ref max);
        IncludeSeriesExtremes(data.Ema50, start, visible, ref min, ref max);
        IncludeSeriesExtremes(data.Ema200, start, visible, ref min, ref max);
    }

    private static void IncludeSeriesExtremes(
        IReadOnlyList<double?>? values,
        int start,
        int visible,
        ref double min,
        ref double max)
    {
        if (values is null) return;
        var begin = Math.Max(0, start);
        var end = Math.Min(values.Count, start + visible);
        for (var i = begin; i < end; i++)
        {
            if (values[i] is not double value || !double.IsFinite(value)) continue;
            min = Math.Min(min, value);
            max = Math.Max(max, value);
        }
    }

    private static double ClampLabelX(double plotRight, Rect bounds, double labelWidth) =>
        Math.Min(plotRight + 4, Math.Max(bounds.Left, bounds.Right - 2 - labelWidth));

    /// <summary>Cursor-derived crosshair geometry and labels for one hover point.</summary>
    internal readonly record struct CrosshairInfo(
        double Price,
        double PriceY,
        int BarIndex,
        double BarX,
        string PriceLabel,
        string TimeLabel);

    /// <summary>Visible bar window and horizontal panning state for a plot width.</summary>
    internal readonly record struct ChartWindow(
        int Start,
        int Visible,
        double Slot,
        int MaxOffset,
        int Offset);

    private readonly record struct ChartLayout(
        double PlotLeft,
        double PlotTop,
        double PlotRight,
        double PlotBottom,
        double PlotWidth,
        double PlotHeight,
        double PriceBottom,
        double VolumeHeight,
        bool ShowRsi,
        bool ShowMacd,
        double RsiHeight,
        double MacdHeight);

    /// <summary>
    /// Computes the padded price range the chart would use for <paramref name="data"/>
    /// at the supplied size. Returns false when there is nothing to scale yet.
    /// </summary>
    public static bool TryComputePriceRange(
        ChartRenderData? data,
        Rect bounds,
        out PriceRange range,
        int offsetFromLatest = 0,
        double slotWidth = MinSlotWidth,
        double? lastPriceOverride = null)
    {
        range = default;
        if (data is null || data.Bars.Count < 2) return false;

        var plotWidth = PlotWidth(bounds.Width);
        if (plotWidth < 2) return false;

        var bars = data.Bars;
        var window = GetWindow(bars.Count, plotWidth, offsetFromLatest, slotWidth);
        if (window.Visible <= 0) return false;

        var min = double.MaxValue;
        var max = double.MinValue;
        for (var i = 0; i < window.Visible; i++)
        {
            var bar = bars[window.Start + i];
            if (!double.IsFinite(bar.Low) || !double.IsFinite(bar.High)) continue;
            min = Math.Min(min, bar.Low);
            max = Math.Max(max, bar.High);
        }

        if (!double.IsFinite(min) || !double.IsFinite(max)) return false;

        IncludeEmaExtremes(data, window.Start, window.Visible, ref min, ref max);
        if (offsetFromLatest == 0 && lastPriceOverride is double priceOverride
            && double.IsFinite(priceOverride) && priceOverride > 0)
        {
            min = Math.Min(min, priceOverride);
            max = Math.Max(max, priceOverride);
        }

        if (max <= min)
        {
            var mid = (max + min) / 2;
            min = mid - 0.5;
            max = mid + 0.5;
        }

        var padding = (max - min) * 0.04;
        range = new PriceRange(min - padding, max + padding);
        return true;
    }

    internal static ChartWindow GetWindow(
        int totalBars,
        double plotWidth,
        int offsetFromLatest,
        double slotWidth = MinSlotWidth)
    {
        if (totalBars <= 0 || plotWidth <= 0) return new ChartWindow(0, 0, 0, 0, 0);

        var clampedSlot = Math.Clamp(slotWidth, MinZoomSlotWidth, MaxZoomSlotWidth);
        var capacity = Math.Max(1, Math.Min(MaxVisibleCandles, (int)Math.Floor(plotWidth / clampedSlot)));
        var visible = Math.Min(totalBars, capacity);
        var slot = plotWidth / visible;
        var maxOffset = Math.Max(0, totalBars - visible);
        var offset = Math.Clamp(offsetFromLatest, 0, maxOffset);
        var end = totalBars - offset;
        var start = end - visible;
        return new ChartWindow(start, visible, slot, maxOffset, offset);
    }

    internal static double ZoomSlotWidth(double current, int wheelDelta)
    {
        if (!double.IsFinite(current) || current <= 0) return DefaultSlotWidth;
        if (wheelDelta == 0) return current;
        return Math.Clamp(current * Math.Pow(ZoomStep, wheelDelta / 120.0), MinZoomSlotWidth, MaxZoomSlotWidth);
    }

    internal static double ZoomVertical(double current, int wheelDelta)
    {
        if (!double.IsFinite(current) || current <= 0) return 1.0;
        if (wheelDelta == 0) return current;
        return Math.Clamp(current * Math.Pow(ZoomStep, wheelDelta / 120.0), MinVerticalZoom, MaxVerticalZoom);
    }

    internal static PriceRange ApplyVerticalZoom(PriceRange range, double zoom)
    {
        if (!double.IsFinite(zoom) || zoom <= 0 || Math.Abs(zoom - 1) < 1e-9) return range;
        var center = (range.Min + range.Max) / 2;
        var half = (range.Max - range.Min) / 2 / zoom;
        return new PriceRange(center - half, center + half);
    }

    /// <summary>
    /// Clean, evenly spaced price-axis ticks covering [min, max]. Spans of 2 or more
    /// only use whole-number steps so labels stay readable on normal charts.
    /// </summary>
    internal static IReadOnlyList<double> PriceTicks(double min, double max, int targetCount = 7)
    {
        if (!double.IsFinite(min) || !double.IsFinite(max) || max <= min || targetCount < 2)
            return Array.Empty<double>();

        var span = max - min;
        var raw = span / targetCount;
        var magnitude = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        var steps = new[] { 1, 2, 2.5, 5, 10 };
        var wholeOnly = span >= 2;
        var candidates = new List<double>(steps.Length);
        foreach (var factor in steps)
        {
            var candidate = factor * magnitude;
            if (factor == 2.5 && Math.Abs(candidate - Math.Round(candidate)) >= 1e-9) continue;
            if (wholeOnly && Math.Abs(candidate - Math.Round(candidate)) >= 1e-9) continue;
            candidates.Add(candidate);
        }

        if (candidates.Count == 0) return Array.Empty<double>();

        var step = candidates[^1];
        foreach (var candidate in candidates)
        {
            if (candidate >= raw)
            {
                step = candidate;
                break;
            }
        }

        if (!double.IsFinite(step) || step <= 0) return Array.Empty<double>();

        var ticks = new List<double>();
        var firstIndex = Math.Ceiling(min / step - 1e-9);
        for (var k = firstIndex; ; k++)
        {
            var value = k * step;
            if (value > max + 1e-9) break;
            ticks.Add(Math.Round(Math.Round(value / step) * step, 8));
        }

        return ticks;
    }

    internal static ChartZoomTarget HitTestZoomTarget(Rect bounds, Point point)
    {
        if (point.X >= bounds.Right - RightGutter && point.X <= bounds.Right
            && point.Y >= bounds.Top && point.Y <= bounds.Bottom - BottomAxis)
            return ChartZoomTarget.ValueAxis;
        if (GetPlotBounds(bounds).Contains(point)) return ChartZoomTarget.TimeAxis;
        return ChartZoomTarget.None;
    }

    internal static double PlotWidth(double controlWidth) =>
        Math.Max(0, controlWidth - LeftInset - RightGutter);

    internal static Rect GetPlotBounds(Rect bounds) =>
        new(
            bounds.Left + LeftInset,
            bounds.Top + TopInset,
            PlotWidth(bounds.Width),
            Math.Max(0, bounds.Height - TopInset - BottomAxis));

    internal static int OffsetAfterDrag(int startOffset, double deltaX, double slot, int maxOffset)
    {
        var max = Math.Max(0, maxOffset);
        if (slot <= 0 || !double.IsFinite(slot) || !double.IsFinite(deltaX))
            return Math.Clamp(startOffset, 0, max);

        var delta = (int)Math.Round(deltaX / slot, MidpointRounding.AwayFromZero);
        return Math.Clamp(startOffset + delta, 0, max);
    }

    private static bool TryComputeLayout(ChartRenderData data, Rect bounds, out ChartLayout layout)
    {
        layout = default;
        var plotLeft = bounds.Left + LeftInset;
        var plotTop = bounds.Top + TopInset;
        var plotRight = bounds.Right - RightGutter;
        var plotBottom = bounds.Bottom - BottomAxis;
        var plotWidth = plotRight - plotLeft;
        var plotHeight = plotBottom - plotTop;
        if (plotWidth < 2 || plotHeight < 2) return false;

        var options = data.Options;
        var showRsi = options.ShowRsi && data.Rsi14 is { Count: > 0 };
        var showMacd = options.ShowMacd
            && (data.Macd is { Count: > 0 } || data.MacdSignal is { Count: > 0 } || data.MacdHistogram is { Count: > 0 });

        var rsiHeight = showRsi ? Math.Max(MinPaneHeight, plotHeight * PaneFraction) : 0;
        var macdHeight = showMacd ? Math.Max(MinPaneHeight, plotHeight * PaneFraction) : 0;
        var priceHeight = plotHeight - rsiHeight - macdHeight;
        if (priceHeight < 20)
        {
            // Not enough vertical room for the requested panes; drop them and draw price only.
            showRsi = false;
            showMacd = false;
            rsiHeight = 0;
            macdHeight = 0;
            priceHeight = plotHeight;
        }

        var priceBottom = plotTop + priceHeight;
        if (priceBottom - plotTop < 2) return false;

        layout = new ChartLayout(
            plotLeft,
            plotTop,
            plotRight,
            plotBottom,
            plotWidth,
            plotHeight,
            priceBottom,
            priceHeight * VolumeFraction,
            showRsi,
            showMacd,
            rsiHeight,
            macdHeight);
        return true;
    }

    private static bool TryComputeVisibleRange(
        ChartRenderData data,
        int start,
        int visible,
        PriceRange? fixedPriceRange,
        double? lastPriceOverride,
        out double min,
        out double max)
    {
        min = 0;
        max = 0;
        if (fixedPriceRange is { } fixedRange
            && double.IsFinite(fixedRange.Min)
            && double.IsFinite(fixedRange.Max)
            && fixedRange.Max > fixedRange.Min)
        {
            min = fixedRange.Min;
            max = fixedRange.Max;
            return true;
        }

        // Price range over the visible bars.
        var bars = data.Bars;
        min = double.MaxValue;
        max = double.MinValue;
        for (var i = 0; i < visible; i++)
        {
            var bar = bars[start + i];
            if (!double.IsFinite(bar.Low) || !double.IsFinite(bar.High)) continue;
            min = Math.Min(min, bar.Low);
            max = Math.Max(max, bar.High);
        }

        if (!double.IsFinite(min) || !double.IsFinite(max)) return false;

        IncludeEmaExtremes(data, start, visible, ref min, ref max);
        if (start + visible == data.Bars.Count
            && lastPriceOverride is double priceOverride
            && double.IsFinite(priceOverride) && priceOverride > 0)
        {
            min = Math.Min(min, priceOverride);
            max = Math.Max(max, priceOverride);
        }

        if (max <= min)
        {
            var mid = (max + min) / 2;
            min = mid - 0.5;
            max = mid + 0.5;
        }

        var padding = (max - min) * 0.04;
        min -= padding;
        max += padding;
        return true;
    }

    internal static bool TryComputeCrosshair(
        ChartRenderData? data,
        Rect bounds,
        PriceRange? fixedPriceRange,
        Point hover,
        out CrosshairInfo info,
        int offsetFromLatest = 0,
        double slotWidth = MinSlotWidth,
        double verticalZoom = 1.0,
        double? lastPriceOverride = null)
    {
        info = default;
        if (data is null || data.Bars.Count < 2) return false;
        if (bounds.Width <= 0 || bounds.Height <= 0) return false;
        if (!TryComputeLayout(data, bounds, out var layout)) return false;
        if (hover.X < layout.PlotLeft || hover.X > layout.PlotRight
            || hover.Y < layout.PlotTop || hover.Y > layout.PriceBottom) return false;

        var bars = data.Bars;
        var window = GetWindow(bars.Count, layout.PlotWidth, offsetFromLatest, slotWidth);
        if (window.Visible <= 0) return false;
        if (!TryComputeVisibleRange(data, window.Start, window.Visible, fixedPriceRange, lastPriceOverride, out var min, out var max))
            return false;
        var zoomedRange = ApplyVerticalZoom(new PriceRange(min, max), verticalZoom);
        min = zoomedRange.Min;
        max = zoomedRange.Max;

        var price = min + ((layout.PriceBottom - hover.Y) / (layout.PriceBottom - layout.PlotTop) * (max - min));
        price = Math.Clamp(price, min, max);
        var priceY = layout.PriceBottom - ((price - min) / (max - min) * (layout.PriceBottom - layout.PlotTop));
        var local = Math.Clamp((int)Math.Floor((hover.X - layout.PlotLeft) / window.Slot), 0, window.Visible - 1);
        var barIndex = window.Start + local;
        var barX = layout.PlotLeft + ((local + 0.5) * window.Slot);

        info = new CrosshairInfo(
            price,
            priceY,
            barIndex,
            barX,
            price.ToString("0.##", CultureInfo.InvariantCulture),
            FormatTimeLabel(bars, barIndex, data.Series.IsIntraday));
        return true;
    }

    /// <summary>
    /// Draws the chart inside <paramref name="bounds"/> without painting a background.
    /// With no data (or fewer than two bars) draws a centered muted placeholder message.
    /// Passing <paramref name="fixedPriceRange"/> keeps the vertical scale stable across
    /// live/periodic redraws instead of rescaling on every small price change.
    /// Passing <paramref name="hover"/> draws a crosshair with price and time badges at that point.
    /// <paramref name="offsetFromLatest"/> pans the visible window back through older bars.
    /// Passing <paramref name="showEmptyMessage"/> as false leaves the surface blank when there is no data.
    /// </summary>
    public static void Draw(
        DrawingContext dc,
        ChartRenderData? data,
        Rect bounds,
        PriceRange? fixedPriceRange = null,
        Point? hover = null,
        int offsetFromLatest = 0,
        double slotWidth = MinSlotWidth,
        double verticalZoom = 1.0,
        bool showEmptyMessage = true,
        double? lastPriceOverride = null,
        double? previousCloseOverride = null)
    {
        ArgumentNullException.ThrowIfNull(dc);
        if (bounds.Width <= 0 || bounds.Height <= 0) return;

        dc.PushClip(new RectangleGeometry(new Rect(bounds.X, bounds.Y, bounds.Width, bounds.Height)));
        try
        {
            DrawCore(
                dc,
                data,
                bounds,
                fixedPriceRange,
                hover,
                offsetFromLatest,
                slotWidth,
                verticalZoom,
                showEmptyMessage,
                lastPriceOverride,
                previousCloseOverride);
        }
        finally
        {
            dc.Pop();
        }
    }

    private static void DrawCore(
        DrawingContext dc,
        ChartRenderData? data,
        Rect bounds,
        PriceRange? fixedPriceRange,
        Point? hover,
        int offsetFromLatest,
        double slotWidth,
        double verticalZoom,
        bool showEmptyMessage,
        double? lastPriceOverride,
        double? previousCloseOverride)
    {
        if (data is null || data.Bars.Count < 2)
        {
            if (showEmptyMessage) DrawEmptyMessage(dc, bounds);
            return;
        }

        var bars = data.Bars;
        if (!TryComputeLayout(data, bounds, out var layout)) return;

        var plotLeft = layout.PlotLeft;
        var plotTop = layout.PlotTop;
        var plotRight = layout.PlotRight;
        var plotBottom = layout.PlotBottom;
        var plotWidth = layout.PlotWidth;
        var showRsi = layout.ShowRsi;
        var showMacd = layout.ShowMacd;
        var rsiHeight = layout.RsiHeight;
        var macdHeight = layout.MacdHeight;
        var priceBottom = layout.PriceBottom;
        var volumeHeight = layout.VolumeHeight;
        var pricePlotBottom = priceBottom;
        var options = data.Options;

        // Visible bar window: slot width is zoom-controlled, panned back by offsetFromLatest.
        var window = GetWindow(bars.Count, plotWidth, offsetFromLatest, slotWidth);
        var start = window.Start;
        var visible = window.Visible;
        var slot = window.Slot;
        if (visible <= 0) return;
        if (!TryComputeVisibleRange(data, start, visible, fixedPriceRange, lastPriceOverride, out var min, out var max)) return;
        var zoomedRange = ApplyVerticalZoom(new PriceRange(min, max), verticalZoom);
        min = zoomedRange.Min;
        max = zoomedRange.Max;

        double PriceToY(double price) =>
            pricePlotBottom - ((price - min) / (max - min) * (pricePlotBottom - plotTop));
        double BarX(int local) => plotLeft + ((local + 0.5) * slot);
        var bodyWidth = Math.Clamp(slot * 0.62, 1, 9);

        // Price pane: clean horizontal grid lines with right-axis labels.
        foreach (var price in PriceTicks(min, max))
        {
            var y = PriceToY(price);
            dc.DrawLine(GridPen, new Point(plotLeft, y), new Point(plotRight, y));

            var label = CreateLabel(price.ToString("0.##", CultureInfo.InvariantCulture), AxisTextBrush, 10);
            dc.DrawText(label, new Point(ClampLabelX(plotRight, bounds, label.Width), ClampTop(y - (label.Height / 2), bounds, label.Height)));
        }

        // Price-pane content is clipped to the plot area so an overlay outside the
        // bar range (for example a long EMA) cannot spill into the panes below.
        var lastClose = lastPriceOverride is double overrideClose
            && double.IsFinite(overrideClose) && overrideClose > 0
            ? overrideClose
            : bars[^1].Close;
        var showLastClose = window.Start + window.Visible == bars.Count && double.IsFinite(lastClose);
        var lastY = showLastClose ? PriceToY(lastClose) : 0;

        dc.PushClip(new RectangleGeometry(new Rect(plotLeft, plotTop, plotWidth, priceBottom - plotTop)));
        try
        {
            // Volume histogram overlaid faintly along the bottom of the price pane.
            var maxVolume = 0.0;
            for (var i = 0; i < visible; i++)
            {
                var volume = bars[start + i].Volume;
                if (double.IsFinite(volume) && volume > maxVolume) maxVolume = volume;
            }

            if (maxVolume > 0)
            {
                dc.PushOpacity(VolumeOpacity);
                try
                {
                    for (var i = 0; i < visible; i++)
                    {
                        var bar = bars[start + i];
                        if (!double.IsFinite(bar.Volume) || bar.Volume <= 0) continue;
                        var barHeight = Math.Max(0.5, bar.Volume / maxVolume * volumeHeight);
                        var x = BarX(i) - (bodyWidth / 2);
                        dc.DrawRectangle(
                            bar.Close >= bar.Open ? UpBrush : DownBrush,
                            null,
                            new Rect(x, priceBottom - barHeight, bodyWidth, barHeight));
                    }
                }
                finally
                {
                    dc.Pop();
                }
            }

            // Candlesticks.
            for (var i = 0; i < visible; i++)
            {
                var bar = bars[start + i];
                if (!double.IsFinite(bar.Open) || !double.IsFinite(bar.Close)
                    || !double.IsFinite(bar.High) || !double.IsFinite(bar.Low)) continue;

                var x = BarX(i);
                var rising = bar.Close >= bar.Open;
                dc.DrawLine(
                    rising ? UpWickPen : DownWickPen,
                    new Point(x, PriceToY(bar.High)),
                    new Point(x, PriceToY(bar.Low)));

                var openY = PriceToY(bar.Open);
                var closeY = PriceToY(bar.Close);
                var top = Math.Min(openY, closeY);
                var bodyHeight = Math.Max(1, Math.Abs(openY - closeY));
                dc.DrawRectangle(
                    rising ? UpBrush : DownBrush,
                    null,
                    new Rect(x - (bodyWidth / 2), top, bodyWidth, bodyHeight));
            }

            // Moving averages.
            if (options.ShowMovingAverages)
            {
                DrawPolyline(dc, Ema5Pen, data.Ema5, start, visible, plotLeft, slot, PriceToY);
                DrawPolyline(dc, Ema20Pen, data.Ema20, start, visible, plotLeft, slot, PriceToY);
                DrawPolyline(dc, Ema50Pen, data.Ema50, start, visible, plotLeft, slot, PriceToY);
                DrawPolyline(dc, Ema200Pen, data.Ema200, start, visible, plotLeft, slot, PriceToY);
            }

            // Last-close dashed reference line (inside the pane clip).
            if (showLastClose)
            {
                dc.DrawLine(LastPricePen, new Point(plotLeft, lastY), new Point(plotRight, lastY));
            }
        }
        finally
        {
            dc.Pop();
        }

        // Right-edge filled last-price label box (outside the pane clip, clamped to bounds).
        if (showLastClose)
        {
            var previous = previousCloseOverride
                ?? data.Series.PreviousClose
                ?? (bars.Count >= 2 ? bars[^2].Close : lastClose);
            var boxBrush = lastClose >= previous ? CloseUpLabelBrush : DownBrush;
            var label = CreateLabel(
                lastClose.ToString("0.##", CultureInfo.InvariantCulture), WhiteBrush, 10, bold: true);

            var boxX = plotRight + 2;
            var boxWidth = Math.Max(1, bounds.Right - boxX - 2);
            var boxHeight = label.Height + 4;
            var boxY = ClampTop(lastY - (boxHeight / 2), bounds, boxHeight);

            dc.DrawRectangle(boxBrush, null, new Rect(boxX, boxY, boxWidth, boxHeight));
            dc.DrawText(
                label,
                new Point(boxX + Math.Max(0, (boxWidth - label.Width) / 2), boxY + 2));
        }

        // Indicator panes below the price pane.
        var paneTop = priceBottom;
        if (showRsi)
        {
            DrawRsiPane(dc, data.Rsi14, start, visible, plotLeft, plotRight, slot, paneTop, rsiHeight, bounds);
            paneTop += rsiHeight;
        }

        if (showMacd)
        {
            DrawMacdPane(dc, data, start, visible, plotLeft, plotRight, slot, bodyWidth, paneTop, macdHeight);
        }

        // Time axis: up to 6 evenly spaced labels from the visible bars.
        var labelCount = Math.Min(6, visible);
        var previousLocal = -1;
        for (var k = 0; k < labelCount; k++)
        {
            var local = labelCount == 1
                ? 0
                : (int)Math.Round(k * (visible - 1) / (double)(labelCount - 1), MidpointRounding.AwayFromZero);
            if (local == previousLocal) continue;
            previousLocal = local;

            var index = start + local;
            var text = FormatTimeLabel(bars, index, data.Series.IsIntraday);
            var label = CreateLabel(text, AxisTextBrush, 10);
            var centerX = plotLeft + ((local + 0.5) * slot);
            var x = Math.Clamp(centerX - (label.Width / 2), plotLeft, Math.Max(plotLeft, plotRight - label.Width));
            dc.DrawText(label, new Point(x, plotBottom + Math.Max(1, (BottomAxis - label.Height) / 2)));
        }

        // Hover crosshair: dashed lines plus price and time badges.
        if (hover is { } point
            && TryComputeCrosshair(data, bounds, fixedPriceRange, point, out var info, offsetFromLatest, slotWidth, verticalZoom, lastPriceOverride))
        {
            dc.DrawLine(
                CrosshairPen,
                new Point(plotLeft, info.PriceY),
                new Point(plotRight, info.PriceY));
            dc.DrawLine(
                CrosshairPen,
                new Point(info.BarX, plotTop),
                new Point(info.BarX, plotBottom));

            var priceLabel = CreateLabel(info.PriceLabel, WhiteBrush, 10, bold: true);
            var priceBoxX = plotRight + 2;
            var priceBoxWidth = Math.Max(1, bounds.Right - priceBoxX - 2);
            var priceBoxHeight = priceLabel.Height + 4;
            var priceBoxY = ClampTop(info.PriceY - (priceBoxHeight / 2), bounds, priceBoxHeight);
            dc.DrawRoundedRectangle(
                CrosshairBadgeBrush,
                null,
                new Rect(priceBoxX, priceBoxY, priceBoxWidth, priceBoxHeight),
                2,
                2);
            dc.DrawText(
                priceLabel,
                new Point(priceBoxX + Math.Max(0, (priceBoxWidth - priceLabel.Width) / 2), priceBoxY + 2));

            var timeLabel = CreateLabel(info.TimeLabel, WhiteBrush, 10, bold: true);
            var timeBoxWidth = timeLabel.Width + 8;
            var timeBoxHeight = timeLabel.Height + 4;
            var timeBoxX = Math.Clamp(
                info.BarX - (timeBoxWidth / 2),
                plotLeft,
                Math.Max(plotLeft, plotRight - timeBoxWidth));
            var timeBoxY = Math.Clamp(
                plotBottom + ((BottomAxis - timeBoxHeight) / 2),
                plotBottom,
                Math.Max(plotBottom, bounds.Bottom - timeBoxHeight));
            dc.DrawRoundedRectangle(
                CrosshairBadgeBrush,
                null,
                new Rect(timeBoxX, timeBoxY, timeBoxWidth, timeBoxHeight),
                2,
                2);
            dc.DrawText(timeLabel, new Point(timeBoxX + 4, timeBoxY + 2));
        }
    }

    private static void DrawRsiPane(
        DrawingContext dc,
        IReadOnlyList<double?>? rsi,
        int start,
        int visible,
        double plotLeft,
        double plotRight,
        double slot,
        double paneTop,
        double paneHeight,
        Rect bounds)
    {
        double RsiToY(double value) =>
            paneTop + ((100 - Math.Clamp(value, 0, 100)) / 100.0 * paneHeight);

        dc.PushClip(new RectangleGeometry(new Rect(plotLeft, paneTop, plotRight - plotLeft, paneHeight)));
        try
        {
            foreach (var guide in RsiGuides)
            {
                var y = RsiToY(guide);
                dc.DrawLine(RsiGuidePen, new Point(plotLeft, y), new Point(plotRight, y));
            }

            DrawPolyline(dc, RsiPen, rsi, start, visible, plotLeft, slot, RsiToY);
        }
        finally
        {
            dc.Pop();
        }

        // Guide labels live in the right gutter (outside the pane clip), clamped to the control.
        foreach (var guide in RsiGuides)
        {
            var y = RsiToY(guide);
            var label = CreateLabel(guide.ToString("0", CultureInfo.InvariantCulture), AxisTextBrush, 10);
            dc.DrawText(
                label,
                new Point(ClampLabelX(plotRight, bounds, label.Width), ClampTop(y - (label.Height / 2), bounds, label.Height)));
        }
    }

    private static void DrawMacdPane(
        DrawingContext dc,
        ChartRenderData data,
        int start,
        int visible,
        double plotLeft,
        double plotRight,
        double slot,
        double bodyWidth,
        double paneTop,
        double paneHeight)
    {
        var maxAbs = 0.0;
        for (var i = 0; i < visible; i++)
        {
            var index = start + i;
            maxAbs = Math.Max(maxAbs, Math.Abs(ValueAt(data.Macd, index) ?? 0));
            maxAbs = Math.Max(maxAbs, Math.Abs(ValueAt(data.MacdSignal, index) ?? 0));
            maxAbs = Math.Max(maxAbs, Math.Abs(ValueAt(data.MacdHistogram, index) ?? 0));
        }

        if (!double.IsFinite(maxAbs) || maxAbs <= 0) maxAbs = 1;

        var zeroY = paneTop + (paneHeight / 2);
        var half = Math.Max(1, (paneHeight / 2) - 2);
        double MacdToY(double value) => zeroY - (Math.Clamp(value, -maxAbs, maxAbs) / maxAbs * half);

        dc.PushClip(new RectangleGeometry(new Rect(plotLeft, paneTop, plotRight - plotLeft, paneHeight)));
        try
        {
            // Histogram bars, green at or above zero and red below.
            dc.PushOpacity(0.6);
            try
            {
                for (var i = 0; i < visible; i++)
                {
                    var value = ValueAt(data.MacdHistogram, start + i);
                    if (value is null) continue;

                    var y = MacdToY(value.Value);
                    var top = Math.Min(zeroY, y);
                    var barHeight = Math.Max(0.5, Math.Abs(y - zeroY));
                    dc.DrawRectangle(
                        value.Value >= 0 ? UpBrush : DownBrush,
                        null,
                        new Rect(plotLeft + ((i + 0.5) * slot) - (bodyWidth / 2), top, bodyWidth, barHeight));
                }
            }
            finally
            {
                dc.Pop();
            }

            // Zero line, MACD line and signal line.
            dc.DrawLine(ZeroPen, new Point(plotLeft, zeroY), new Point(plotRight, zeroY));
            DrawPolyline(dc, MacdPen, data.Macd, start, visible, plotLeft, slot, MacdToY);
            DrawPolyline(dc, SignalPen, data.MacdSignal, start, visible, plotLeft, slot, MacdToY);
        }
        finally
        {
            dc.Pop();
        }
    }

    private static void DrawPolyline(
        DrawingContext dc,
        Pen pen,
        IReadOnlyList<double?>? values,
        int start,
        int count,
        double plotLeft,
        double slot,
        Func<double, double> toY)
    {
        if (values is null || count < 2) return;

        var points = new List<Point>(count);
        for (var i = 0; i < count; i++)
        {
            if (ValueAt(values, start + i) is not double value) continue;
            var y = toY(value);
            if (!double.IsFinite(y)) continue;
            points.Add(new Point(plotLeft + ((i + 0.5) * slot), y));
        }

        if (points.Count < 2) return;

        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            context.BeginFigure(points[0], false, false);
            for (var i = 1; i < points.Count; i++)
            {
                context.LineTo(points[i], true, false);
            }
        }

        geometry.Freeze();
        dc.DrawGeometry(null, pen, geometry);
    }

    private static string FormatTimeLabel(IReadOnlyList<PriceBar> bars, int index, bool intraday)
    {
        var time = bars[index].Time;
        if (intraday)
        {
            var newDay = index > 0 && bars[index - 1].Time.Date != time.Date;
            return time.ToString(newDay ? "dd MMM" : "HH:mm", CultureInfo.InvariantCulture);
        }

        var newYear = index > 0 && bars[index - 1].Time.Year != time.Year;
        return time.ToString(newYear ? "yyyy" : "dd MMM", CultureInfo.InvariantCulture);
    }

    private static void DrawEmptyMessage(DrawingContext dc, Rect bounds)
    {
        var text = CreateLabel(EmptyMessage, AxisTextBrush, 12);
        text.TextAlignment = TextAlignment.Center;
        text.MaxTextWidth = Math.Max(1, bounds.Width);
        dc.DrawText(text, new Point(bounds.Left, bounds.Top + Math.Max(0, (bounds.Height - text.Height) / 2)));
    }

    private static FormattedText CreateLabel(string text, Brush brush, double size, bool bold = false) =>
        new(
            text,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            bold ? BoldTypeface : LabelTypeface,
            size,
            brush,
            pixelsPerDip: 1.0);

    private static double? ValueAt(IReadOnlyList<double?>? values, int index)
    {
        if (values is null || index < 0 || index >= values.Count) return null;
        var value = values[index];
        return value is double number && double.IsFinite(number) ? number : null;
    }

    private static double ClampTop(double top, Rect bounds, double height) =>
        Math.Clamp(top, bounds.Top, Math.Max(bounds.Top, bounds.Bottom - height));

    private static SolidColorBrush CreateBrush(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

    private static Pen CreatePen(Brush brush, double thickness, bool dashed = false)
    {
        var pen = new Pen(brush, thickness);
        if (dashed) pen.DashStyle = new DashStyle(new[] { 4.0, 4.0 }, 0);
        pen.Freeze();
        return pen;
    }
}
