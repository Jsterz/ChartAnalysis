using System;
using System.Windows;
using System.Windows.Media;
using ChartAnalysis.Models;

namespace ChartAnalysis.Controls;

/// <summary>
/// Thin host element for <see cref="ChartPainter"/>: stores a
/// <see cref="ChartRenderData"/> snapshot and paints it inside its own bounds.
/// The caller paints the background; this control only draws foreground content.
/// </summary>
public sealed class CandlestickChart : FrameworkElement
{
    private ChartRenderData? _data;
    private string? _scaleKey;
    private ChartPainter.PriceRange? _stableRange;

    public ChartRenderData? Data => _data;

    public void SetData(ChartRenderData? data)
    {
        var key = data is null
            ? null
            : data.Series.Symbol + "\u001F" + data.Series.Timeframe;
        if (!string.Equals(key, _scaleKey, StringComparison.Ordinal))
        {
            _scaleKey = key;
            _stableRange = null;
        }

        _data = data;
        InvalidateVisual();
    }

    public void Clear()
    {
        SetData(null);
    }

    // No OnRenderSizeChanged override: WPF re-renders automatically when the
    // render size changes, so an explicit InvalidateVisual() there would just
    // schedule a second layout/render pass per resize.

    protected override void OnRender(DrawingContext drawingContext)
    {
        var width = ActualWidth;
        var height = ActualHeight;
        if (width < 20 || height < 20) return;

        var bounds = new Rect(0, 0, width, height);

        // Keep the vertical scale sticky across refreshes/live ticks so small price
        // changes do not make the whole chart nudge. Only widen it when new data
        // would otherwise fall outside the plotted range, or when the series changes.
        if (_data is not null && ChartPainter.TryComputePriceRange(_data, bounds, out var range))
        {
            if (_stableRange is null)
            {
                _stableRange = range;
            }
            else if (range.Min < _stableRange.Value.Min || range.Max > _stableRange.Value.Max)
            {
                _stableRange = new ChartPainter.PriceRange(
                    Math.Min(_stableRange.Value.Min, range.Min),
                    Math.Max(_stableRange.Value.Max, range.Max));
            }
        }

        ChartPainter.Draw(drawingContext, _data, bounds, _stableRange);
    }
}
