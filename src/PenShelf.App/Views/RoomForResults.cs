using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace PenShelf.App.Views;

/// <summary>
/// Holds the open panel, usually in the middle of the window. Once it is there, its top edge does not move any more, whatever
/// happens: the mouse may be just over a button of it. The results of transfers are shown at the bottom of the window, over the
/// panel (<see cref="TransferBar"/>). When they would cover the panel with its buttons, because the window is small or the zoom
/// large (WCAG 1.4.4), it gets shorter.
/// </summary>
public sealed class RoomForResults : Decorator
{
    /// <summary>Between the panel and the results.</summary>
    private const double Gap = 8;
    /// <summary>What a panel that does not fit keeps of its margin.</summary>
    private const double SmallestMargin = 8;
    /// <summary>With less than that a panel is of no use.</summary>
    private const double SmallestPanel = 230;

    public static readonly StyledProperty<double> ResultsHeightProperty =
        AvaloniaProperty.Register<RoomForResults, double>(nameof(ResultsHeight));

    public static readonly StyledProperty<double> PanelMarginProperty =
        AvaloniaProperty.Register<RoomForResults, double>(nameof(PanelMargin), 24);

    /// <summary>Place of the panel including its margin.</summary>
    private double _top, _height;
    /// <summary>How high the panel wants to be, including its margin.</summary>
    private double _needed;
    private int _placings;
    private bool _isPlaced;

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

    /// <summary>There is another panel, or the window has another size.</summary>
    public void PlaceAgain()
    {
        _isPlaced = false;
        InvalidateMeasure();
        // A list needs more than one round to know its height.
        var placing = ++_placings;
        Dispatcher.UIThread.Post(() => _isPlaced = placing == _placings, DispatcherPriority.Background);
    }

    /// <summary>The open panel and results of that height can be shown at the same time.</summary>
    public bool IsEnough(double windowHeight, double resultsHeight) =>
        _isPlaced ? windowHeight - resultsHeight - Gap - PanelMargin - _top >= Math.Min(SmallestPanel, _needed - 2 * PanelMargin)
            : windowHeight - resultsHeight - Gap - PanelMargin >= SmallestPanel;

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Child is not { } child) return default;
        child.Measure(availableSize);
        var needed = child.DesiredSize.Height;
        // The bottom margin of the panel is empty, so the results may be over it.
        var bottom = ResultsHeight > 0 ? availableSize.Height - ResultsHeight - Gap + PanelMargin : availableSize.Height;
        // The text is higher in some systems and languages. Before anything is cut off, the panel takes the most of its margin as well.
        var margin = Math.Clamp(ResultsHeight > 0 ? needed - bottom : (needed - bottom) / 2, 0, Math.Max(0, PanelMargin - SmallestMargin));
        if (ResultsHeight <= 0) bottom += margin;
        if (!_isPlaced) _top = Math.Max(-margin, Math.Min((availableSize.Height - needed) / 2, bottom - needed));
        // It says more than before, e.g. what is wrong. That must be seen, so it takes also the room above it when there is not enough below.
        else if (needed > _needed + 1) _top = Math.Max(-margin, Math.Min(_top, bottom - needed));
        _needed = needed;
        _height = Math.Min(needed, Math.Max(0, bottom - _top));
        if (_height < needed) child.Measure(availableSize.WithHeight(_height));
        return child.DesiredSize;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Child?.Arrange(new Rect(0, _top, finalSize.Width, _height));
        return finalSize;
    }
}
