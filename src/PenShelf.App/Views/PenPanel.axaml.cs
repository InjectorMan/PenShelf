using Avalonia.Controls;

namespace PenShelf.App.Views;

public partial class PenPanel : UserControl
{
    public PenPanel() => InitializeComponent();

    public TextBox Search => SearchBox;
}
