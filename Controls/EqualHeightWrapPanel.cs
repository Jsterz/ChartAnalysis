using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;

namespace ChartAnalysis.Controls;

/// <summary>
/// Horizontal wrapping panel that gives every child on the same row the height of the
/// tallest child in that row. Children should stretch vertically so their visual bounds
/// fill the row height; widths still follow each child's desired size.
/// </summary>
public sealed class EqualHeightWrapPanel : Panel
{
    private const double Epsilon = 0.01;

    protected override Size MeasureOverride(Size availableSize)
    {
        var maxLineWidth = availableSize.Width;
        var availableHeight = availableSize.Height;

        var lineUsedWidth = 0.0;
        var lineHeight = 0.0;
        var widestLine = 0.0;
        var totalHeight = 0.0;
        var hasItems = false;

        foreach (UIElement child in InternalChildren)
        {
            if (child.Visibility == Visibility.Collapsed) continue;

            child.Measure(new Size(maxLineWidth, availableHeight));
            var desired = child.DesiredSize;
            hasItems = true;

            if (lineUsedWidth > 0 && lineUsedWidth + desired.Width > maxLineWidth + Epsilon)
            {
                widestLine = Math.Max(widestLine, lineUsedWidth);
                totalHeight += lineHeight;
                lineUsedWidth = 0;
                lineHeight = 0;
            }

            lineUsedWidth += desired.Width;
            lineHeight = Math.Max(lineHeight, desired.Height);
        }

        if (hasItems)
        {
            widestLine = Math.Max(widestLine, lineUsedWidth);
            totalHeight += lineHeight;
        }

        return new Size(widestLine, totalHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var rows = BuildRows(finalSize.Width);
        var y = 0.0;

        foreach (var row in rows)
        {
            var x = 0.0;
            foreach (var child in row.Children)
            {
                var desired = child.DesiredSize;
                child.Arrange(new Rect(x, y, desired.Width, row.Height));
                x += desired.Width;
            }

            y += row.Height;
        }

        return finalSize;
    }

    private List<Row> BuildRows(double rowWidth)
    {
        var rows = new List<Row>();
        Row? current = null;

        foreach (UIElement child in InternalChildren)
        {
            if (child.Visibility == Visibility.Collapsed) continue;

            var desired = child.DesiredSize;
            if (current is null || (current.Width > 0 && current.Width + desired.Width > rowWidth + Epsilon))
            {
                current = new Row();
                rows.Add(current);
            }

            current.Children.Add(child);
            current.Width += desired.Width;
            current.Height = Math.Max(current.Height, desired.Height);
        }

        return rows;
    }

    private sealed class Row
    {
        public List<UIElement> Children { get; } = new();
        public double Width { get; set; }
        public double Height { get; set; }
    }
}
