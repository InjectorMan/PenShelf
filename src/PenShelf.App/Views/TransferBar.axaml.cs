using Avalonia.Controls;
using PenShelf.App.ViewModels;

namespace PenShelf.App.Views;

public partial class TransferBar : UserControl
{
    public TransferBar()
    {
        InitializeComponent();
        // Not the message about what failed: that one stays anyway.
        Result.PropertyChanged += (_, e) =>
        {
            if ((e.Property == IsKeyboardFocusWithinProperty || e.Property == IsPointerOverProperty) && DataContext is TransferBarViewModel transfers)
                transfers.IsResultInUse = Result.IsKeyboardFocusWithin || Result.IsPointerOver;
        };
    }

    /// <summary>
    /// What can be seen of it, without the room for the shadows; that at the bottom reaches out of the window a bit.
    /// </summary>
    public double VisibleHeight => IsVisible ? Bounds.Height - Frame.Margin.Top + Margin.Bottom : 0;
}
