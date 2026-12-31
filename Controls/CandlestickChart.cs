using System;
using System.Windows;
using System.Windows.Input;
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
    private Point? _hoverPoint;
    private int _offsetFromLatest;
    private int _lastRenderedOffset;
    private double _slotWidth = ChartPainter.DefaultSlotWidth;
    private double _verticalZoom = 1.0;
    private bool _isDragging;
    private Point _dragStartPoint;
    private int _dragStartOffset;
    private double? _sharedLastPrice;
    private double? _sharedPreviousClose;
    private double _lastRenderedWidth;
    private double _lastRenderedHeight;

    public ChartRenderData? Data => _data;

    public ChartPaneSnapshot? CaptureSnapshot()
    {
        if (_data is null) return null;

        var width = ActualWidth > 0
            ? ActualWidth
            : _lastRenderedWidth > 0 ? _lastRenderedWidth : 440;
        var height = ActualHeight > 0
            ? ActualHeight
            : _lastRenderedHeight > 0 ? _lastRenderedHeight : 700;
        var visibleBars = ChartPainter.GetWindow(
            _data.Bars.Count,
            ChartPainter.PlotWidth(width),
            _offsetFromLatest,
            _slotWidth).Visible;

        return new ChartPaneSnapshot(
            _data,
            _offsetFromLatest,
            visibleBars,
            _verticalZoom,
            _stableRange,
            _sharedLastPrice,
            _sharedPreviousClose,
            width,
            height);
    }

    internal double? SharedLastPrice => _sharedLastPrice;

    public void SetSharedPrice(double? price, double? previousClose)
    {
        if (Nullable.Equals(_sharedLastPrice, price) && Nullable.Equals(_sharedPreviousClose, previousClose)) return;
        _sharedLastPrice = price;
        _sharedPreviousClose = previousClose;
        InvalidateVisual();
    }

    public int OffsetFromLatest => _offsetFromLatest;

    public bool IsAtLatest => _offsetFromLatest == 0;

    public bool IsViewModified =>
        _offsetFromLatest != 0
        || Math.Abs(_slotWidth - ChartPainter.DefaultSlotWidth) > 1e-9
        || Math.Abs(_verticalZoom - 1.0) > 1e-9;

    public event EventHandler? ViewportChanged;

    public void ResetView()
    {
        if (!_isDragging && !IsMouseCaptured && !IsViewModified) return;

        _offsetFromLatest = 0;
        _slotWidth = ChartPainter.DefaultSlotWidth;
        _verticalZoom = 1.0;
        _stableRange = null;
        EndDrag();
        Cursor = null;
        InvalidateVisual();
        ViewportChanged?.Invoke(this, EventArgs.Empty);
    }

    private void EndDrag()
    {
        _isDragging = false;
        if (IsMouseCaptured)
        {
            ReleaseMouseCapture();
        }
    }

    public void SetData(ChartRenderData? data)
    {
        var key = data is null
            ? null
            : data.Series.Symbol + "\u001F" + data.Series.Timeframe;
        if (!string.Equals(key, _scaleKey, StringComparison.Ordinal))
        {
            _scaleKey = key;
            _stableRange = null;
            EndDrag();
            Cursor = null;
            var wasModified = IsViewModified;
            _offsetFromLatest = 0;
            _slotWidth = ChartPainter.DefaultSlotWidth;
            _verticalZoom = 1.0;
            if (wasModified)
            {
                ViewportChanged?.Invoke(this, EventArgs.Empty);
            }
        }
        else if (data is not null && ActualWidth > 0)
        {
            var clamped = ChartPainter.GetWindow(
                data.Bars.Count,
                ChartPainter.PlotWidth(ActualWidth),
                _offsetFromLatest,
                _slotWidth).Offset;
            if (clamped != _offsetFromLatest)
            {
                _offsetFromLatest = clamped;
                ViewportChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        if (data is null)
        {
            _hoverPoint = null;
        }

        _data = data;
        InvalidateVisual();
    }

    public void Clear()
    {
        SetData(null);
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        if (_data is null) return;

        var clamped = ChartPainter.GetWindow(
            _data.Bars.Count,
            ChartPainter.PlotWidth(ActualWidth),
            _offsetFromLatest,
            _slotWidth).Offset;
        if (clamped != _offsetFromLatest)
        {
            _offsetFromLatest = clamped;
            ViewportChanged?.Invoke(this, EventArgs.Empty);
        }

        _stableRange = null;
        InvalidateVisual();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if (_data is null || _data.Bars.Count < 2 || _isDragging) return;

        var target = ChartPainter.HitTestZoomTarget(
            new Rect(0, 0, ActualWidth, ActualHeight),
            e.GetPosition(this));
        var changed = false;
        switch (target)
        {
            case ChartPainter.ChartZoomTarget.TimeAxis:
                var slot = ChartPainter.ZoomSlotWidth(_slotWidth, e.Delta);
                if (slot != _slotWidth)
                {
                    _slotWidth = slot;
                    changed = true;
                }
                break;
            case ChartPainter.ChartZoomTarget.ValueAxis:
                var zoom = ChartPainter.ZoomVertical(_verticalZoom, e.Delta);
                if (zoom != _verticalZoom)
                {
                    _verticalZoom = zoom;
                    changed = true;
                }
                break;
            default:
                return;
        }

        if (!changed) return;

        _offsetFromLatest = ChartPainter.GetWindow(
            _data.Bars.Count,
            ChartPainter.PlotWidth(ActualWidth),
            _offsetFromLatest,
            _slotWidth).Offset;
        _stableRange = null;
        ViewportChanged?.Invoke(this, EventArgs.Empty);
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        var width = ActualWidth;
        var height = ActualHeight;
        if (width > 0) _lastRenderedWidth = width;
        if (height > 0) _lastRenderedHeight = height;

        if (width < 20 || height < 20) return;

        var bounds = new Rect(0, 0, width, height);

        if (_lastRenderedOffset != _offsetFromLatest)
        {
            _stableRange = null;
            _lastRenderedOffset = _offsetFromLatest;
        }

        // Keep the vertical scale sticky across refreshes/live ticks so small price
        // changes do not make the whole chart nudge. Only widen it when new data
        // would otherwise fall outside the plotted range, or when the series changes.
        if (_data is not null && ChartPainter.TryComputePriceRange(_data, bounds, out var range, _offsetFromLatest, _slotWidth, _sharedLastPrice))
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

        ChartPainter.Draw(
            drawingContext,
            _data,
            bounds,
            _stableRange,
            _hoverPoint,
            _offsetFromLatest,
            _slotWidth,
            _verticalZoom,
            showEmptyMessage: false,
            lastPriceOverride: _sharedLastPrice,
            previousCloseOverride: _sharedPreviousClose);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (_data is null || _data.Bars.Count < 2) return;

        var point = e.GetPosition(this);
        var plot = ChartPainter.GetPlotBounds(new Rect(0, 0, ActualWidth, ActualHeight));
        if (!plot.Contains(point)) return;

        _dragStartPoint = point;
        _dragStartOffset = _offsetFromLatest;
        if (!CaptureMouse()) return;

        _isDragging = true;
        _hoverPoint = null;
        Cursor = Cursors.SizeWE;
        e.Handled = true;
        InvalidateVisual();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_data is null || _data.Bars.Count < 2) return;

        var point = e.GetPosition(this);
        if (_isDragging)
        {
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                _isDragging = false;
                if (IsMouseCaptured)
                {
                    ReleaseMouseCapture();
                }

                Cursor = null;
            }
            else
            {
                var window = ChartPainter.GetWindow(
                    _data.Bars.Count,
                    ChartPainter.PlotWidth(ActualWidth),
                    _offsetFromLatest,
                    _slotWidth);
                var next = ChartPainter.OffsetAfterDrag(
                    _dragStartOffset,
                    point.X - _dragStartPoint.X,
                    window.Slot,
                    window.MaxOffset);
                if (next != _offsetFromLatest)
                {
                    _offsetFromLatest = next;
                    _stableRange = null;
                    ViewportChanged?.Invoke(this, EventArgs.Empty);
                    InvalidateVisual();
                }

                return;
            }
        }

        if (!_isDragging && _hoverPoint != point)
        {
            _hoverPoint = point;
            InvalidateVisual();
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!_isDragging) return;

        _isDragging = false;
        ReleaseMouseCapture();
        Cursor = null;
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _isDragging = false;
        Cursor = null;
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (!_isDragging && _hoverPoint is not null)
        {
            _hoverPoint = null;
            InvalidateVisual();
        }
    }

    protected override HitTestResult? HitTestCore(PointHitTestParameters hitTestParameters)
    {
        var point = hitTestParameters.HitPoint;
        return point.X >= 0 && point.X <= ActualWidth && point.Y >= 0 && point.Y <= ActualHeight
            ? new PointHitTestResult(this, point)
            : null;
    }
}
