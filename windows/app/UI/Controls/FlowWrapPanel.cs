using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace StreamHub.Windows.UI.Controls;

/// <summary>
/// Lightweight horizontal wrap panel for genre pills, technical spec chips, and tag rows inside ItemsControl.
/// </summary>
public sealed class FlowWrapPanel : Panel
{
    public static readonly DependencyProperty HorizontalSpacingProperty = DependencyProperty.Register(
        nameof(HorizontalSpacing), typeof(double), typeof(FlowWrapPanel),
        new PropertyMetadata(6.0, (d, _) => ((FlowWrapPanel)d).InvalidateMeasure()));

    public static readonly DependencyProperty VerticalSpacingProperty = DependencyProperty.Register(
        nameof(VerticalSpacing), typeof(double), typeof(FlowWrapPanel),
        new PropertyMetadata(6.0, (d, _) => ((FlowWrapPanel)d).InvalidateMeasure()));

    public double HorizontalSpacing
    {
        get => (double)GetValue(HorizontalSpacingProperty);
        set => SetValue(HorizontalSpacingProperty, value);
    }

    public double VerticalSpacing
    {
        get => (double)GetValue(VerticalSpacingProperty);
        set => SetValue(VerticalSpacingProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double maxWidth = double.IsInfinity(availableSize.Width) || availableSize.Width <= 0 ? 1200 : availableSize.Width;
        double lineWidth = 0;
        double lineHeight = 0;
        double totalHeight = 0;
        double maxLineWidth = 0;
        double hSpace = HorizontalSpacing;
        double vSpace = VerticalSpacing;

        foreach (var child in Children)
        {
            child.Measure(new Size(maxWidth, double.PositiveInfinity));
            var desired = child.DesiredSize;
            if (lineWidth > 0 && lineWidth + hSpace + desired.Width > maxWidth)
            {
                totalHeight += lineHeight + vSpace;
                maxLineWidth = Math.Max(maxLineWidth, lineWidth);
                lineWidth = desired.Width;
                lineHeight = desired.Height;
            }
            else
            {
                lineWidth = lineWidth > 0 ? lineWidth + hSpace + desired.Width : desired.Width;
                lineHeight = Math.Max(lineHeight, desired.Height);
            }
        }

        totalHeight += lineHeight;
        maxLineWidth = Math.Max(maxLineWidth, lineWidth);
        return new Size(Math.Min(maxWidth, maxLineWidth), totalHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double maxWidth = Math.Max(1, finalSize.Width);
        double x = 0;
        double y = 0;
        double lineHeight = 0;
        double hSpace = HorizontalSpacing;
        double vSpace = VerticalSpacing;

        foreach (var child in Children)
        {
            var desired = child.DesiredSize;
            if (x > 0 && x + desired.Width > maxWidth)
            {
                x = 0;
                y += lineHeight + vSpace;
                lineHeight = 0;
            }

            child.Arrange(new Rect(x, y, desired.Width, desired.Height));
            x += desired.Width + hSpace;
            lineHeight = Math.Max(lineHeight, desired.Height);
        }

        return new Size(finalSize.Width, Math.Max(finalSize.Height, y + lineHeight));
    }
}
