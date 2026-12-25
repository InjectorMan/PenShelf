using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using PenShelf.App.ViewModels;

namespace PenShelf.App.Views;

public partial class MainWindow : Window
{
    /// <summary>Lists have this much empty room after their last item.</summary>
    public static readonly AttachedProperty<Thickness> RoomAtTheEndProperty =
        AvaloniaProperty.RegisterAttached<MainWindow, Control, Thickness>("RoomAtTheEnd", inherits: true);

    public static Thickness GetRoomAtTheEnd(Control control) => control.GetValue(RoomAtTheEndProperty);
    public static void SetRoomAtTheEnd(Control control, Thickness value) => control.SetValue(RoomAtTheEndProperty, value);

    private OverlayHost? _overlay;
    private MainWindowViewModel? _viewModel;
    /// <summary>Everybody has been asked and the pen is in order.</summary>
    private bool _mayClose;
    private FocusTarget? _beforePanel;
    private FocusTarget? _beforeDialog;
    /// <summary>Panels and dialogs that have just been closed; the focus is on its way back from them.</summary>
    private int _returns;
    private Visual? _lastFocused;
    /// <summary>A button that is disabled until its command is done, and gets the focus back then.</summary>
    private Control? _awaited;
    /// <summary>The most the results have needed since the panel was opened.</summary>
    private double _resultsHeight;
    /// <summary>Size of the window, in units that grow with the zoom, for which the panel was placed.</summary>
    private Size _placedFor;
    /// <summary>The height that the page leaves to a failure.</summary>
    private double _pageEnd;
    /// <summary>The button that was pressed last, and what it belongs to: a list uses its rows for other items later.</summary>
    private (Button? Button, object? Item) _pressed;
    private ulong _pressedAt;
    private readonly WheelSteps _wheel = new(hasWholeNotches: !OperatingSystem.IsMacOS());
    /// <summary>The last input was a key: a dialog then shows which button has the focus, with a mouse it would only distract.</summary>
    private bool _usesKeyboard;

    static MainWindow() => RequestBringIntoViewEvent.AddClassHandler<ListBoxItem>((row, e) =>
    {
        // The press gives the focus to a row that is cut off. Its button must not move away before the mouse is released.
        if (TopLevel.GetTopLevel(row) is MainWindow { _isPressingButton: true }) e.Handled = true;
        // What covers the end of the page must not cover the row that has the focus (WCAG 2.4.11).
        else if (GetRoomAtTheEnd(row).Bottom is > 0 and var room) e.TargetRect = e.TargetRect.WithHeight(e.TargetRect.Height + room);
    });

    private bool _isPressingButton;

    public MainWindow()
    {
        InitializeComponent();
        // Tunnel, so the lists' scroll viewers do not swallow Ctrl + wheel first.
        AddHandler(PointerWheelChangedEvent, OnWheel, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnAnyKey, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerPressedEvent, OnAnyPress, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, (_, _) => _isPressingButton = false, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerCaptureLostEvent, (_, _) => _isPressingButton = false, RoutingStrategies.Direct | RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(GotFocusEvent, (_, e) => _lastFocused = e.Source as Visual, RoutingStrategies.Bubble, handledEventsToo: true);
        foreach (var part in new Control[] { Results, Results.FailureBox })
            part.PropertyChanged += (_, e) =>
            {
                if (e.Property == BoundsProperty || e.Property == IsVisibleProperty) PlaceOverlays();
            };
        Pages.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsPointerOverProperty && !Pages.IsPointerOver) PlaceOverlays();
        };
        KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.F, KeyModifiers.Control), Command = FindCommand });
        KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.Z, KeyModifiers.Control), Command = UndoCommand });
        if (OperatingSystem.IsMacOS()) UseMacTitleBar();
    }

    /// <summary>
    /// Makes the window smaller when the screen has no room for it: in the middle of the screen its title bar would be
    /// above the top edge. To be called before the window is shown.
    /// </summary>
    public void FitToScreen()
    {
        if ((Screens.Primary ?? Screens.All.FirstOrDefault()) is not { } screen) return;
        (Width, Height) = Fit(new Size(Width, Height), new Size(MinWidth, MinHeight), screen.WorkingArea.Size, screen.Scaling);
    }

    /// <param name="wanted">Size of the content; the frame and the title bar come on top of it.</param>
    /// <param name="room">Pixels of the screen without the taskbar.</param>
    public static Size Fit(Size wanted, Size smallest, PixelSize room, double scaling)
    {
        const double frame = 16, title = 40;
        return new Size(
            Math.Max(smallest.Width, Math.Min(wanted.Width, room.Width / scaling - frame)),
            Math.Max(smallest.Height, Math.Min(wanted.Height, room.Height / scaling - title)));
    }

    /// <summary>Brings the window to the front, also a minimized one.</summary>
    public void Return()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    /// <summary>
    /// The user closes the window or quits the app: the window stays until it is clear that nothing gets lost. A system that
    /// is shutting down does not wait for an answer; the transfers are stopped when the app exits then (App). Signing out of
    /// Windows looks like quitting, only that it does not come from the app.
    /// </summary>
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        var byCode = e is { CloseReason: WindowCloseReason.WindowClosing, IsProgrammatic: true };
        var bySystem = e.CloseReason == WindowCloseReason.OSShutdown
            || OperatingSystem.IsWindows() && e is { CloseReason: WindowCloseReason.ApplicationShutdown, IsProgrammatic: false };
        if (_mayClose || byCode || bySystem || _viewModel is not { Leaving: { IsFree: false } leaving }) return;
        e.Cancel = true;
        _ = CloseWhenFreeAsync(leaving);
    }

    private async Task CloseWhenFreeAsync(LeavingViewModel leaving)
    {
        Return(); // nobody would see the question in a minimized window
        if (!await leaving.LeaveAsync()) return;
        _mayClose = true;
        Close();
    }

    /// <summary>⌘W: closes what is on top, a panel before the window.</summary>
    [RelayCommand]
    private void CloseTop()
    {
        if (_viewModel is not { } vm) return;
        if (vm.Overlay.IsOpen) vm.Overlay.CloseTopCommand.Execute(null);
        else if (vm.Leaving.IsFree) Close();
        else _ = CloseWhenFreeAsync(vm.Leaving);
    }

    [RelayCommand]
    private void Minimize() => WindowState = WindowState.Minimized;

    /// <summary>Moves to the search box of the page; the page with the sounds has none, so from there to the library.</summary>
    [RelayCommand]
    private void Find()
    {
        if (_viewModel is not { Overlay.IsOpen: false } vm) return;
        var box = vm.IsPenPage ? PenPage.Search : LibraryPage.Search;
        // Before the page is switched: the box then has the focus when the list of the page would take it.
        AfterLayout(() =>
        {
            if (box.IsEffectivelyVisible && box.Focus(NavigationMethod.Tab)) box.SelectAll();
        });
        if (vm.IsSoundsPage) vm.Page = AppPage.Library;
    }

    /// <summary>
    /// In a text box undoes the typing, as everywhere; elsewhere the last change of the pen, while "Undo" is offered and can be
    /// seen. The menu bar of a Mac gets the key before the text box does, so both have to be here.
    /// </summary>
    [RelayCommand]
    private void Undo()
    {
        if (FocusManager?.GetFocusedElement() is TextBox text) text.Undo();
        else if (_viewModel?.Transfers is { IsOutOfSight: false, UndoCommand: var undo } && undo.CanExecute(null)) undo.Execute(null);
    }

    /// <summary>The page reaches up to the top edge, with the window buttons over the sidebar, like in Finder.</summary>
    private void UseMacTitleBar()
    {
        ExtendClientAreaToDecorationsHint = true;
        TitleArea.Height = 50;
        SidebarTools.IsVisible = false; // in the menu bar, see MacMenu
        WindowDecorationProperties.SetElementRole(TitleArea, WindowDecorationsElementRole.TitleBar);
        WindowDecorationProperties.SetElementRole(DragArea, WindowDecorationsElementRole.TitleBar);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_overlay is not null) _overlay.PropertyChanged -= OnOverlayChanged;
        if (_viewModel is not null) _viewModel.PropertyChanged -= OnViewModelChanged;
        _viewModel = DataContext as MainWindowViewModel;
        _overlay = _viewModel?.Overlay;
        if (_overlay is not null) _overlay.PropertyChanged += OnOverlayChanged;
        if (_viewModel is not null) _viewModel.PropertyChanged += OnViewModelChanged;
        ApplyZoom();
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.Zoom)) ApplyZoom();
        else if (e.PropertyName == nameof(MainWindowViewModel.Page)) AfterLayout(FocusPage);
    }

    private Control ShownPage => _viewModel?.Page switch
    {
        AppPage.Pen => PenPage,
        AppPage.Sounds => SoundsPage,
        _ => LibraryPage,
    };

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ClientSizeProperty && _viewModel is not null) PlaceOverlays(); // the first size comes before the content
        if (change.Property == IsKeyboardFocusWithinProperty && change.NewValue is false
            || change.Property == IsActiveProperty && change.NewValue is true && _lastFocused is not null)
            AfterLayout(OnFocusGone);
    }

    /// <summary>
    /// A control that is hidden, disabled or taken away in the moment it is used (a button of the transfer result, a book that
    /// leaves the list) leaves the focus nowhere: the keys of the lists stop working and Tab starts again at the top of the
    /// window. When the user goes to another app, the focus is nowhere as well, but the window gives it back by itself.
    /// </summary>
    private void OnFocusGone()
    {
        if (_returns > 0) return; // that is up to OnOverlayChanged
        var list = _lastFocused?.FindAncestorOfType<ListBox>(includeSelf: true);
        if (HasFocus())
        {
            // It may have been read again while the window was not active.
            if (list is not null) ListKeyboard.FollowSelection(list);
        }
        else if (list is null && _lastFocused is Control { IsEffectivelyVisible: true } control) _ = ReturnToAsync(control);
        // A list that is being read again gets it back by itself, see ListKeyboard. It may also stay hidden, without the pen.
        else if (list is { IsEffectivelyVisible: false } && ShownPage.IsVisualAncestorOf(list)) DispatcherTimer.RunOnce(FocusPage, TimeSpan.FromSeconds(1));
        else FocusPage();
    }

    /// <summary>
    /// Many a button is disabled only until its command is done, and gets the focus back then. That may take long, e.g. with a slow
    /// server or a pen full of books; who wants to go on meanwhile just presses a key.
    /// </summary>
    private async Task ReturnToAsync(Control control)
    {
        if (_awaited == control) return;
        _awaited = control;
        while (_awaited == control && IsActive && !HasFocus() && control.IsEffectivelyVisible && control.IsAttachedToVisualTree())
        {
            if (control.IsEffectivelyEnabled && control.Focus(HowToFocus)) break;
            await Task.Delay(100);
        }
        if (_awaited != control) return;
        _awaited = null;
        FocusPage();
    }

    /// <summary>
    /// The second click of a double click is meant for the same thing as the first one. That may be gone by then, or a question
    /// may have come over it; the click must not do something else instead.
    /// </summary>
    private void OnAnyPress(object? sender, PointerPressedEventArgs e)
    {
        _usesKeyboard = false;
        var button = (e.Source as Visual)?.FindAncestorOfType<Button>(includeSelf: true);
        _isPressingButton = button is not null;
        var pressed = (button, button?.DataContext);
        // Who goes on clicking means the new thing: only what comes right after the click that did something is ignored.
        var isSecond = e.ClickCount > 1 && e.Timestamp - _pressedAt < 500;
        if (isSecond && button is not null && pressed != _pressed && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) e.Handled = true;
        else (_pressed, _pressedAt) = (pressed, e.Timestamp);
    }

    private void OnAnyKey(object? sender, KeyEventArgs e)
    {
        _usesKeyboard = true;
        if (_awaited is null || HasFocus() || (e.Source as Visual)?.FindAncestorOfType<TopLevel>(includeSelf: true) != this /* a menu */
            || e.Key is not (Key.Tab or Key.Up or Key.Down or Key.Left or Key.Right or Key.PageUp or Key.PageDown or Key.Home or Key.End)) return;
        _awaited = null;
        FocusPage();
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && _overlay is { IsOpen: true } overlay)
            e.Handled = ScrollKeys.Scroll(overlay.HasDialog ? OverlayDialogLayer : OverlayPanelLayer, e);
    }

    /// <summary>With the keyboard the focus is framed, and a row that gets it is selected.</summary>
    private NavigationMethod HowToFocus => _usesKeyboard ? NavigationMethod.Tab : NavigationMethod.Pointer;

    private bool HasFocus() => FocusManager?.GetFocusedElement() is Visual { IsEffectivelyVisible: true } focused && focused.IsAttachedToVisualTree();

    /// <summary>Moves to the list of the page, or to what is open over it, unless something visible has the focus.</summary>
    private void FocusPage()
    {
        if (!IsActive || HasFocus() || _overlay is not { } overlay) return;
        if (overlay.IsOpen)
        {
            FocusFirst(overlay.HasDialog ? OverlayDialogLayer : OverlayPanelLayer);
            return;
        }
        var list = ShownPage.GetVisualDescendants().OfType<ListBox>().FirstOrDefault(l => l.IsEffectivelyVisible && l.ItemCount > 0);
        if (list is not null && ListKeyboard.Focus(list, _usesKeyboard)) return;
        // Not simply the first control: in the library that is the picker of the catalog, and an arrow key would switch it.
        var search = ShownPage == LibraryPage ? LibraryPage.Search : ShownPage == PenPage ? PenPage.Search : null;
        if (search is not { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } || !search.Focus(NavigationMethod.Pointer)) FocusFirst(ShownPage);
    }

    private void ApplyZoom()
    {
        var zoom = _viewModel?.Zoom ?? 1.0;
        ZoomHost.LayoutTransform = new ScaleTransform(zoom, zoom);
        PlaceOverlays();
    }

    /// <summary>
    /// The results are in the middle of the page, next to the sidebar. They take that, too, when there would be no room for
    /// their text, or when a panel covers it anyway: on fewer lines they cover less.
    /// <para>An open panel makes room for them. It does that from the beginning, for a result with one line, and keeps the room
    /// until it is closed, so that it changes as little as possible under the mouse. When the window is too small for both, the
    /// results wait.</para>
    /// </summary>
    private void PlaceOverlays()
    {
        if (_viewModel is not { } vm || _overlay is not { } overlay) return;
        var (width, height) = (ClientSize.Width / vm.Zoom, ClientSize.Height / vm.Zoom);
        var isResized = _placedFor != new Size(width, height);
        if (isResized) OverlayRoom.PlaceAgain();
        _placedFor = new Size(width, height);
        var isSmall = height < 450 || width < 500;
        Classes.Set("small", isSmall);
        OverlayRoom.PanelMargin = isSmall ? 8 : 24;

        const double gap = 8, statusLine = 40; // below the lists
        var page = width - Sidebar.Width;
        var isNarrow = page < 320;
        Classes.Set("narrow", isNarrow);
        Results.Margin = new Thickness(isNarrow || page < Results.MaxWidth && overlay.IsOpen ? 0 : Sidebar.Width, 0, 0, -6);
        // What has failed stays, and perhaps it must stay because of a recording. So nothing may be out of reach below it: the page
        // ends above it, or the lists can be scrolled above it when there is not enough room for that. So does the sidebar.
        Results.IsCrowded = height < 500 || isNarrow;
        var failure = Results.FailureHeight > 0 ? Results.FailureHeight + gap : 0;
        // When the message gets smaller by itself, the end of a list would move, perhaps just under the mouse.
        if (isResized || failure == 0 || failure > _pageEnd || !Pages.IsPointerOver) _pageEnd = failure;
        var isEnough = height - _pageEnd >= 360;
        Pages.Margin = new Thickness(0, 0, 0, isEnough ? _pageEnd : 0);
        SetRoomAtTheEnd(Pages, new Thickness(0, 0, 0, isEnough ? 0 : Math.Max(0, _pageEnd - statusLine)));
        // Not above a success: that goes away in a moment, and the buttons would go up and down.
        SidebarScroller.Margin = new Thickness(0, 10, 0, isNarrow ? Math.Max(0, failure - 14) : 0);

        const double oneLine = 66;
        // All of a message the user has asked for is shown in any case, and it does not count for later.
        _resultsHeight = overlay.HasPanel ? Math.Max(_resultsHeight, Results.IsWanted ? 0 : Results.VisibleHeight) : 0;
        ResultsLayer.IsVisible = !overlay.HasPanel || Results.IsWanted || OverlayRoom.IsEnough(height, _resultsHeight);
        if (vm.Transfers.IsOutOfSight && ResultsLayer.IsVisible)
        {
            Announcer.SayMissed(Results);
            Results.LetClicksThrough();
        }
        vm.Transfers.IsOutOfSight = !ResultsLayer.IsVisible;
        var kept = !ResultsLayer.IsVisible ? 0 : Results.IsWanted ? Math.Max(_resultsHeight, Results.VisibleHeight) : _resultsHeight;
        OverlayRoom.ResultsHeight = !overlay.HasPanel ? 0 : OverlayRoom.IsEnough(height, oneLine) ? Math.Max(kept, oneLine) : kept;
    }

    /// <summary>Ctrl (on a Mac also ⌘) + mouse wheel zooms like Ctrl+plus and Ctrl+minus.</summary>
    private void OnWheel(object? sender, PointerWheelEventArgs e)
    {
        var zooms = e.KeyModifiers.HasFlag(KeyModifiers.Control) || OperatingSystem.IsMacOS() && e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        if (!zooms || _viewModel is not { } vm || e.Delta.Y == 0) return;
        e.Handled = true;
        var command = _wheel.Add(e.Delta.Y, (long)e.Timestamp) switch { > 0 => vm.ZoomInCommand, < 0 => vm.ZoomOutCommand, _ => null };
        if (command?.CanExecute(null) == true) command.Execute(null);
    }

    /// <summary>
    /// Overlays act as modal dialogs for the keyboard (WCAG 2.4.3 Focus Order): opening one moves the focus into it,
    /// closing it returns the focus to where the user was, so a keyboard or screen reader user is never left
    /// behind the dimmed panels.
    /// </summary>
    private void OnOverlayChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_overlay is not { } overlay) return;
        // The way back must be known before that: a result that has to wait behind the panel takes the focus with it.
        if (e.PropertyName == nameof(OverlayHost.Panel) && overlay.HasPanel) _beforePanel ??= FocusTarget.Capture(this);
        if (e.PropertyName == nameof(OverlayHost.Panel)) OverlayRoom.PlaceAgain();
        if (e.PropertyName is nameof(OverlayHost.IsOpen) or nameof(OverlayHost.Panel)) PlaceOverlays();
        switch (e.PropertyName)
        {
            case nameof(OverlayHost.Panel) when overlay.HasPanel:
                // Switching from one panel to another keeps the place to return to. A recording can end by itself while the user is
                // being asked about it; the question keeps the focus then.
                AfterLayout(() =>
                {
                    if (!overlay.HasDialog) FocusFirst(OverlayPanelLayer);
                });
                break;
            case nameof(OverlayHost.Panel):
                var panelReturn = _beforePanel;
                _beforePanel = null;
                _returns++;
                AfterLayout(() =>
                {
                    _returns--;
                    // The control may be gone: the menu of a row, or a page that is not shown any more.
                    if (panelReturn?.Restore(_usesKeyboard) != true && _returns == 0) FocusPage();
                });
                break;
            case nameof(OverlayHost.Dialog) when overlay.HasDialog:
                _beforeDialog ??= FocusTarget.Capture(this);
                AfterLayout(() => FocusFirst(OverlayDialogLayer));
                break;
            case nameof(OverlayHost.Dialog):
                var dialogReturn = _beforeDialog;
                _beforeDialog = null;
                _returns++;
                AfterLayout(() =>
                {
                    _returns--;
                    // A question and the panel it was about are closed together; then the panel knows the way back.
                    if (dialogReturn?.Restore(_usesKeyboard) != true && _returns == 0 && (overlay.HasPanel || _beforePanel?.Restore(_usesKeyboard) != true)) FocusPage();
                });
                break;
        }
    }

    /// <summary>Runs once the visibility change has been laid out, so the new controls can take the focus.</summary>
    private static void AfterLayout(Action action) => Dispatcher.UIThread.Post(action, DispatcherPriority.Loaded);

    /// <summary>Focuses the first control of the layer: the safe choice in a confirmation, the name of a new sound.</summary>
    private void FocusFirst(Control layer) =>
        layer.GetVisualDescendants().OfType<Control>()
            .FirstOrDefault(c => c.Focusable && c.IsTabStop && c.IsEffectivelyVisible && c.IsEffectivelyEnabled)
            ?.Focus(HowToFocus);

    /// <summary>
    /// The focused control before an overlay opened; in a list also the selected item. After a click on a button of another row that
    /// one has the focus, but the keys work with the selected one.
    /// </summary>
    private sealed record FocusTarget(Control Control, ListBox? List, object? Item)
    {
        public static FocusTarget? Capture(TopLevel top) =>
            top.FocusManager?.GetFocusedElement() is Control c && c.FindAncestorOfType<ListBox>(includeSelf: true) is var list
                ? new FocusTarget(c, list, list?.SelectedItem ?? ItemOf(c))
                : null;

        /// <summary>
        /// A list that was read again meanwhile uses its rows for other items. The way back does not lead to the same place on
        /// the screen then, but to the item that is selected.
        /// </summary>
        public bool Restore(bool usesKeyboard) =>
            IsUsable(Control) && (List is null || ItemOf(Control) == Item) && Control.Focus(usesKeyboard ? NavigationMethod.Tab : NavigationMethod.Pointer)
            || List is not null && IsUsable(List) && ListKeyboard.Focus(List, usesKeyboard);

        private static object? ItemOf(Control control) => control.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext;

        private static bool IsUsable(Control control) =>
            control is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } && control.IsAttachedToVisualTree();
    }
}
