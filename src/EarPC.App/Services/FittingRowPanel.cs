using System.Windows;
using System.Windows.Controls;
using Size = System.Windows.Size;

namespace EarPC.App.Services;

/// <summary>A horizontal row that leaves out the last items that do not fit, instead of cutting them.</summary>
public sealed class FittingRowPanel : System.Windows.Controls.Panel
{
    protected override Size MeasureOverride(Size availableSize)
    {
        double width = 0;
        double height = 0;
        foreach (UIElement child in InternalChildren)
        {
            child.Measure(new Size(double.PositiveInfinity, availableSize.Height));
            width += child.DesiredSize.Width;
            height = Math.Max(height, child.DesiredSize.Height);
        }
        return new Size(Math.Min(width, availableSize.Width), height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double x = 0;
        bool fits = true;
        foreach (UIElement child in InternalChildren)
        {
            double width = child.DesiredSize.Width;
            fits = fits && x + width <= finalSize.Width + 0.5;
            // Collapsing here would start another layout pass, so items without room are moved away.
            child.Arrange(new Rect(fits ? x : -10000, 0, width, finalSize.Height));
            x += width;
        }
        return finalSize;
    }
}
