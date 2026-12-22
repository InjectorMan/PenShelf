using Avalonia.Controls;
using Avalonia.Input;
using PenShelf.App.ViewModels;

namespace PenShelf.App.Views;

public partial class SoundDetailView : UserControl
{
    public SoundDetailView() => InitializeComponent();

    /// <summary>Delete, ⌘⌫. Not a key binding, which would take the key away from the text box with the name.</summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var deletes = e is { Key: Key.Delete, KeyModifiers: KeyModifiers.None } or { Key: Key.Back, KeyModifiers: KeyModifiers.Meta };
        if (e.Handled || !deletes || e.Source is TextBox || DataContext is not SoundDetailViewModel sound) return;
        e.Handled = true;
        sound.DeleteCommand.Execute(null);
    }
}
