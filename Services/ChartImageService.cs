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
/// Renders a <see cref="ChartRenderData"/> to PNG bytes using WPF's software
/// <see cref="RenderTargetBitmap"/>. Must be called on the WPF UI thread (STA): the
/// visual and bitmap types require a WPF dispatcher thread.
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

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(BackgroundBrush, null, new Rect(0, 0, width, height));

            var header = new FormattedText(
                BuildHeader(data),
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                HeaderTypeface,
                HeaderFontSize,
                HeaderBrush,
                pixelsPerDip: 1.0);
            dc.DrawText(header, new Point(HeaderLeft, HeaderTop));

            ChartPainter.Draw(dc, data, new Rect(0, ChartTop, width, Math.Max(0, height - ChartTop)));
        }

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));

        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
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

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(BackgroundBrush, null, new Rect(0, 0, width, height));

            var panelWidth = width / (double)charts.Count;
            var dividerPen = new Pen(CreateBrush("#2A2A2A"), 1);
            dividerPen.Freeze();

            for (var i = 0; i < charts.Count; i++)
            {
                var data = charts[i];
                ArgumentNullException.ThrowIfNull(data);
                var left = i * panelWidth;
                var label = labels is not null && i < labels.Count ? labels[i] : null;
                var header = new FormattedText(
                    BuildHeader(data, label),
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

                ChartPainter.Draw(
                    dc,
                    data,
                    new Rect(left, CombinedChartTop, panelWidth, Math.Max(0, height - CombinedChartTop)));

                if (i > 0)
                {
                    dc.DrawLine(dividerPen, new Point(left, 0), new Point(left, height));
                }
            }
        }

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));

        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private static string BuildHeader(ChartRenderData data, string? timeframeOverride = null)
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

        var last = bars[^1].Close;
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
