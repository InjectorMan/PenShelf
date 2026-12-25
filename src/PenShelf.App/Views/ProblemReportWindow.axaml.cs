using Avalonia.Controls;
using Avalonia.Input;

namespace PenShelf.App.Views;

public partial class ProblemReportWindow : Window
{
    public ProblemReportWindow() => InitializeComponent();

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled) e.Handled = ScrollKeys.Scroll(this, e);
    }
}
