using System.Globalization;
using System.Windows;
using System.Windows.Media;
using ChartAnalysis.Models;

namespace ChartAnalysis.Controls;

/// <summary>
/// Lightweight daily OHLC candlestick chart with volume bars, a 20-day moving
/// average and a last-close reference line. Drawn directly so the app needs no
/// third-party charting dependency.
/// </summary>
public sealed class DailyPriceChart : FrameworkElement
{
    private static readonly Typeface LabelTypeface = new("Segoe UI");
    private static readonly Brush GridBrush = CreateBrush("#2A2A2A");
    private static readonly Brush AxisTextBrush = CreateBrush("#777777");
    private static readonly Brush UpBrush = CreateBrush("#4ADE80");
    private static readonly Brush DownBrush = CreateBrush("#F87171");
    private static readonly Brush FlatBrush = CreateBrush("#E8E8E8");
    private static readonly Brush MovingAverageBrush = CreateBrush("#60A5FA");
    private static readonly Brush LastPriceBrush = CreateBrush("#8A8A8A");

    private static readonly Pen GridPen = CreatePen(GridBrush, 1);
    private static readonly Pen UpWickPen = CreatePen(UpBrush, 1);
    private static readonly Pen DownWickPen = CreatePen(DownBrush, 1);
    private static readonly Pen FlatWickPen = CreatePen(FlatBrush, 1);
    private static readonly Pen MovingAveragePen = CreatePen(MovingAverageBrush, 1.4);
    private static readonly Pen LastPricePen = CreateDashedPen(LastPriceBrush, 1);

    private IReadOnlyList<DailyPrice> _prices = Array.Empty<DailyPrice>();
    private string _emptyMessage = "No daily history loaded.";

    public void SetPrices(IReadOnlyList<DailyPrice> prices, string? emptyMessage = null)
    {
        _prices = prices ?? Array.Empty<DailyPrice>();
        if (emptyMessage is not null) _emptyMessage = emptyMessage;
        InvalidateVisual();
    }

    public void Clear()
    {
        _prices = Array.Empty<DailyPrice>();
        _emptyMessage = "No daily history loaded.";
        InvalidateVisual();
    }

    // No OnRenderSizeChanged override: WPF re-renders automatically when the
    // render size changes (the old explicit InvalidateVisual() here was
    // redundant and just scheduled a second layout/render pass per resize).

    protected override void OnRender(DrawingContext drawingContext)
    {
        var width = ActualWidth;
        var height = ActualHeight;
        if (width < 20 || height < 20) return;

        if (_prices.Count < 2)
        {
            DrawEmptyMessage(drawingContext, width, height);
            return;
        }

        const double leftMargin = 48;
        const double rightMargin = 8;
        const double topMargin = 8;
        const double bottomMargin = 22;

        var plotLeft = leftMargin;
        var plotRight = width - rightMargin;
        var plotTop = topMargin;
        var plotBottom = height - bottomMargin;
        if (plotRight - plotLeft < 60 || plotBottom - plotTop < 80) return;

        var totalHeight = plotBottom - plotTop;
        var volumeHeight = Math.Max(24, totalHeight * 0.16);
        var volumeTop = plotBottom - volumeHeight;
        var priceBottom = volumeTop - 10;

        var min = double.MaxValue;
        var max = double.MinValue;
        foreach (var price in _prices)
        {
            min = Math.Min(min, price.Low);
            max = Math.Max(max, price.High);
        }

        if (!double.IsFinite(min) || !double.IsFinite(max)) return;
        if (max <= min) max = min + 1;

        var padding = (max - min) * 0.04;
        min -= padding;
        max += padding;

        double PriceToY(double price) =>
            priceBottom - ((price - min) / (max - min) * (priceBottom - plotTop));

        // Price grid and axis labels.
        for (var i = 0; i <= 4; i++)
        {
            var price = max - ((max - min) * i / 4.0);
            var y = PriceToY(price);
            drawingContext.DrawLine(GridPen, new Point(plotLeft, y), new Point(plotRight, y));

            var label = CreateLabel(price.ToString("0.00", CultureInfo.InvariantCulture));
            drawingContext.DrawText(
                label,
                new Point(plotLeft - 6 - label.Width, y - (label.Height / 2)));
        }

        var slotWidth = (plotRight - plotLeft) / _prices.Count;
        var bodyWidth = Math.Max(1, Math.Min(9, slotWidth * 0.62));

        // Volume histogram in the lower strip.
        var maxVolume = _prices.Max(price => price.Volume);
        if (maxVolume > 0)
        {
            drawingContext.PushOpacity(0.38);
            for (var i = 0; i < _prices.Count; i++)
            {
                var price = _prices[i];
                var barHeight = Math.Max(0.5, price.Volume / maxVolume * volumeHeight);
                var x = plotLeft + ((i + 0.5) * slotWidth) - (bodyWidth / 2);

                drawingContext.DrawRectangle(
                    price.Close >= price.Open ? UpBrush : DownBrush,
                    null,
                    new Rect(x, plotBottom - barHeight, bodyWidth, barHeight));
            }

            drawingContext.Pop();
        }

        // Daily candlesticks.
        for (var i = 0; i < _prices.Count; i++)
        {
            var price = _prices[i];
            var x = plotLeft + ((i + 0.5) * slotWidth);
            var rising = price.Close >= price.Open;
            var isFlat = price.Close == price.Open;
            var wickPen = isFlat ? FlatWickPen : rising ? UpWickPen : DownWickPen;
            var bodyBrush = isFlat ? FlatBrush : rising ? UpBrush : DownBrush;

            drawingContext.DrawLine(
                wickPen,
                new Point(x, PriceToY(price.High)),
                new Point(x, PriceToY(price.Low)));

            var openY = PriceToY(price.Open);
            var closeY = PriceToY(price.Close);
            var top = Math.Min(openY, closeY);
            var bodyHeight = Math.Max(1, Math.Abs(openY - closeY));

            drawingContext.DrawRectangle(
                bodyBrush,
                null,
                new Rect(x - (bodyWidth / 2), top, bodyWidth, bodyHeight));
        }

        // 20-day simple moving average.
        const int averagePeriod = 20;
        if (_prices.Count >= averagePeriod)
        {
            var geometry = new StreamGeometry();
            using (var context = geometry.Open())
            {
                var started = false;

                // Running sum: add each day's close and subtract the one that
                // just left the 20-day window, instead of re-summing all 20
                // closes for every point (the old nested loop did ~20x the
                // necessary work on each render).
                var sum = 0.0;
                for (var i = 0; i < _prices.Count; i++)
                {
                    sum += _prices[i].Close;
                    if (i >= averagePeriod)
                    {
                        sum -= _prices[i - averagePeriod].Close;
                    }

                    // The first average exists only once 20 closes are in.
                    if (i < averagePeriod - 1) continue;

                    var point = new Point(
                        plotLeft + ((i + 0.5) * slotWidth),
                        PriceToY(sum / averagePeriod));

                    if (!started)
                    {
                        context.BeginFigure(point, false, false);
                        started = true;
                    }
                    else
                    {
                        context.LineTo(point, true, false);
                    }
                }
            }

            geometry.Freeze();
            drawingContext.DrawGeometry(null, MovingAveragePen, geometry);
        }

        // Last close reference line.
        var lastCloseY = PriceToY(_prices[^1].Close);
        drawingContext.DrawLine(
            LastPricePen,
            new Point(plotLeft, lastCloseY),
            new Point(plotRight, lastCloseY));

        // Date labels.
        var labelIndices = new[]
        {
            0,
            _prices.Count / 3,
            (_prices.Count * 2) / 3,
            _prices.Count - 1
        }.Distinct();

        foreach (var index in labelIndices)
        {
            var label = CreateLabel(
                _prices[index].Date.ToString("dd MMM", CultureInfo.InvariantCulture));
            var centerX = plotLeft + ((index + 0.5) * slotWidth);
            var x = Math.Clamp(
                centerX - (label.Width / 2),
                plotLeft,
                Math.Max(plotLeft, plotRight - label.Width));

            drawingContext.DrawText(label, new Point(x, plotBottom + 4));
        }
    }

    private void DrawEmptyMessage(DrawingContext drawingContext, double width, double height)
    {
        var text = CreateLabel(_emptyMessage, 12);
        text.TextAlignment = TextAlignment.Center;
        text.MaxTextWidth = Math.Max(40, width - 24);
        drawingContext.DrawText(
            text,
            new Point(12, Math.Max(0, (height - text.Height) / 2)));
    }

    private FormattedText CreateLabel(string text, double fontSize = 10)
    {
        return new FormattedText(
            text,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            LabelTypeface,
            fontSize,
            AxisTextBrush,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);
    }

    private static Brush CreateBrush(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

    private static Pen CreatePen(Brush brush, double thickness)
    {
        var pen = new Pen(brush, thickness);
        pen.Freeze();
        return pen;
    }

    private static Pen CreateDashedPen(Brush brush, double thickness)
    {
        var pen = new Pen(brush, thickness)
        {
            DashStyle = new DashStyle(new[] { 4.0, 4.0 }, 0)
        };
        pen.Freeze();
        return pen;
    }
}
