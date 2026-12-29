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

    private static readonly double[] RsiGuides = { 30.0, 70.0 };

    /// <summary>A padded price-axis range used to keep redraws visually stable.</summary>
    public readonly record struct PriceRange(double Min, double Max);

    /// <summary>
    /// Computes the padded price range the chart would use for <paramref name="data"/>
    /// at the supplied size. Returns false when there is nothing to scale yet.
    /// </summary>
    public static bool TryComputePriceRange(ChartRenderData? data, Rect bounds, out PriceRange range)
    {
        range = default;
        if (data is null || data.Bars.Count < 2) return false;

        var plotLeft = bounds.Left + LeftInset;
        var plotRight = bounds.Right - RightGutter;
        var plotWidth = plotRight - plotLeft;
        if (plotWidth < 2) return false;

        var bars = data.Bars;
        var start = GetVisibleWindow(bars.Count, plotWidth, out var visible, out _);

        var min = double.MaxValue;
        var max = double.MinValue;
        for (var i = 0; i < visible; i++)
        {
            var bar = bars[start + i];
            if (!double.IsFinite(bar.Low) || !double.IsFinite(bar.High)) continue;
            min = Math.Min(min, bar.Low);
            max = Math.Max(max, bar.High);
        }

        if (!double.IsFinite(min) || !double.IsFinite(max)) return false;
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

    private static int GetVisibleWindow(int total, double plotWidth, out int visible, out double slot)
    {
        var start = 0;
        visible = total;
        slot = plotWidth / total;
        if (slot < 1)
        {
            visible = Math.Min(total, Math.Max(1, (int)plotWidth));
            start = total - visible;
            slot = plotWidth / visible;
        }

        return start;
    }

    /// <summary>
    /// Draws the chart inside <paramref name="bounds"/> without painting a background.
    /// With no data (or fewer than two bars) draws a centered muted placeholder message.
    /// Passing <paramref name="fixedPriceRange"/> keeps the vertical scale stable across
    /// live/periodic redraws instead of rescaling on every small price change.
    /// </summary>
    public static void Draw(
        DrawingContext dc,
        ChartRenderData? data,
        Rect bounds,
        PriceRange? fixedPriceRange = null)
    {
        ArgumentNullException.ThrowIfNull(dc);
        if (bounds.Width <= 0 || bounds.Height <= 0) return;

        if (data is null || data.Bars.Count < 2)
        {
            DrawEmptyMessage(dc, bounds);
            return;
        }

        var bars = data.Bars;
        var plotLeft = bounds.Left + LeftInset;
        var plotTop = bounds.Top + TopInset;
        var plotRight = bounds.Right - RightGutter;
        var plotBottom = bounds.Bottom - BottomAxis;
        var plotWidth = plotRight - plotLeft;
        var plotHeight = plotBottom - plotTop;
        if (plotWidth < 2 || plotHeight < 2) return;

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
        var volumeHeight = priceHeight * VolumeFraction;
        var pricePlotBottom = priceBottom;
        if (pricePlotBottom - plotTop < 2) return;

        // Visible bar window: drop all but the last plotWidth bars when slots get sub-pixel.
        var start = GetVisibleWindow(bars.Count, plotWidth, out var visible, out var slot);

        double min;
        double max;
        if (fixedPriceRange is { } fixedRange
            && double.IsFinite(fixedRange.Min)
            && double.IsFinite(fixedRange.Max)
            && fixedRange.Max > fixedRange.Min)
        {
            min = fixedRange.Min;
            max = fixedRange.Max;
        }
        else
        {
            // Price range over the visible bars.
            min = double.MaxValue;
            max = double.MinValue;
            for (var i = 0; i < visible; i++)
            {
                var bar = bars[start + i];
                if (!double.IsFinite(bar.Low) || !double.IsFinite(bar.High)) continue;
                min = Math.Min(min, bar.Low);
                max = Math.Max(max, bar.High);
            }

            if (!double.IsFinite(min) || !double.IsFinite(max)) return;
            if (max <= min)
            {
                var mid = (max + min) / 2;
                min = mid - 0.5;
                max = mid + 0.5;
            }

            var padding = (max - min) * 0.04;
            min -= padding;
            max += padding;
        }

        double PriceToY(double price) =>
            pricePlotBottom - ((price - min) / (max - min) * (pricePlotBottom - plotTop));
        double BarX(int local) => plotLeft + ((local + 0.5) * slot);
        var bodyWidth = Math.Clamp(slot * 0.62, 1, 9);

        // Price pane: 4 horizontal grid lines with right-axis labels.
        for (var i = 0; i < 4; i++)
        {
            var price = max - ((max - min) * i / 3.0);
            var y = PriceToY(price);
            dc.DrawLine(GridPen, new Point(plotLeft, y), new Point(plotRight, y));

            var label = CreateLabel(price.ToString("0.##", CultureInfo.InvariantCulture), AxisTextBrush, 10);
            dc.DrawText(label, new Point(plotRight + 4, ClampTop(y - (label.Height / 2), bounds, label.Height)));
        }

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

            dc.Pop();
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

        // Last-close reference line and right-edge filled label box.
        var lastClose = bars[^1].Close;
        if (double.IsFinite(lastClose))
        {
            var lastY = PriceToY(lastClose);
            dc.DrawLine(LastPricePen, new Point(plotLeft, lastY), new Point(plotRight, lastY));

            var previous = data.Series.PreviousClose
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

        foreach (var guide in RsiGuides)
        {
            var y = RsiToY(guide);
            dc.DrawLine(RsiGuidePen, new Point(plotLeft, y), new Point(plotRight, y));

            var label = CreateLabel(guide.ToString("0", CultureInfo.InvariantCulture), AxisTextBrush, 10);
            dc.DrawText(label, new Point(plotRight + 4, ClampTop(y - (label.Height / 2), bounds, label.Height)));
        }

        DrawPolyline(dc, RsiPen, rsi, start, visible, plotLeft, slot, RsiToY);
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

        // Histogram bars, green at or above zero and red below.
        dc.PushOpacity(0.6);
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

        dc.Pop();

        // Zero line, MACD line and signal line.
        dc.DrawLine(ZeroPen, new Point(plotLeft, zeroY), new Point(plotRight, zeroY));
        DrawPolyline(dc, MacdPen, data.Macd, start, visible, plotLeft, slot, MacdToY);
        DrawPolyline(dc, SignalPen, data.MacdSignal, start, visible, plotLeft, slot, MacdToY);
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
