using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace PenShelf.App.Views;

/// <summary>
/// Keyboard support for the book lists, attached with <c>views:ListKeyboard.IsEnabled="True"</c>:
/// <list type="bullet">
/// <item>The context menu key and Shift+F10 open the menu of the focused row. The menu sits on the row content,
/// which never sees the request raised by the focused row container; Avalonia does not map Shift+F10 at all.</item>
/// <item>A row reached with Tab, or a control inside a row (a row button), selects the row, so the keys of the list
/// act on the row the user is on.</item>
/// <item>When the focus is lost with the list (the pen list hides while it reloads, e.g. after deleting the focused
/// row), it comes back to the row now at the same position once the list is shown again. The same when only the focused
/// row goes away.</item>
/// <item>A row reached with the keyboard whose title is cut short ("…") shows its tooltip with the full text,
/// which the mouse gets on hover; Esc or leaving the row hides it (WCAG 1.4.13).</item>
/// </list>
/// </summary>
public static class ListKeyboard
{
    public static readonly AttachedProperty<bool> IsEnabledProperty =
        AvaloniaProperty.RegisterAttached<ListBox, bool>("IsEnabled", typeof(ListKeyboard));

    /// <summary>Row index to return the focus to, set when the focus disappeared together with the list.</summary>
    private static readonly AttachedProperty<int?> PendingIndexProperty =
        AvaloniaProperty.RegisterAttached<ListBox, int?>("PendingIndex", typeof(ListKeyboard));

    /// <summary>Row that had the focus last; one that is gone cannot tell where it was.</summary>
    private static readonly AttachedProperty<int> LastIndexProperty =
        AvaloniaProperty.RegisterAttached<ListBox, int>("LastIndex", typeof(ListKeyboard));

    /// <summary>The row part whose tooltip is open because of the keyboard.</summary>
    private static readonly AttachedProperty<Control?> OpenTipProperty =
        AvaloniaProperty.RegisterAttached<ListBox, Control?>("OpenTip", typeof(ListKeyboard));

    static ListKeyboard() =>
        IsEnabledProperty.Changed.AddClassHandler<ListBox>((list, e) =>
        {
            if (e.NewValue is true)
            {
                list.ContextRequested += OnContextRequested;
                list.KeyDown += OnKeyDown;
                // Also when handled: Avalonia's tooltip service marks Esc handled before any element sees it.
                list.AddHandler(InputElement.KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
                list.GotFocus += OnGotFocus;
                list.PropertyChanged += OnListPropertyChanged;
            }
            else
            {
                list.ContextRequested -= OnContextRequested;
                list.KeyDown -= OnKeyDown;
                list.RemoveHandler(InputElement.KeyDownEvent, OnPreviewKeyDown);
                list.GotFocus -= OnGotFocus;
                list.PropertyChanged -= OnListPropertyChanged;
            }
        });

    public static bool GetIsEnabled(ListBox list) => list.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(ListBox list, bool value) => list.SetValue(IsEnabledProperty, value);

    private static void OnContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        // A right click is raised on the row content and handled there; only the keyboard request reaches this.
        if (!e.Handled && e.Source is ListBoxItem row) e.Handled = OpenMenu(row);
    }

    /// <summary>Esc hides an open full-title tooltip before the list or the window (closing a dialog) see it.</summary>
    private static void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None && sender is ListBox list
            && list.GetValue(OpenTipProperty) is not null)
        {
            CloseTip(list);
            e.Handled = true;
        }
    }

    private static void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (!e.Handled && e.Key == Key.F10 && e.KeyModifiers == KeyModifiers.Shift && e.Source is ListBoxItem row)
            e.Handled = OpenMenu(row);
    }

    private static void OnGotFocus(object? sender, FocusChangedEventArgs e)
    {
        if (sender is not ListBox list) return;
        CloseTip(list);
        if ((e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) is { } its && list.IndexFromContainer(its) is var place and >= 0)
            list.SetValue(LastIndexProperty, place);
        if (e.Source is ListBoxItem focusedRow)
        {
            if (e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional)
            {
                // Tab into the list focuses a row without selecting it; the keys of the list act on the selection.
                if (list.IndexFromContainer(focusedRow) is var rowIndex and >= 0 && list.SelectedIndex != rowIndex)
                    list.SelectedIndex = rowIndex;
                OpenTip(list, focusedRow);
            }
            return;
        }

        if (e.Source is Visual source && source.FindAncestorOfType<ListBoxItem>() is { } row
            && list.IndexFromContainer(row) is var index and >= 0)
            list.SelectedIndex = index;
    }

    /// <summary>Opens the tooltip of the row part that holds a trimmed text, if any.</summary>
    private static void OpenTip(ListBox list, ListBoxItem row)
    {
        var trimmed = row.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(IsTrimmed);
        var owner = trimmed?.GetVisualAncestors().OfType<Control>()
            .TakeWhile(c => c != row).FirstOrDefault(c => ToolTip.GetTip(c) is not null);
        if (owner is null) return;
        ToolTip.SetIsOpen(owner, true);
        list.SetValue(OpenTipProperty, owner);
    }

    private static void CloseTip(ListBox list)
    {
        if (list.GetValue(OpenTipProperty) is not { } owner) return;
        ToolTip.SetIsOpen(owner, false);
        list.ClearValue(OpenTipProperty);
    }

    private static bool IsTrimmed(TextBlock text) =>
        text.TextTrimming != TextTrimming.None && text.IsEffectivelyVisible
        && text.TextLayout.TextLines.Any(l => l.HasCollapsed);

    private static bool OpenMenu(ListBoxItem row)
    {
        var owner = row.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => c.ContextMenu is not null);
        if (owner?.ContextMenu is not { } menu) return false;
        if (!menu.IsOpen) menu.Open(owner);
        return true;
    }

    private static void OnListPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (sender is not ListBox list) return;
        if (e.Property == InputElement.IsKeyboardFocusWithinProperty && e.NewValue is false)
        {
            CloseTip(list);
            // Only when the focus went nowhere: moving it elsewhere on purpose must not pull it back later, and a window that is
            // not active gives it back by itself.
            var index = list.SelectedIndex >= 0 ? list.SelectedIndex : list.GetValue(LastIndexProperty);
            Dispatcher.UIThread.Post(() =>
            {
                if (FocusedVisual(list) is not null || TopLevel.GetTopLevel(list) is WindowBase { IsActive: false }) return;
                list.SetValue(PendingIndexProperty, index);
                RestoreFocus(list);
            }, DispatcherPriority.Loaded);
        }
        else if (e.Property == ItemsControl.ItemsSourceProperty || e.Property == Visual.IsVisibleProperty)
        {
            if (list.IsKeyboardFocusWithin) list.SetValue(PendingIndexProperty, Math.Max(list.SelectedIndex, 0));
            Dispatcher.UIThread.Post(() => RestoreFocus(list), DispatcherPriority.Loaded);
        }
    }

    private static Visual? FocusedVisual(Visual anchor) =>
        TopLevel.GetTopLevel(anchor)?.FocusManager?.GetFocusedElement() is Visual v
        && v.IsAttachedToVisualTree() && v.IsEffectivelyVisible
            ? v
            : null;

    private static void RestoreFocus(ListBox list)
    {
        if (list.GetValue(PendingIndexProperty) is not { } index || !list.IsEffectivelyVisible) return;
        list.ClearValue(PendingIndexProperty);
        if (FocusedVisual(list) is null) FocusRow(list, index);
    }

    /// <summary>
    /// Moves the focus to the selected row of the list. When none is selected, a row on the screen gets it without a ring and
    /// without being selected, only so that the arrow keys work; the list itself cannot have it.
    /// </summary>
    /// <param name="selects">Selects the first row when none is, as Tab into the list does.</param>
    public static bool Focus(ListBox list, bool selects) =>
        list.SelectedIndex >= 0 || selects
            ? FocusRow(list, Math.Max(list.SelectedIndex, 0))
            : list.GetRealizedContainers().Where(IsOnScreen).MinBy(list.IndexFromContainer)?.Focus(NavigationMethod.Pointer) == true;

    private static bool IsOnScreen(Control row) =>
        TopLevel.GetTopLevel(row) is { } window && row.TranslatePoint(new Point(row.Bounds.Width / 2, row.Bounds.Height / 2), window) is { } center
        && new Rect(window.ClientSize).Contains(center);

    private static bool FocusRow(ListBox list, int index)
    {
        if (list.ItemCount == 0) return false;
        list.SelectedIndex = Math.Min(index, list.ItemCount - 1);
        list.ScrollIntoView(list.SelectedIndex);
        return list.ContainerFromIndex(list.SelectedIndex)?.Focus(NavigationMethod.Directional) == true;
    }
}
