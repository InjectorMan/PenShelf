using Avalonia;
using Avalonia.Controls;

namespace PenShelf.App.Views;

/// <summary>
/// Puts its children above each other at the bottom. When there is no room for all of them, the upper ones are cut off: the last
/// one is the most important.
/// </summary>
public sealed class BottomStack : Panel
{
    public static readonly StyledProperty<double> SpacingProperty =
        AvaloniaProperty.Register<BottomStack, double>(nameof(Spacing));

    static BottomStack() => AffectsMeasure<BottomStack>(SpacingProperty);

    public double Spacing
    {
        get => GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var size = new Size();
        foreach (var child in Children)
        {
            if (!child.IsVisible) continue;
            child.Measure(availableSize.WithHeight(double.PositiveInfinity));
            var spacing = size.Height > 0 ? Spacing : 0;
            size = new Size(Math.Max(size.Width, child.DesiredSize.Width), size.Height + spacing + child.DesiredSize.Height);
        }
        return size;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var bottom = finalSize.Height;
        foreach (var child in Children.Reverse())
        {
            if (!child.IsVisible) continue;
            child.Arrange(new Rect(0, bottom - child.DesiredSize.Height, finalSize.Width, child.DesiredSize.Height));
            bottom -= child.DesiredSize.Height + Spacing;
        }
        return finalSize;
    }
}
