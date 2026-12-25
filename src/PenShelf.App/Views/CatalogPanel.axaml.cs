using Avalonia;
using Avalonia.Controls;

namespace PenShelf.App.Views;

public partial class CatalogPanel : UserControl
{
    public CatalogPanel()
    {
        InitializeComponent();
        Cards.PropertyChanged += (_, e) =>
        {
            if (e.Property == BoundsProperty && e is AvaloniaPropertyChangedEventArgs<Rect> moved) StayInPlace(moved.NewValue.Value.Y - moved.OldValue.Value.Y);
        };
    }

    /// <summary>
    /// What is above the cards comes and goes, e.g. the notice about newer versions when the last update ends. When it is scrolled
    /// away, the cards must not move because of that: the mouse may be just over a button of one.
    /// </summary>
    private void StayInPlace(double shift)
    {
        if (CardsScroller.Offset.Y > 0) CardsScroller.Offset = new Vector(CardsScroller.Offset.X, Math.Max(0, CardsScroller.Offset.Y + shift));
    }

    public TextBox Search => SearchBox;
}
