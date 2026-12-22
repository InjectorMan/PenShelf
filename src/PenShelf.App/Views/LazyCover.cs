using Avalonia;
using Avalonia.Layout;
using PenShelf.App.ViewModels;

namespace PenShelf.App.Views;

/// <summary>
/// Tells the data context of a cover when it scrolls into view and out again. The library is not virtualized, and
/// decoding the covers of all books at once would take seconds and hundreds of MB.
/// </summary>
public static class LazyCover
{
    /// <summary>How far outside the visible part the covers are already loaded, so that scrolling shows them ready.</summary>
    private const double Margin = 500;

    public static readonly AttachedProperty<bool> IsEnabledProperty =
        AvaloniaProperty.RegisterAttached<Layoutable, bool>("IsEnabled", typeof(LazyCover));

    static LazyCover() =>
        IsEnabledProperty.Changed.AddClassHandler<Layoutable>((control, e) =>
        {
            if (e.NewValue is true) control.EffectiveViewportChanged += OnViewportChanged;
            else control.EffectiveViewportChanged -= OnViewportChanged;
        });

    public static bool GetIsEnabled(Layoutable control) => control.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(Layoutable control, bool value) => control.SetValue(IsEnabledProperty, value);

    private static void OnViewportChanged(object? sender, EffectiveViewportChangedEventArgs e)
    {
        if (sender is not Layoutable { DataContext: ILazyCover cover } control) return;
        var view = e.EffectiveViewport;
        // Empty while the page is hidden: keep what is loaded, the user is likely to come back.
        if (view.Width <= 0 || view.Height <= 0 || control.Bounds.Width <= 0) return;
        cover.ShowCover(view.Inflate(Margin).Intersects(new Rect(control.Bounds.Size)));
    }
}
