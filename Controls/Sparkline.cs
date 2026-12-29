using System.Windows;
using System.Windows.Media;

namespace ChartAnalysis.Controls;

/// <summary>
/// Tiny code-drawn sparkline for a heavyweight row's closing prices: a single
/// polyline inset from the control edges and normalized independently in X
/// (spread evenly by index) and Y (scaled to the value range). Non-finite
/// values are dropped before plotting, and fewer than two valid points renders
/// blank - no synthetic points, axes, or placeholder text.
/// </summary>
public sealed class Sparkline : FrameworkElement
{
    /// <summary>Margin kept between the polyline and the control edges.</summary>
    internal const double PlotInset = 2.0;

    private const double StrokeThickness = 1.5;

    /// <summary>Identifies the <see cref="Values"/> dependency property.</summary>
    public static readonly DependencyProperty ValuesProperty = DependencyProperty.Register(
        nameof(Values),
        typeof(IReadOnlyList<double>),
        typeof(Sparkline),
        new FrameworkPropertyMetadata(Array.Empty<double>(), OnRenderPropertyChanged));

    /// <summary>Identifies the <see cref="Stroke"/> dependency property.</summary>
    public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(
        nameof(Stroke),
        typeof(Brush),
        typeof(Sparkline),
        new FrameworkPropertyMetadata(null, OnRenderPropertyChanged));

    /// <summary>Identifies the <see cref="SlotCount"/> dependency property.</summary>
    public static readonly DependencyProperty SlotCountProperty = DependencyProperty.Register(
        nameof(SlotCount),
        typeof(int),
        typeof(Sparkline),
        new FrameworkPropertyMetadata(0, OnRenderPropertyChanged));

    /// <summary>Closing prices to plot, oldest first. Blank when fewer than two finite values exist.</summary>
    public IReadOnlyList<double> Values
    {
        get => (IReadOnlyList<double>)GetValue(ValuesProperty);
        set => SetValue(ValuesProperty, value);
    }

    /// <summary>Polyline color. Blank while null.</summary>
    public Brush Stroke
    {
        get => (Brush)GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    /// <summary>
    /// Total intraday session slots used as the horizontal timeline. Zero keeps the
    /// classic behavior of spreading the values across the full width; a positive
    /// value larger than the number of values leaves the remaining day blank so the
    /// line grows from left to right as bars arrive.
    /// </summary>
    public int SlotCount
    {
        get => (int)GetValue(SlotCountProperty);
        set => SetValue(SlotCountProperty, value);
    }

    // No OnRenderSizeChanged override: WPF re-renders automatically when the
    // render size changes (the old explicit InvalidateVisual() here would be
    // redundant, as in DailyPriceChart).

    protected override void OnRender(DrawingContext drawingContext)
    {
        var stroke = Stroke;
        if (stroke is null) return;

        var points = BuildPoints(Values, ActualWidth, ActualHeight, SlotCount);
        if (points.Count == 0) return;

        if (points.Count == 1)
        {
            var radius = StrokeThickness;
            drawingContext.DrawEllipse(stroke, null, points[0], radius, radius);
            return;
        }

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
        drawingContext.DrawGeometry(null, new Pen(stroke, StrokeThickness), geometry);
    }

    /// <summary>
    /// Pure normalization behind <see cref="OnRender"/> (exposed for tests):
    /// drops non-finite values, returns an empty list when fewer than two
    /// remain or the inset plot area is empty, and otherwise maps the values
    /// onto the inset rect - X spread evenly across the surviving points, Y
    /// scaled independently to the surviving values' range (a flat series sits
    /// on the midline).
    /// </summary>
    internal static IReadOnlyList<Point> BuildPoints(
        IReadOnlyList<double>? values,
        double width,
        double height,
        int slotCount = 0)
    {
        if (values is null || values.Count == 0) return Array.Empty<Point>();
        if (!double.IsFinite(width) || !double.IsFinite(height)) return Array.Empty<Point>();

        var left = PlotInset;
        var top = PlotInset;
        var plotWidth = width - (PlotInset * 2);
        var plotHeight = height - (PlotInset * 2);
        if (plotWidth <= 0 || plotHeight <= 0) return Array.Empty<Point>();

        // First pass: count the finite values and find their range without
        // allocating anything for the blanks.
        var count = 0;
        var min = double.MaxValue;
        var max = double.MinValue;
        foreach (var value in values)
        {
            if (!double.IsFinite(value)) continue;
            min = Math.Min(min, value);
            max = Math.Max(max, value);
            count++;
        }

        var midY = top + (plotHeight / 2);
        if (count == 0) return Array.Empty<Point>();
        if (count == 1)
        {
            // A single intraday print (just after the open) renders as a dot at
            // the start of the session. Classic sparklines still require two
            // points and stay blank with a lone value.
            return slotCount > 1
                ? new[] { new Point(left, midY) }
                : Array.Empty<Point>();
        }

        var points = new Point[count];
        var range = max - min;
        var span = slotCount > count ? slotCount - 1 : count - 1;
        var index = 0;
        foreach (var value in values)
        {
            if (!double.IsFinite(value)) continue;
            var x = left + (plotWidth * index / span);
            var y = range > 0
                ? top + plotHeight - ((value - min) / range * plotHeight)
                : midY;
            points[index] = new Point(x, y);
            index++;
        }

        return points;
    }

    private static void OnRenderPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        // Any Values/Stroke change requires a fresh render pass.
        ((Sparkline)d).InvalidateVisual();
    }
}
