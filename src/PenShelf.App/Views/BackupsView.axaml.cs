using Avalonia;
using Avalonia.Controls;
using PenShelf.App.ViewModels;

namespace PenShelf.App.Views;

public partial class BackupsView : UserControl
{
    public BackupsView()
    {
        InitializeComponent();
        Rows.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsPointerOverProperty) SetListInUse(Rows.IsPointerOver);
        };
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        SetListInUse(false);
    }

    private void SetListInUse(bool value)
    {
        if (DataContext is BackupsViewModel backups) backups.IsListInUse = value;
    }
}
