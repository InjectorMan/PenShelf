using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace PenShelf.App.Views;

/// <summary>
/// Has the status texts of its window read out by a screen reader, without moving the focus (WCAG 4.1.3). A reader learns
/// only about changes of what it already knows, so a text that is hidden until there is something to say would stay silent.
/// This one is in the window all the time, only nobody sees it.
/// </summary>
/// <remarks>The texts are told by the styles "live" and "error", which set <see cref="ModeProperty"/>.</remarks>
public sealed class Announcer : TextBlock
{
    /// <summary>The text is read out whenever it changes: politely when the reader is free, assertively at once.</summary>
    public static readonly AttachedProperty<AutomationLiveSetting> ModeProperty =
        AvaloniaProperty.RegisterAttached<Announcer, TextBlock, AutomationLiveSetting>("Mode");

    private static readonly AttachedProperty<Announcer?> OfWindowProperty =
        AvaloniaProperty.RegisterAttached<Announcer, TopLevel, Announcer?>("OfWindow");

    /// <summary>
    /// What comes together is said together, otherwise the last text would silence the others. After that time it is also
    /// clear what is shown: a text and its frame may come one after the other, and the next text may replace it at once.
    /// </summary>
    private static readonly TimeSpan Together = TimeSpan.FromMilliseconds(100);

    private readonly List<TextBlock> _changed = [];

    static Announcer()
    {
        TextProperty.Changed.AddClassHandler<TextBlock>((text, _) => OnChanged(text));
        ModeProperty.Changed.AddClassHandler<TextBlock>((text, _) => OnChanged(text));
    }

    public Announcer()
    {
        // Something without a size would not be on the screen for the reader either.
        Width = Height = 1;
        Foreground = Brushes.Transparent;
        IsHitTestVisible = false;
        HorizontalAlignment = HorizontalAlignment.Left;
        VerticalAlignment = VerticalAlignment.Bottom;
        AutomationProperties.SetLiveSetting(this, AutomationLiveSetting.Polite);
    }

    protected override Type StyleKeyOverride => typeof(TextBlock);

    public static AutomationLiveSetting GetMode(TextBlock text) => text.GetValue(ModeProperty);
    public static void SetMode(TextBlock text, AutomationLiveSetting value) => text.SetValue(ModeProperty, value);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        TopLevel.GetTopLevel(this)?.SetValue(OfWindowProperty, this);
    }

    private static void OnChanged(TextBlock text)
    {
        if (GetMode(text) == AutomationLiveSetting.Off || string.IsNullOrWhiteSpace(text.Text)) return;
        // A view that is being made gets its texts before it is put into the window.
        if (TopLevel.GetTopLevel(text) is { } window) window.GetValue(OfWindowProperty)?.Add(text);
        else Dispatcher.UIThread.Post(() => TopLevel.GetTopLevel(text)?.GetValue(OfWindowProperty)?.Add(text), DispatcherPriority.Loaded);
    }

    private void Add(TextBlock text)
    {
        if (_changed.Contains(text)) return;
        _changed.Add(text);
        if (_changed.Count == 1) DispatcherTimer.RunOnce(SayAll, Together);
    }

    private void SayAll()
    {
        var shown = _changed.Where(t => GetMode(t) != AutomationLiveSetting.Off && !string.IsNullOrWhiteSpace(t.Text)
            && t.IsEffectivelyVisible && t.IsAttachedToVisualTree()).ToList();
        _changed.Clear();
        if (shown.Count == 0) return;
        var isUrgent = shown.Any(t => GetMode(t) == AutomationLiveSetting.Assertive);
        AutomationProperties.SetLiveSetting(this, isUrgent ? AutomationLiveSetting.Assertive : AutomationLiveSetting.Polite);
        var text = string.Join('\n', shown.Select(t => t.Text).Distinct());
        // The same text again would not be a change.
        Text = text == Text ? text + '\u00A0' : text;
    }
}
