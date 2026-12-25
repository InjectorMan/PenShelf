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
}
