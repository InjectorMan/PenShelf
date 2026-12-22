using Avalonia.Controls;
using Avalonia.Interactivity;

namespace PenShelf.App.Views;

public partial class SoundEditorView : UserControl
{
    public SoundEditorView() => InitializeComponent();

    /// <summary>The name of the file is only a suggestion: typing replaces it.</summary>
    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        TitleBox.SelectAll();
    }
}
