using Avalonia.Controls;

namespace PenShelf.App.Views;

public partial class CatalogPanel : UserControl
{
    public CatalogPanel() => InitializeComponent();

    public TextBox Search => SearchBox;
}
