using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PenShelf.App.ViewModels;

namespace PenShelf.App.Views;

public partial class BackupsView : UserControl
{
    public BackupsView()
    {
        InitializeComponent();
        // The mouse does not leave the list when it crosses a tooltip, nor when it moves a little during a click.
        _left.Tick += (_, _) => SetListInUse(false);
        Rows.PropertyChanged += (_, e) =>
        {
            if (e.Property != IsPointerOverProperty) return;
            if (Rows.IsPointerOver) SetListInUse(true);
            else _left.Start();
        };
        // The scroll viewer of the list takes these keys also when all of the list is in the one around it.
        Rows.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key is Key.PageUp or Key.PageDown) e.Handled = ScrollKeys.Scroll(this, e);
        }, RoutingStrategies.Tunnel);
    }

    private readonly DispatcherTimer _left = new() { Interval = TimeSpan.FromSeconds(1) };

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        SetListInUse(false);
    }

    private void SetListInUse(bool value)
    {
        _left.Stop();
        if (DataContext is BackupsViewModel backups) backups.IsListInUse = value;
    }
}
