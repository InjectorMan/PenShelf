using Avalonia;
using Avalonia.Controls;

namespace PenShelf.App.Views;

/// <summary>
/// Holds the open panel, usually in the middle of the window. The results of transfers are shown over the bottom of it
/// (<see cref="TransferBar"/>); when they would cover the panel with its buttons, because the window is small or the zoom
/// large (WCAG 1.4.4), the panel gets only the room above them.
/// </summary>
public sealed class RoomForResults : Decorator
{
    public static readonly StyledProperty<double> ResultsHeightProperty =
        AvaloniaProperty.Register<RoomForResults, double>(nameof(ResultsHeight));

    private bool _isCovered;

    static RoomForResults() => AffectsMeasure<RoomForResults>(ResultsHeightProperty);

    /// <summary>Height of what is shown at the bottom now; 0 when there is nothing.</summary>
    public double ResultsHeight
    {
        get => GetValue(ResultsHeightProperty);
        set => SetValue(ResultsHeightProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Child is not { } child) return default;
        child.Measure(availableSize);
        // In the middle there is the same room below the panel as above it.
        _isCovered = ResultsHeight > 0 && child.DesiredSize.Height > availableSize.Height - 2 * ResultsHeight;
        if (_isCovered) child.Measure(Above(availableSize));
        return child.DesiredSize;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Child?.Arrange(new Rect(_isCovered ? Above(finalSize) : finalSize));
        return finalSize;
    }

    private Size Above(Size size) => size.WithHeight(Math.Max(0, size.Height - ResultsHeight));
}
