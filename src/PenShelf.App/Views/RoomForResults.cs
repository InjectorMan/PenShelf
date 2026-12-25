using Avalonia;
using Avalonia.Controls;

namespace PenShelf.App.Views;

/// <summary>
/// Holds the open panel, usually in the middle of the window. The results of transfers are shown at the bottom of it, over the
/// panel (<see cref="TransferBar"/>). When they would cover the panel with its buttons, because the window is small or the zoom
/// large (WCAG 1.4.4), the panel gets only the room above them.
/// </summary>
public sealed class RoomForResults : Decorator
{
    /// <summary>Between the panel and the results.</summary>
    private const double Gap = 8;
    /// <summary>With less than that a panel is of no use.</summary>
    private const double SmallestPanel = 230;

    public static readonly StyledProperty<double> ResultsHeightProperty =
        AvaloniaProperty.Register<RoomForResults, double>(nameof(ResultsHeight));

    public static readonly StyledProperty<double> PanelMarginProperty =
        AvaloniaProperty.Register<RoomForResults, double>(nameof(PanelMargin), 24);

    private bool _isCovered;

    static RoomForResults() => AffectsMeasure<RoomForResults>(ResultsHeightProperty, PanelMarginProperty);

    /// <summary>How much of the window from its bottom edge the results take; 0 when there is nothing to make room for.</summary>
    public double ResultsHeight
    {
        get => GetValue(ResultsHeightProperty);
        set => SetValue(ResultsHeightProperty, value);
    }

    /// <summary>The empty margin around the panels, see Border.dialog in MainWindow.axaml.</summary>
    public double PanelMargin
    {
        get => GetValue(PanelMarginProperty);
        set => SetValue(PanelMarginProperty, value);
    }

    /// <summary>A panel and results of that height can be shown at the same time.</summary>
    public bool IsEnough(double windowHeight, double resultsHeight) => windowHeight - resultsHeight - Gap - PanelMargin >= SmallestPanel;

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Child is not { } child) return default;
        child.Measure(availableSize);
        // In the middle there is the same room below the panel as above it.
        _isCovered = ResultsHeight > 0 && child.DesiredSize.Height - 2 * PanelMargin > availableSize.Height - 2 * (ResultsHeight + Gap);
        if (_isCovered) child.Measure(Above(availableSize));
        return child.DesiredSize;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Child?.Arrange(new Rect(_isCovered ? Above(finalSize) : finalSize));
        return finalSize;
    }

    private Size Above(Size size) => size.WithHeight(Math.Max(0, size.Height - ResultsHeight - Gap + PanelMargin));
}
