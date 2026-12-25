using Avalonia;
using Avalonia.Controls;
using PenShelf.App.ViewModels;

namespace PenShelf.App.Views;

public partial class TransferBar : UserControl
{
    public TransferBar() => InitializeComponent();

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if ((change.Property == IsKeyboardFocusWithinProperty || change.Property == IsPointerOverProperty)
            && DataContext is TransferBarViewModel transfers)
            transfers.IsResultInUse = IsKeyboardFocusWithin || IsPointerOver;
    }
}
