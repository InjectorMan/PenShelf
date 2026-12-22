using System.Collections.Specialized;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;

namespace PenShelf.App.Views;

/// <summary>
/// Lays the cards of the library out in columns of the same width that fill the whole row: as many columns as fit
/// with at least <see cref="MinItemWidth"/>. The cards of one row share the height of the tallest one, so their
/// buttons line up. The arrow keys move between the cards the way they are seen. When a card is removed or added, the
/// others slide to their new places.
/// </summary>
public sealed class CardPanel : Panel, INavigableContainer
{
    public static readonly StyledProperty<double> MinItemWidthProperty =
        AvaloniaProperty.Register<CardPanel, double>(nameof(MinItemWidth), 156);

    public static readonly StyledProperty<double> ColumnSpacingProperty =
        AvaloniaProperty.Register<CardPanel, double>(nameof(ColumnSpacing), 4);

    public static readonly StyledProperty<double> RowSpacingProperty =
        AvaloniaProperty.Register<CardPanel, double>(nameof(RowSpacing), 8);

    static CardPanel() => AffectsMeasure<CardPanel>(MinItemWidthProperty, ColumnSpacingProperty, RowSpacingProperty);

    public double MinItemWidth
    {
        get => GetValue(MinItemWidthProperty);
        set => SetValue(MinItemWidthProperty, value);
    }

    public double ColumnSpacing
    {
        get => GetValue(ColumnSpacingProperty);
        set => SetValue(ColumnSpacingProperty, value);
    }

    public double RowSpacing
    {
        get => GetValue(RowSpacingProperty);
        set => SetValue(RowSpacingProperty, value);
    }

    /// <summary>Where the card was in the last layout.</summary>
    private static readonly AttachedProperty<Point?> PlaceProperty =
        AvaloniaProperty.RegisterAttached<CardPanel, Control, Point?>("Place");

    private static readonly TimeSpan SlideTime = TimeSpan.FromMilliseconds(260);

    private bool _slide;
    private Rect _view;

    public CardPanel()
    {
        // One card more or less, as opposed to a new list, which comes as a reset or all at once.
        Children.CollectionChanged += (_, e) =>
        {
            if (e.Action is NotifyCollectionChangedAction.Remove or NotifyCollectionChangedAction.Add
                && (e.OldItems?.Count ?? 0) + (e.NewItems?.Count ?? 0) == 1)
                _slide = true;
        };
        EffectiveViewportChanged += (_, e) => _view = e.EffectiveViewport;
    }

    /// <summary>Starts the card at its old place and lets it move to the new one, if either can be seen.</summary>
    private void Slide(Control card, Point from, Rect to)
    {
        var delta = from - to.Position;
        if (Math.Abs(delta.X) + Math.Abs(delta.Y) < 1) return;
        if (!_view.Intersects(to) && !_view.Intersects(new Rect(from, to.Size))) return;
        _ = new Animation
        {
            Duration = SlideTime,
            Easing = new CubicEaseOut(),
            Children =
            {
                Frame(0, delta.X, delta.Y),
                Frame(1, 0, 0),
            },
        }.RunAsync(card);

        static KeyFrame Frame(double cue, double x, double y) => new()
        {
            Cue = new Cue(cue),
            Setters = { new Setter(TranslateTransform.XProperty, x), new Setter(TranslateTransform.YProperty, y) },
        };
    }

    /// <summary>Number of columns of the last layout.</summary>
    public int Columns { get; private set; } = 1;

    private double ItemWidth(double width) => Math.Max(0, (width - ColumnSpacing * (Columns - 1)) / Columns);

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? MinItemWidth * 4 + ColumnSpacing * 3 : availableSize.Width;
        Columns = Math.Max(1, (int)((width + ColumnSpacing) / (MinItemWidth + ColumnSpacing)));
        var item = new Size(ItemWidth(width), double.PositiveInfinity);
        double height = 0, row = 0;
        for (var i = 0; i < Children.Count; i++)
        {
            if (i > 0 && i % Columns == 0)
            {
                height += row + RowSpacing;
                row = 0;
            }
            Children[i].Measure(item);
            row = Math.Max(row, Children[i].DesiredSize.Height);
        }
        return new Size(width, height + row);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var width = ItemWidth(finalSize.Width);
        var slide = _slide;
        _slide = false;
        double y = 0;
        for (var start = 0; start < Children.Count; start += Columns)
        {
            var end = Math.Min(start + Columns, Children.Count);
            double row = 0;
            for (var i = start; i < end; i++) row = Math.Max(row, Children[i].DesiredSize.Height);
            for (var i = start; i < end; i++)
            {
                var place = new Rect((i - start) * (width + ColumnSpacing), y, width, row);
                Children[i].Arrange(place);
                if (slide && Children[i].GetValue(PlaceProperty) is { } before) Slide(Children[i], before, place);
                Children[i].SetValue(PlaceProperty, place.Position);
            }
            y += row + RowSpacing;
        }
        return finalSize;
    }

    IInputElement? INavigableContainer.GetControl(NavigationDirection direction, IInputElement? from, bool wrap)
    {
        if (Children.Count == 0) return null;
        var index = from is Control control ? Children.IndexOf(control) : -1;
        var last = Children.Count - 1;
        var target = direction switch
        {
            NavigationDirection.First => 0,
            NavigationDirection.Last => last,
            NavigationDirection.Left or NavigationDirection.Previous => index - 1,
            NavigationDirection.Right or NavigationDirection.Next => index + 1,
            NavigationDirection.Up => index - Columns,
            // From the last full row down into a shorter one: its last card rather than nothing.
            NavigationDirection.Down => index + Columns > last && index / Columns < last / Columns ? last : index + Columns,
            _ => -1,
        };
        return target >= 0 && target <= last ? Children[target] : null;
    }
}

/// <summary>As tall as it is wide; holds a book cover.</summary>
public sealed class Square : Decorator
{
    protected override Size MeasureOverride(Size availableSize)
    {
        var side = double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width;
        Child?.Measure(new Size(side, side));
        return new Size(side, side);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Child?.Arrange(new Rect(finalSize));
        return finalSize;
    }
}
