using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ChartAnalysis.Controls;
using ChartAnalysis.Models;

namespace ChartAnalysis.Services;

/// <summary>
/// Renders a <see cref="ChartRenderData"/> or a live <see cref="ChartPaneSnapshot"/> to PNG
/// bytes using WPF's software <see cref="RenderTargetBitmap"/>. Must be called on the WPF UI
/// thread (STA): the visual and bitmap types require a WPF dispatcher thread.
/// </summary>
public static class ChartImageService
{
    private const double HeaderLeft = 16;
    private const double HeaderTop = 10;
    private const double ChartTop = 44;
    private const double HeaderFontSize = 18;
    private const double CombinedHeaderLeft = 12;
    private const double CombinedHeaderFontSize = 14;
    private const double CombinedChartTop = 38;
    private const double DefaultAspectRatio = 1.5;
    private const double MinAspectRatio = 0.8;
    private const double MaxAspectRatio = 1.6;

    private static readonly Typeface HeaderTypeface = new(
        new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Brush BackgroundBrush = CreateBrush("#0F1115");
    private static readonly Brush HeaderBrush = CreateBrush("#E8E8E8");

    /// <summary>
    /// Renders the chart as a PNG image of <paramref name="width"/> x <paramref name="height"/>
    /// pixels: dark background, a one-line header with symbol, timeframe, source and last
    /// price change, and the chart painted by <see cref="ChartPainter.Draw"/>.
    /// Must be called on the WPF UI thread (STA).
    /// </summary>
    /// <param name="data">Chart series and indicators to draw.</param>
    /// <param name="width">Image width in pixels; must be positive.</param>
    /// <param name="height">Image height in pixels; must be positive.</param>
    /// <returns>The encoded PNG file bytes.</returns>
    public static byte[] RenderPng(ChartRenderData data, int width = 1280, int height = 720)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width), "Width must be positive.");
        if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height), "Height must be positive.");

        var snapshot = CreateLegacySnapshot(data, width, height);
        return RenderSnapshotPng(snapshot, width, height);
    }

    public static byte[] RenderCombinedPng(
        IReadOnlyList<ChartRenderData> charts,
        IReadOnlyList<string>? labels = null,
        int width = 1920,
        int height = 720)
    {
        ArgumentNullException.ThrowIfNull(charts);
        if (charts.Count == 0) throw new ArgumentException("At least one chart is required.", nameof(charts));
        if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width), "Width must be positive.");
        if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height), "Height must be positive.");

        var panelWidth = CombinedPanelWidth(width, charts.Count);
        var snapshots = new ChartPaneSnapshot[charts.Count];
        for (var i = 0; i < charts.Count; i++)
        {
            var data = charts[i];
            ArgumentNullException.ThrowIfNull(data);
            snapshots[i] = CreateLegacySnapshot(data, panelWidth, height);
        }

        return RenderCombinedSnapshotPng(snapshots, labels, width, height);
    }

    /// <summary>
    /// Renders one live pane snapshot as a PNG image of <paramref name="width"/> x
    /// <paramref name="height"/> pixels. When <paramref name="height"/> is null the height is
    /// derived from the snapshot's pane aspect ratio (clamped, fallback 1.5).
    /// Must be called on the WPF UI thread (STA).
    /// </summary>
    public static byte[] RenderSnapshotPng(ChartPaneSnapshot snapshot, int width = 960, int? height = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width), "Width must be positive.");

        int resolvedHeight;
        if (height is int explicitHeight)
        {
            if (explicitHeight <= 0) throw new ArgumentOutOfRangeException(nameof(height), "Height must be positive.");
            resolvedHeight = explicitHeight;
        }
        else
        {
            resolvedHeight = ComputeCanvasHeight(width, new[] { snapshot });
        }

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(BackgroundBrush, null, new Rect(0, 0, width, resolvedHeight));

            var header = new FormattedText(
                BuildHeader(snapshot.Data, timeframeOverride: null, lastPriceOverride: snapshot.LastPriceOverride),
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                HeaderTypeface,
                HeaderFontSize,
                HeaderBrush,
                pixelsPerDip: 1.0);
            dc.DrawText(header, new Point(HeaderLeft, HeaderTop));

            DrawPanel(dc, snapshot, new Rect(0, ChartTop, width, Math.Max(0, resolvedHeight - ChartTop)));
        }

        return EncodePng(visual, width, resolvedHeight);
    }

    /// <summary>
    /// Renders several live pane snapshots side by side. When <paramref name="height"/> is null
    /// the panel width is <c>width / count</c> and the canvas height is the panel width times the
    /// clamped average pane aspect ratio (fallback 1.5).
    /// Must be called on the WPF UI thread (STA).
    /// </summary>
    public static byte[] RenderCombinedSnapshotPng(
        IReadOnlyList<ChartPaneSnapshot> snapshots,
        IReadOnlyList<string>? labels = null,
        int width = 1920,
        int? height = null)
    {
        ArgumentNullException.ThrowIfNull(snapshots);
        if (snapshots.Count == 0) throw new ArgumentException("At least one snapshot is required.", nameof(snapshots));
        if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width), "Width must be positive.");

        var panelWidth = CombinedPanelWidth(width, snapshots.Count);
        int resolvedHeight;
        if (height is int explicitHeight)
        {
            if (explicitHeight <= 0) throw new ArgumentOutOfRangeException(nameof(height), "Height must be positive.");
            resolvedHeight = explicitHeight;
        }
        else
        {
            resolvedHeight = ComputeCanvasHeight(panelWidth, snapshots);
        }

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(BackgroundBrush, null, new Rect(0, 0, width, resolvedHeight));

            var dividerPen = new Pen(CreateBrush("#2A2A2A"), 1);
            dividerPen.Freeze();

            for (var i = 0; i < snapshots.Count; i++)
            {
                var snapshot = snapshots[i];
                ArgumentNullException.ThrowIfNull(snapshot);
                var left = i * panelWidth;
                var label = labels is not null && i < labels.Count ? labels[i] : null;
                var header = new FormattedText(
                    BuildHeader(snapshot.Data, label, lastPriceOverride: snapshot.LastPriceOverride),
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    HeaderTypeface,
                    CombinedHeaderFontSize,
                    HeaderBrush,
                    pixelsPerDip: 1.0)
                {
                    MaxTextWidth = Math.Max(1, panelWidth - (CombinedHeaderLeft * 2)),
                    MaxLineCount = 1,
                    Trimming = TextTrimming.CharacterEllipsis,
                };
                dc.DrawText(header, new Point(left + CombinedHeaderLeft, HeaderTop));

                DrawPanel(
                    dc,
                    snapshot,
                    new Rect(left, CombinedChartTop, panelWidth, Math.Max(0, resolvedHeight - CombinedChartTop)));

                if (i > 0)
                {
                    dc.DrawLine(dividerPen, new Point(left, 0), new Point(left, resolvedHeight));
                }
            }
        }

        return EncodePng(visual, width, resolvedHeight);
    }

    internal static double CombinedPanelWidth(int width, int count) =>
        count <= 0 ? 0 : width / (double)count;

    /// <summary>
    /// Average pane height/width ratio clamped to [0.8, 1.6]. Panes with missing, non-finite
    /// or non-positive dimensions contribute the 1.5 fallback ratio instead of being skipped,
    /// and an empty list falls back to 1.5.
    /// </summary>
    internal static double AverageAspectRatio(IReadOnlyList<ChartPaneSnapshot> snapshots)
    {
        if (snapshots.Count == 0) return DefaultAspectRatio;

        var sum = 0.0;
        for (var i = 0; i < snapshots.Count; i++)
        {
            var snapshot = snapshots[i];
            if (snapshot is null
                || !double.IsFinite(snapshot.PaneWidth) || !double.IsFinite(snapshot.PaneHeight)
                || snapshot.PaneWidth <= 0 || snapshot.PaneHeight <= 0)
            {
                sum += DefaultAspectRatio;
                continue;
            }

            sum += snapshot.PaneHeight / snapshot.PaneWidth;
        }

        return Math.Clamp(sum / snapshots.Count, MinAspectRatio, MaxAspectRatio);
    }

    internal static int ComputeCanvasHeight(double panelWidth, IReadOnlyList<ChartPaneSnapshot> snapshots) =>
        Math.Max(1, (int)Math.Round(panelWidth * AverageAspectRatio(snapshots), MidpointRounding.AwayFromZero));

    internal static double ComputeSlotWidth(double panelWidth, int visibleBars) =>
        ChartPainter.PlotWidth(panelWidth) / Math.Max(1, visibleBars);

    private static ChartPaneSnapshot CreateLegacySnapshot(
        ChartRenderData data,
        double paneWidth,
        double paneHeight)
    {
        var visibleBars = ChartPainter.GetWindow(
            data.Bars.Count,
            ChartPainter.PlotWidth(paneWidth),
            offsetFromLatest: 0,
            ChartPainter.DefaultSlotWidth).Visible;
        return new ChartPaneSnapshot(
            data,
            OffsetFromLatest: 0,
            VisibleBars: visibleBars,
            VerticalZoom: 1.0,
            StablePriceRange: null,
            LastPriceOverride: null,
            PreviousCloseOverride: null,
            PaneWidth: paneWidth,
            PaneHeight: paneHeight);
    }

    private static void DrawPanel(DrawingContext dc, ChartPaneSnapshot snapshot, Rect bounds)
    {
        var slotWidth = ComputeSlotWidth(bounds.Width, snapshot.VisibleBars);
        ChartPainter.Draw(
            dc,
            snapshot.Data,
            bounds,
            fixedPriceRange: snapshot.StablePriceRange,
            offsetFromLatest: snapshot.OffsetFromLatest,
            slotWidth: slotWidth,
            verticalZoom: snapshot.VerticalZoom,
            showEmptyMessage: false,
            lastPriceOverride: snapshot.LastPriceOverride,
            previousCloseOverride: snapshot.PreviousCloseOverride);
    }

    private static byte[] EncodePng(DrawingVisual visual, int width, int height)
    {
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));

        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private static string BuildHeader(
        ChartRenderData data,
        string? timeframeOverride = null,
        double? lastPriceOverride = null)
    {
        var series = data.Series;
        var timeframe = timeframeOverride ?? ChartTimeframes.Label(series.Timeframe);
        var bars = series.Bars;
        if (bars.Count == 0)
        {
            return string.Format(
                CultureInfo.InvariantCulture,
                "{0} · {1} · {2}",
                series.DisplayName,
                timeframe,
                series.Source);
        }

        var last = lastPriceOverride is double overridePrice
            && double.IsFinite(overridePrice) && overridePrice > 0
            ? overridePrice
            : bars[^1].Close;
        return string.Format(
            CultureInfo.InvariantCulture,
            "{0} · {1} · {2} · last {3:0.##}",
            series.DisplayName,
            timeframe,
            series.Source,
            last);
    }

    private static SolidColorBrush CreateBrush(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }
}
