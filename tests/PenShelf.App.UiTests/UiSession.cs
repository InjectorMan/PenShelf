using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PenShelf.App.Localization;
using PenShelf.App.UiTests.Fakes;
using PenShelf.App.ViewModels;
using PenShelf.App.Views;
using PenShelf.Core;
using PenShelf.Core.Catalog;

namespace PenShelf.App.UiTests;

/// <summary>
/// The real main window on fake network, disk and drives, plus helpers that click and read it like a user would.
/// </summary>
public sealed class UiSession : IAsyncDisposable
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);

    private readonly string _root;
    private readonly string _testName;
    private bool _restarted;

    /// <summary>Folders that stand for pens do not need a moment to disappear, and the tests know what they click on.</summary>
    static UiSession()
    {
        Core.Transfers.TransferQueue.LeavingTime = TimeSpan.Zero;
        TransferBar.ClicksPass = TimeSpan.Zero;
    }

    private UiSession(string testName, string language, double width, TimeProvider? time,
        string? root = null, FakeUpdater? updater = null, FakeEjector? ejector = null, bool sounds = true, bool microphone = true,
        double textScale = 1, TestCatalog? catalog = null)
    {
        _testName = testName;
        Loc.ApplyCulture(["--lang", language]);
        _root = root ?? Path.Combine(AppContext.BaseDirectory, "ui-tmp", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        Paths = new AppPaths(Path.Combine(_root, "appdata"));

        Catalog = catalog ?? new TestCatalog();
        PolishCatalog = TestCatalog.Polish();
        Server = new FakeServer(Catalog, PolishCatalog);
        Updater = updater ?? new FakeUpdater();
        Host = AppHost.Create(
            new AppHostOptions(Server, Paths, Drives,
                [
                    new CatalogSource("cz", new Uri(TestCatalog.Url), "cs-CZ"),
                    new CatalogSource("pl", new Uri(TestCatalog.PolishUrl), "pl-PL"),
                ],
                PenPollInterval: TimeSpan.FromHours(1))
            {
                UrlLauncher = Launcher,
                Shell = Shell,
                Time = time ?? TimeProvider.System,
                Writer = Writer,
                TextScale = textScale,
                Updater = Updater,
                Ejector = ejector,
                Sounds = sounds ? SoundTools : null,
                Recorder = microphone ? Microphone : null,
                Exit = () => ExitRequests++,
            },
            () => Window);
        Window = new MainWindow { DataContext = Host.MainViewModel, Width = width, Height = 720 };
    }

    /// <summary>The Czech catalog, shown unless a test switches to the other one.</summary>
    public TestCatalog Catalog { get; }
    public TestCatalog PolishCatalog { get; }
    /// <summary>The app's data folder of this session (catalog cache, backups, settings).</summary>
    public AppPaths Paths { get; }
    public FakeServer Server { get; }
    public FakeDriveProvider Drives { get; } = new();
    public RecordingUrlLauncher Launcher { get; } = new();
    public RecordingShell Shell { get; } = new();
    public FakePenWriter Writer { get; } = new();
    public FakeUpdater Updater { get; }
    public FakeSoundTools SoundTools { get; } = new();
    public FakeSoundRecorder Microphone { get; } = new();
    /// <summary>How many times the app asked to be closed for an update.</summary>
    public int ExitRequests { get; private set; }
    public AppHost Host { get; }
    public MainWindow Window { get; }

    /// <summary>Opens the window and waits until the catalog is shown.</summary>
    public static async Task<UiSession> StartAsync(string testName, string language = "cs", double width = 1100,
        TimeProvider? time = null, FakeUpdater? updater = null, FakeEjector? ejector = null, bool sounds = true,
        bool microphone = true, TestCatalog? catalog = null)
    {
        var session = new UiSession(testName, language, width, time, updater: updater, ejector: ejector, sounds: sounds,
            microphone: microphone, catalog: catalog);
        session.Show();
        await session.Host.StartAsync();
        await session.WaitUntil(() => session.CatalogRows().Count == session.Catalog.Books.Count, "catalog rows shown");
        return session;
    }

    /// <summary>
    /// Closes the app and starts it again over the same data folder. This session must not be used any more,
    /// only disposed.
    /// </summary>
    /// <param name="configure">Changes the server before the app starts, e.g. to simulate no internet.</param>
    /// <param name="textScale">Text size set in the system meanwhile.</param>
    public async Task<UiSession> RestartAsync(string language = "cs", Action<FakeServer>? configure = null, double textScale = 1)
    {
        _restarted = true;
        Window.Close();
        await Host.DisposeAsync();
        var session = new UiSession(_testName, language, Window.Width, time: null, _root, textScale: textScale);
        configure?.Invoke(session.Server);
        session.Show();
        await session.Host.StartAsync();
        await session.WaitUntil(() => session.CatalogRows().Count > 0, "catalog rows shown");
        return session;
    }

    private void Show()
    {
        Window.Show();
        // The systems tell the screen reader that a live element has changed when its name does.
        var peer = ControlAutomationPeer.CreatePeerForElement(Single<Announcer>());
        peer.PropertyChanged += (_, e) =>
        {
            if (e.Property != AutomationElementIdentifiers.NameProperty) return;
            Assert.NotEqual(e.OldValue, e.NewValue);
            Assert.Equal(e.NewValue, peer.GetName());
            Announced.Add((peer.GetName(), peer.GetLiveSetting() == AutomationLiveSetting.Assertive));
        };
    }

    /// <summary>What a screen reader has read out by itself, and whether it interrupted what it was reading.</summary>
    public List<(string Text, bool IsUrgent)> Announced { get; } = [];

    // ---- pens ----

    public FakePen NewPen(string name) => new(Path.Combine(_root, name));

    public async Task ConnectAsync(FakePen pen)
    {
        Drives.Connect(pen);
        await Host.Watcher.CheckNowAsync();
    }

    public async Task DisconnectAsync(FakePen pen)
    {
        Drives.Disconnect(pen);
        await Host.Watcher.CheckNowAsync();
    }

    // ---- finding things on screen ----

    public T Single<T>() where T : Visual => Window.GetVisualDescendants().OfType<T>().Single();

    /// <summary>Visible controls of a type, including those in popups (context menus, drop-downs, tooltips).</summary>
    public IEnumerable<T> Visible<T>() where T : Visual =>
        Window.GetVisualDescendants().OfType<T>().Where(c => c.IsEffectivelyVisible);

    /// <summary>Switches to a page with its item in the sidebar, unless it is shown already.</summary>
    public void Show(AppPage page)
    {
        if (Host.MainViewModel.Page == page) return;
        var item = Window.GetVisualDescendants().OfType<RadioButton>()
            .Single(b => b.Name == page switch { AppPage.Library => "LibraryNav", AppPage.Pen => "PenNav", _ => "SoundsNav" });
        if (Host.MainViewModel.Overlay.IsOpen) Host.MainViewModel.Page = page; // the sidebar is covered by the dialog
        else Click(item);
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>The page with the given panel, shown first when it is not.</summary>
    public T PageOf<T>() where T : Visual
    {
        Show(typeof(T) == typeof(PenPanel) ? AppPage.Pen : typeof(T) == typeof(SoundsPanel) ? AppPage.Sounds : AppPage.Library);
        return Single<T>();
    }

    public TextBox SearchBox => SearchBoxIn(PageOf<CatalogPanel>());
    public TextBox PenSearchBox => SearchBoxIn(PageOf<PenPanel>());

    // A ComboBox template has a TextBox of its own (for editable combos); the search box is the other one.
    private static TextBox SearchBoxIn(Visual panel) =>
        panel.GetVisualDescendants().OfType<TextBox>().First(t => t.FindAncestorOfType<ComboBox>() is null);

    /// <summary>Visible filter labels of a panel (CatalogPanel or PenPanel), by their text.</summary>
    public IReadOnlyList<string> Chips<TPanel>() where TPanel : Visual =>
        ChipButtons<TPanel>().Select(c => ((FilterChipViewModel)c.DataContext!).Text).ToList();

    private IEnumerable<ToggleButton> ChipButtons<TPanel>() where TPanel : Visual =>
        PageOf<TPanel>().GetVisualDescendants().OfType<ToggleButton>()
            .Where(b => b.Classes.Contains("chip") && b.IsEffectivelyVisible);

    /// <summary>Clicks the visible filter label whose text starts with the given label (the count follows).</summary>
    public void ClickChip<TPanel>(string label) where TPanel : Visual =>
        Click(ChipButtons<TPanel>().Single(c =>
            ((FilterChipViewModel)c.DataContext!).Text.TrimStart('✓', ' ').StartsWith(label + " ", StringComparison.Ordinal)));

    /// <summary>Replaces the text of a search box the way a user would: click, select all, type.</summary>
    public void ReplaceText(TextBox box, string text)
    {
        Click(box);
        Window.KeyPress(Key.A, RawInputModifiers.Control, PhysicalKey.A, null);
        Window.KeyRelease(Key.A, RawInputModifiers.Control, PhysicalKey.A, null);
        Dispatcher.UIThread.RunJobs();
        if (text.Length > 0) Type(text);
        else PressKey(Key.Delete, PhysicalKey.Delete);
    }

    /// <summary>Selects a pen in the picker of the sidebar (shown with two or more pens).</summary>
    public async Task SelectPenAsync(FakePen pen)
    {
        var picker = Picker("PenPicker");
        await WaitUntil(() => picker.IsEffectivelyVisible, "pen picker shown");
        Click(picker);
        await WaitUntil(() => picker.IsDropDownOpen, "pen picker open");
        Click(Visible<ComboBoxItem>().Single(i => i.DataContext is Core.Pen.PenDrive d && d.Root == pen.Root));
    }

    /// <summary>Picks a UI language in the sidebar, like a user with the mouse.</summary>
    public async Task SelectLanguageAsync(string cultureName)
    {
        var picker = LanguagePicker;
        Click(picker);
        await WaitUntil(() => picker.IsDropDownOpen, "language picker open");
        Click(Visible<ComboBoxItem>().Single(i => i.DataContext is UiLanguage l && l.CultureName == cultureName));
        await WaitUntil(() => Loc.Current.CultureName == cultureName, $"language {cultureName}");
    }

    /// <summary>Picks a catalog in the header of the library, like a user with the mouse.</summary>
    public async Task SelectCatalogAsync(string id)
    {
        Show(AppPage.Library);
        var picker = CatalogPicker;
        Click(picker);
        await WaitUntil(() => picker.IsDropDownOpen, "catalog picker open");
        Click(Visible<ComboBoxItem>().Single(i => i.DataContext is CatalogOption o && o.Source.Id == id));
        await WaitUntil(() => Host.Catalog.SelectedSource.Id == id && !picker.IsDropDownOpen, $"catalog {id}");
    }

    public ComboBox LanguagePicker => Picker("LanguagePicker");
    public ComboBox CatalogPicker => Picker("CatalogPicker");

    private ComboBox Picker(string name) =>
        Window.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == name);

    public IReadOnlyList<string> CatalogTitles() =>
        CatalogRows().Select(r => ((BookItemViewModel)r.DataContext!).Title).ToList();

    public IReadOnlyList<string> PenFileNames() =>
        PenRows().Select(r => ((PenFileViewModel)r.DataContext!).File.Name).ToList();

    /// <summary>Whether a visible text element inside the panel shows exactly this text.</summary>
    public bool PanelShowsText<TPanel>(string text) where TPanel : Visual =>
        PageOf<TPanel>().GetVisualDescendants().OfType<TextBlock>().Any(t => t.IsEffectivelyVisible && t.Text == text);

    public ListBox CatalogList => PageOf<CatalogPanel>().GetVisualDescendants().OfType<ListBox>().First();
    public ListBox PenList => PageOf<PenPanel>().GetVisualDescendants().OfType<ListBox>().First();

    public IReadOnlyList<ListBoxItem> CatalogRows() => Rows(CatalogList);
    public IReadOnlyList<ListBoxItem> PenRows() => PenList.IsEffectivelyVisible ? Rows(PenList) : [];

    private static List<ListBoxItem> Rows(ListBox list) =>
        list.GetVisualDescendants().OfType<ListBoxItem>().Where(i => i.IsEffectivelyVisible).ToList();

    public ListBoxItem CatalogRow(string title) =>
        CatalogRows().Single(r => r.DataContext is BookItemViewModel b && b.Title == title);

    public ListBoxItem PenRow(string fileName) =>
        PenRows().Single(r => r.DataContext is PenFileViewModel f && f.File.Name == fileName);

    /// <summary>
    /// State a row shows: the text of its badge, or what the button on a library card stands for (upload: the book
    /// is not on the pen, update: an older version is). Null when the row shows neither.
    /// </summary>
    public static string? Badge(Control row)
    {
        var button = row.DataContext is not BookItemViewModel ? null
            : row.GetVisualDescendants().OfType<Button>()
                .SingleOrDefault(b => b.IsEffectivelyVisible && !b.Classes.Contains("cancel") && !b.Classes.Contains("icon"));
        if (button is null) return BadgeText(row);
        Assert.Null(BadgeText(row));
        return Loc.Get(button.Classes.Contains("update") ? "BadgeOlderOnPen" : "BadgeNotOnPen");
    }

    private static string? BadgeText(Control row) =>
        row.GetVisualDescendants().OfType<Border>()
            .Where(b => b.Classes.Contains("badge") && b.IsEffectivelyVisible)
            .Select(b => b.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault()?.Text)
            .SingleOrDefault();

    public string? CatalogBadge(string title) => Badge(CatalogRow(title));

    /// <summary>Whether a visible text element shows exactly this text.</summary>
    public bool ShowsText(string text) => VisibleTexts().Any(t => t == text);

    public bool ShowsTextStartingWith(string prefix) => VisibleTexts().Any(t => t?.StartsWith(prefix, StringComparison.Ordinal) == true);

    private IEnumerable<string?> VisibleTexts() => Visible<TextBlock>().Select(t => t.Text);

    // ---- dialogs and the bottom bar ----

    /// <summary>The open confirmation dialog, or null.</summary>
    public ConfirmDialog? Dialog => Visible<ConfirmDialog>().SingleOrDefault(d => d.DataContext is not null);

    public void ConfirmDialog(bool confirm) =>
        Click(Dialog!.GetVisualDescendants().OfType<Button>().Single(b => b.Name == (confirm ? "ConfirmButton" : "CancelButton")));

    public BackupsView? BackupsPanel => Visible<BackupsView>().SingleOrDefault();

    /// <summary>Opens the backup list from the pen panel's header button.</summary>
    public async Task<BackupsView> OpenBackupsAsync()
    {
        Click(PageOf<PenPanel>().GetVisualDescendants().OfType<Button>().Single(b => b.Name == "BackupsButton"));
        await WaitUntil(() => BackupsPanel is not null, "backups panel open");
        return BackupsPanel!;
    }

    /// <summary>Opens the About panel with the "?" button in the sidebar.</summary>
    public async Task<AboutView> OpenAboutAsync()
    {
        Click(Window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "AboutButton"));
        await WaitUntil(() => Visible<AboutView>().Any(), "about panel open");
        return Single<AboutView>();
    }

    public IReadOnlyList<ListBoxItem> BackupRows() =>
        BackupsPanel is { } panel
            ? panel.GetVisualDescendants().OfType<ListBoxItem>().Where(i => i.IsEffectivelyVisible).ToList()
            : [];

    /// <summary>A visible button by its text, within a control (or the whole window).</summary>
    public Button ButtonWithText(string text, Visual? within = null) =>
        (within ?? Window).GetVisualDescendants().OfType<Button>()
            .Single(b => b.IsEffectivelyVisible && b.Content as string == text);

    public bool HasButton(string text, Visual? within = null) =>
        (within ?? Window).GetVisualDescendants().OfType<Button>()
            .Any(b => b.IsEffectivelyVisible && b.Content as string == text);

    /// <summary>
    /// Closes the window the way its close button does, or quits the app; the headless platform has neither.
    /// </summary>
    /// <returns>False when the window stays open, e.g. because it asks first.</returns>
    public bool CloseWindow(WindowCloseReason reason = WindowCloseReason.WindowClosing)
    {
        var stays = (bool)typeof(Window).GetMethod("HandleClosing", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(Window, [reason])!;
        Dispatcher.UIThread.RunJobs();
        return !stays;
    }

    /// <summary>The user goes to another app, or comes back. Avalonia takes the focus away meanwhile.</summary>
    public async Task SwitchAppAsync(bool back)
    {
        var platform = typeof(TopLevel).GetProperty("PlatformImpl", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.GetValue(Window)!;
        foreach (var name in back ? new[] { "Activated" } : ["Deactivated", "LostFocus"])
            (platform.GetType().GetProperty(name)!.GetValue(platform) as Action)?.Invoke();
        await SettleAsync();
    }

    // ---- input ----

    /// <summary>Where it is right now: a button that has just appeared next to it may have moved it.</summary>
    private Point CenterOf(Visual control)
    {
        Window.UpdateLayout();
        return control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), Window)
            ?? throw new InvalidOperationException($"{control} is not in the window.");
    }

    public void Hover(Visual control) => Window.MouseMove(CenterOf(control));

    private (Point At, (Visual?, object?) Thing, Stopwatch Since) _lastClick = (default, default, Stopwatch.StartNew());

    public void Click(Visual control, MouseButton button = MouseButton.Left)
    {
        var point = CenterOf(control);
        // Two quick clicks in the same place are a double click, and nobody makes one on two different things. A view is used again
        // for the next panel of its kind.
        var thing = (control, (control as StyledElement)?.DataContext);
        var pause = TimeSpan.FromMilliseconds(520) - _lastClick.Since.Elapsed;
        if (_lastClick.Thing != thing && Point.Distance(point, _lastClick.At) < 5 && pause > TimeSpan.Zero) Thread.Sleep(pause);
        Window.MouseMove(point);
        Window.MouseDown(point, button);
        _lastClick = (point, thing, Stopwatch.StartNew());
        Window.MouseUp(point, button);
        Dispatcher.UIThread.RunJobs();
    }

    public void PressKey(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        Window.KeyPress(key, modifiers, physical, null);
        Window.KeyRelease(key, modifiers, physical, null);
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>The control that has the keyboard focus.</summary>
    public Control? Focused => Window.FocusManager?.GetFocusedElement() as Control;

    /// <summary>Selects a row and gives it the keyboard focus, as arrow keys in the list would.</summary>
    public void FocusRow(ListBoxItem row)
    {
        var list = row.FindAncestorOfType<ListBox>()!;
        list.SelectedItem = row.DataContext;
        row.Focus(NavigationMethod.Directional);
        Dispatcher.UIThread.RunJobs();
    }

    public void Type(string text)
    {
        Window.KeyTextInput(text);
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>Right-clicks the row and returns the items of its context menu once it is open.</summary>
    public async Task<IReadOnlyList<MenuItem>> OpenContextMenuAsync(Control row)
    {
        Click(row, MouseButton.Right);
        var menu = row.GetVisualDescendants().OfType<Control>().Select(c => c.ContextMenu).First(m => m is not null)!;
        await WaitUntil(() => menu.IsOpen, "context menu open");
        return menu.Items.OfType<MenuItem>().ToList();
    }

    // ---- waiting and screenshots ----

    /// <summary>Lets the app work (dispatcher jobs, background tasks) until the condition holds.</summary>
    public async Task WaitUntil(Func<bool> condition, string what, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? DefaultTimeout);
        while (true)
        {
            Dispatcher.UIThread.RunJobs();
            if (condition()) return;
            if (DateTime.UtcNow > deadline)
            {
                Screenshot("timeout");
                throw new TimeoutException($"Timed out waiting for: {what}");
            }
            await Task.Delay(20);
        }
    }

    /// <summary>Lets the running animations finish; a card on its way is not where a click would expect it.</summary>
    public async Task SettleAsync()
    {
        var end = DateTime.UtcNow + TimeSpan.FromMilliseconds(500);
        while (DateTime.UtcNow < end)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            await Task.Delay(15);
        }
    }

    /// <summary>Folder with the PNGs of the last run (uploaded by CI when a test fails).</summary>
    public static string ScreenshotDirectory => Path.Combine(AppContext.BaseDirectory, "screenshots");

    public string Screenshot(string name)
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        var frame = Window.CaptureRenderedFrame()
                    ?? throw new InvalidOperationException("The headless window rendered no frame.");
        Directory.CreateDirectory(ScreenshotDirectory);
        var path = Path.Combine(ScreenshotDirectory, $"{_testName}-{name}.png");
        frame.Save(path, PngBitmapEncoderOptions.Default);
        return path;
    }

    public async ValueTask DisposeAsync()
    {
        if (_restarted) return; // the session that followed owns the data folder
        Window.Close();
        await Host.DisposeAsync();
        Loc.ApplyCulture([]);
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // A file still held by the OS; the folder is under bin/ and is recreated per run anyway.
        }
    }
}
