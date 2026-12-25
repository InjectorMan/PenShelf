using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace PenShelf.App.Views;

/// <summary>
/// The arrow keys, Page Up, Page Down, Home and End scroll a panel or a question that does not fit into the window. In many of them
/// the text has nothing Tab could stop at, so without the mouse its end could not be read at 200 % (WCAG 2.1.1).
/// </summary>
public static class ScrollKeys
{
    /// <param name="layer">What is open now. Lists and text boxes in it take the keys they need before this is called.</param>
    /// <returns>False when there is nothing to scroll.</returns>
    public static bool Scroll(Control layer, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None) return false;
        var view = layer.GetVisualDescendants().OfType<ScrollViewer>()
            .FirstOrDefault(s => s.IsEffectivelyVisible && s.TemplatedParent is null && s.Extent.Height > s.Viewport.Height + 1);
        if (view is null) return false;
        switch (e.Key)
        {
            case Key.Up: view.LineUp(); break;
            case Key.Down: view.LineDown(); break;
            case Key.PageUp: view.PageUp(); break;
            case Key.PageDown: view.PageDown(); break;
            case Key.Home: view.ScrollToHome(); break;
            case Key.End: view.ScrollToEnd(); break;
            default: return false;
        }
        return true;
    }
}
