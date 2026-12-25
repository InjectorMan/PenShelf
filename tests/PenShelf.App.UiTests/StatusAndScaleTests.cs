using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.VisualTree;
using PenShelf.App.Localization;
using PenShelf.App.ViewModels;
using PenShelf.App.Views;
using static PenShelf.App.UiTests.Fakes.TestCatalog;
using static PenShelf.App.UiTests.MainWindowTests;

namespace PenShelf.App.UiTests;

/// <summary>
/// Status messages for the narrator (WCAG 4.1.3), zoom up to 200 % (1.4.4), full titles for keyboard users
/// (1.4.13) and target sizes (2.5.8).
/// </summary>
public sealed class StatusAndScaleTests
{
    /// <summary>
    /// Whoever goes through the window with a screen reader much later must not come across it, whatever happens meanwhile: a page
    /// that is not shown changes, or the microphone is on.
    /// </summary>
    [AvaloniaTheory]
    [InlineData("nothing")]
    [InlineData("a hidden page")]
    [InlineData("the microphone")]
    public async Task OldNews_AreForgotten(string meanwhile)
    {
        await using var ui = await UiSession.StartAsync($"{nameof(OldNews_AreForgotten)}-{meanwhile.Split(' ')[^1]}");
        await ui.ConnectAsync(FirstPen(ui));
        await WaitForMatchedPen(ui, VelkaKnihaHer, NotOnPen);
        ui.Show(AppPage.Pen);
        await ui.SettleAsync();
        ui.Show(AppPage.Library);
        await ui.SettleAsync();
        string Name() => ControlAutomationPeer.CreatePeerForElement(ui.Single<Announcer>()).GetName();
        var time = Announcer.Forgotten;
        Announcer.Forgotten = TimeSpan.FromSeconds(1.5);
        try
        {
            ui.Host.Pen.Upload(ui.Catalog.Book(VelkaKnihaHer));
            await ui.WaitUntil(() => Name().Contains("Nahráno", StringComparison.Ordinal), "the result is read");
            await ui.WaitUntil(() => ui.Host.Pen.IsSettled, "read again");
            if (meanwhile == "a hidden page") ui.Host.Pen.RefreshCommand.Execute(null);
            if (meanwhile == "the microphone") ui.Single<Announcer>().IsSilent = true;

            await ui.WaitUntil(() => Name().Length == 0, "forgotten", TimeSpan.FromSeconds(4));
        }
        finally
        {
            Announcer.Forgotten = time;
        }
    }

    // ---- status messages ----

    [AvaloniaFact]
    public async Task StatusLines_TellTheNarratorWhenTheyChange_ButOnlyOnThePageThatIsShown()
    {
        await using var ui = await UiSession.StartAsync(nameof(StatusLines_TellTheNarratorWhenTheyChange_ButOnlyOnThePageThatIsShown));

        ui.ReplaceText(ui.SearchBox, "doprava");
        await ui.WaitUntil(() => ui.Announced.Any(a => a.Text.Contains("Zobrazeno 1 z 4", StringComparison.Ordinal) && !a.IsUrgent), "result of the search read");

        var pen = FirstPen(ui);
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, Doprava, "V tužce");
        ui.Announced.Clear();
        ui.Show(AppPage.Pen);
        ui.ReplaceText(ui.PenSearchBox, "doprava");
        await ui.WaitUntil(() => ui.Announced.Any(a => a.Text.Contains("Zobrazeno 1 z 3", StringComparison.Ordinal)), "result on the other page read");
        ui.Host.Catalog.SearchQuery = "";
        await ui.SettleAsync();
        Assert.DoesNotContain(ui.Announced, a => a.Text.Contains(StatusLine<CatalogPanel>(ui).Text!, StringComparison.Ordinal));
        Assert.Equal(AutomationLiveSetting.Off, Announcer.GetMode(Named(ui, "MatchProgress"))); // every file of the pen changes it
    }

    [AvaloniaFact]
    public async Task TransferResult_IsAnnouncedPolitely_AndErrorsAtOnce()
    {
        await using var ui = await UiSession.StartAsync(nameof(TransferResult_IsAnnouncedPolitely_AndErrorsAtOnce));
        var pen = FirstPen(ui);
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, Doprava, "V tužce");

        // Success: deleting a file, twice the same one.
        var transfers = ui.Host.MainViewModel.Transfers;
        for (var i = 0; i < 2; i++)
        {
            ui.Announced.Clear();
            await PenFileOpsTests.DeleteFromPenAsync(ui, "neznama.bnl");
            ui.ConfirmDialog(confirm: true);
            await ui.WaitUntil(() => transfers.HasMessage, "result shown");
            var result = transfers.Message!;
            await ui.WaitUntil(() => ui.Announced.Any(a => a.Text.Contains(result, StringComparison.Ordinal) && !a.IsUrgent), "result read");
            Assert.False(transfers.HasFailure);
            transfers.DismissMessageCommand.Execute(null);
            if (i > 0) break;
            File.WriteAllBytes(pen.PathOf("neznama.bnl"), Bytes("unknown", 1_234));
            ui.Host.Pen.RefreshCommand.Execute(null);
            await ui.WaitUntil(() => ui.PenFileNames().Contains("neznama.bnl"), "there again");
        }

        // Failure: the pen disappears under the upload.
        Directory.Delete(pen.Root, recursive: true);
        ((BookItemViewModel)ui.CatalogRow(VelkaKnihaHer).DataContext!).UploadCommand.Execute(null);
        await ui.WaitUntil(() => transfers.HasFailure, "error shown");
        await ui.WaitUntil(() => ui.Announced.Any(a => a.Text.Contains(transfers.Failure!, StringComparison.Ordinal) && a.IsUrgent), "error read at once");
    }

    [AvaloniaFact]
    public async Task OnThePageOfThePen_OneUploadIsReadOnce()
    {
        await using var ui = await UiSession.StartAsync(nameof(OnThePageOfThePen_OneUploadIsReadOnce));
        await ui.ConnectAsync(FirstPen(ui));
        await WaitForMatchedPen(ui, Doprava, "V tužce");
        await ui.WaitUntil(() => ui.Announced.Any(a => a.Text.Contains("Albi tužka je připojená", StringComparison.Ordinal)), "the pen is read");
        ui.Show(AppPage.Pen);
        await Task.Delay(700);
        await ui.SettleAsync();
        ui.Announced.Clear();

        ui.Host.Pen.Upload(ui.Catalog.Book(VelkaKnihaHer));
        await ui.WaitUntil(() => ui.Announced.Any(a => a.Text.Contains("Nahráno: " + VelkaKnihaHer, StringComparison.Ordinal)), "the result is read");
        await Task.Delay(700);
        await ui.SettleAsync();

        Assert.Single(ui.Announced, a => a.Text.Contains("aktuálních 2", StringComparison.Ordinal));
        Assert.DoesNotContain(ui.Announced, a => a.Text.Contains("Načítám", StringComparison.Ordinal) || a.Text.Contains("ověřuji", StringComparison.Ordinal));
        Assert.InRange(ui.Announced.Count, 1, 2);
    }

    [AvaloniaFact]
    public async Task WhileTheMicrophoneIsOn_NothingIsRead_BecauseItWouldBeInTheRecording()
    {
        await using var ui = await UiSession.StartAsync(nameof(WhileTheMicrophoneIsOn_NothingIsRead_BecauseItWouldBeInTheRecording));
        await ui.ConnectAsync(FirstPen(ui));
        await ui.WaitUntil(() => ui.Host.Sounds!.CanReadPen, "matched");
        var writing = new TaskCompletionSource();
        ui.Writer.Delayed["atlas_sveta.bnl"] = writing.Task;
        ui.Host.Pen.Upload(ui.Catalog.Book(Atlas));
        ui.PressKey(Key.N, PhysicalKey.N, RawInputModifiers.Control);
        await ui.WaitUntil(() => ui.Announced.Any(a => a.Text.Contains("mluvte", StringComparison.Ordinal)), "says what to do before");
        ui.PressKey(Key.Enter, PhysicalKey.Enter);
        await ui.WaitUntil(() => ui.Host.Sounds!.IsMicrophoneOn, "records");
        ui.Announced.Clear();

        writing.SetResult();
        await ui.WaitUntil(() => ui.Host.MainViewModel.Transfers.HasMessage, "uploaded");
        await Task.Delay(700);
        await ui.SettleAsync();
        Assert.Empty(ui.Announced);

        ui.Click(ui.Window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "RecordButton"));
        await ui.WaitUntil(() => ui.Announced.Any(a => a.Text.Contains("Nahráno: Atlas", StringComparison.Ordinal)), "read afterwards");
        Assert.DoesNotContain(ui.Announced, a => a.Text.Contains("Nahrávám", StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public async Task ATextThatIsNotTrueAnyMore_IsNotRead()
    {
        await using var ui = await UiSession.StartAsync(nameof(ATextThatIsNotTrueAnyMore_IsNotRead));
        await ui.WaitUntil(() => ui.Announced.Any(a => a.Text.Contains("Připojte Albi tužku", StringComparison.Ordinal)), "says what to do");
        ui.Announced.Clear();

        ui.ReplaceText(ui.SearchBox, "nic takového"); // while typing, the count changes with every letter
        ui.ReplaceText(ui.SearchBox, "doprava");

        await ui.WaitUntil(() => ui.Announced.Count > 0, "read");
        Assert.Contains("Zobrazeno 1 z 4", Assert.Single(ui.Announced).Text);
    }

    [AvaloniaFact]
    public async Task ACardWhoseBookIsBeingUploaded_DoesNotSayThatItWaits()
    {
        await using var ui = await UiSession.StartAsync(nameof(ACardWhoseBookIsBeingUploaded_DoesNotSayThatItWaits));
        await ui.ConnectAsync(FirstPen(ui));
        await WaitForMatchedPen(ui, VelkaKnihaHer, "Není v tužce");
        ui.Server.HoldBooks = true;
        foreach (var title in new[] { VelkaKnihaHer, Atlas }) ((BookItemViewModel)ui.CatalogRow(title).DataContext!).UploadCommand.Execute(null);
        string Name(string title) => AutomationProperties.GetName(ui.CatalogRow(title))!;

        await ui.WaitUntil(() => Name(VelkaKnihaHer).EndsWith(", Nahrává se", StringComparison.Ordinal), "the running one");
        Assert.EndsWith(", Ve frontě", Name(Atlas));
        Assert.EndsWith(", V tužce", Name(Doprava));
    }

    // ---- zoom ----

    [AvaloniaFact]
    public async Task CtrlPlusAndMinus_ZoomTheWindow_Between100And200Percent()
    {
        await using var ui = await UiSession.StartAsync(nameof(CtrlPlusAndMinus_ZoomTheWindow_Between100And200Percent));
        var vm = ui.Host.MainViewModel;
        ui.Click(ui.SearchBox);

        ui.PressKey(Key.Add, PhysicalKey.NumPadAdd, RawInputModifiers.Control);
        Assert.Equal(1.1, vm.Zoom);
        Assert.Equal(1.1, Scale(ui));

        for (var i = 0; i < 10; i++) ui.PressKey(Key.OemPlus, PhysicalKey.Equal, RawInputModifiers.Control);
        Assert.Equal(2.0, vm.Zoom);

        ui.PressKey(Key.Subtract, PhysicalKey.NumPadSubtract, RawInputModifiers.Control);
        Assert.Equal(1.75, vm.Zoom);

        ui.PressKey(Key.D0, PhysicalKey.Digit0, RawInputModifiers.Control);
        Assert.Equal(1.0, vm.Zoom);
        Assert.Equal(1.0, Scale(ui));

        // Ctrl + wheel over a list zooms instead of scrolling it.
        var point = ui.CatalogRows()[0].TranslatePoint(new Point(5, 5), ui.Window)!.Value;
        ui.Window.MouseWheel(point, new Vector(0, 1), RawInputModifiers.Control);
        Assert.Equal(1.1, vm.Zoom);

        ui.Window.MouseWheel(point, new Vector(0, 1), RawInputModifiers.Control); // however quickly
        Assert.Equal(1.25, vm.Zoom);

        ui.Window.MouseWheel(point, new Vector(0, -1), RawInputModifiers.Control);
        Assert.Equal(1.1, vm.Zoom);
        ui.Window.MouseWheel(point, new Vector(0, -1)); // without the key it scrolls
        Assert.Equal(1.1, vm.Zoom);
    }

    [AvaloniaFact]
    public async Task ThePickedZoom_IsKeptAfterARestart_AndUntilThenItFollowsTheSystem()
    {
        await using var first = await UiSession.StartAsync(nameof(ThePickedZoom_IsKeptAfterARestart_AndUntilThenItFollowsTheSystem));
        Assert.Equal(1.0, Scale(first));

        await using var larger = await first.RestartAsync(textScale: 1.6); // the text got larger in the system meanwhile
        Assert.Equal(1.5, Scale(larger));
        larger.PressKey(Key.OemPlus, PhysicalKey.Equal, RawInputModifiers.Control);

        await using var picked = await larger.RestartAsync(textScale: 1.6);
        Assert.Equal(1.75, Scale(picked));
        picked.PressKey(Key.OemMinus, PhysicalKey.Minus, RawInputModifiers.Control); // back to what the system says

        await using var last = await picked.RestartAsync();
        Assert.Equal(1.0, Scale(last));
    }

    [AvaloniaTheory]
    [InlineData(1.5, "cs")]
    [InlineData(2.0, "cs")]
    [InlineData(2.0, "en")]
    [InlineData(2.0, "pl")]
    public async Task AtLargeZoom_EveryButtonStaysInsideTheWindow(double zoom, string language)
    {
        await using var ui = await UiSession.StartAsync(
            $"{nameof(AtLargeZoom_EveryButtonStaysInsideTheWindow)}-{zoom}-{language}", language);
        await ui.ConnectAsync(FirstPen(ui));
        await WaitForMatchedPen(ui, Doprava, Loc.Get("BadgeOnPen"));
        ui.Host.MainViewModel.Zoom = zoom;

        // Inside the window is not enough: a crowded page header clips its last button at the edge of the page
        // and squeezes the heading to nothing.
        foreach (var page in new[] { AppPage.Library, AppPage.Pen })
        {
            ui.Show(page);
            ui.Screenshot($"zoom-{page}");
            Control panel = page == AppPage.Library ? ui.Single<CatalogPanel>() : ui.Single<PenPanel>();

            // What scrolls may be above or below the visible part, but never cut off at the side.
            var window = new Rect(ui.Window.ClientSize);
            var outside = Interactive(ui.Window)
                .Where(c => c is not ListBoxItem)
                .Where(c => c.TransformToVisual(ui.Window) is { } m
                            && new Rect(c.Bounds.Size).TransformToAABB(m) is var bounds
                            && (IsScrolled(c) ? bounds.Left < 0 || bounds.Right > window.Right : !window.Contains(bounds)))
                .Select(Describe).ToList();
            Assert.True(outside.Count == 0, string.Join(Environment.NewLine, outside));

            var list = panel.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.FindAncestorOfType<TextBox>() is null);
            Assert.True(list.Bounds.Height >= 60, $"{page}: only {list.Bounds.Height:0} px left for the books");

            var area = new Rect(panel.Bounds.Size).Inflate(1);
            var clippedByPanel = Interactive(panel)
                .Where(c => c is not ListBoxItem && !IsScrolled(c))
                .Where(c => c.TransformToVisual(panel) is { } m && !area.Contains(new Rect(c.Bounds.Size).TransformToAABB(m)))
                .Select(Describe).ToList();
            Assert.True(clippedByPanel.Count == 0, string.Join(Environment.NewLine, clippedByPanel));
            var heading = panel.GetVisualDescendants().OfType<TextBlock>().First(t => t.Classes.Contains("h1"));
            Assert.False(heading.TextLayout.TextLines.Any(l => l.HasCollapsed),
                $"Heading '{heading.Text}' is cut to {heading.Bounds.Width:0} px");
            AssertNoTextIsClipped(ui);
        }
    }

    /// <summary>A display set to 1024 points, or a window made smaller, at 200 %.</summary>
    [AvaloniaTheory]
    [InlineData("cs")]
    [InlineData("pl")]
    public async Task InANarrowWindow_EveryPanelFits_AndSaysItsNameToAScreenReader(string language)
    {
        await using var ui = await UiSession.StartAsync(
            $"{nameof(InANarrowWindow_EveryPanelFits_AndSaysItsNameToAScreenReader)}-{language}", language, width: 1008);
        var pen = FirstPen(ui);
        Directory.CreateDirectory(pen.PathOf("Rec"));
        pen.WithFile("Rec/Rec301.wav", Fakes.FakeSoundTools.Tone(TimeSpan.FromSeconds(2), 0.1));
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, Doprava, Loc.Get("BadgeOnPen"));
        await ui.Host.Backups.CreateAsync(pen.Root, "doprava_1001.bnl", new Core.Backups.BackupInfo(Atlas, "ALBI", Core.Backups.BackupReason.Deleted),
            null, CancellationToken.None);
        ui.Show(AppPage.Sounds);
        await ui.WaitUntil(() => ui.Host.Sounds!.CanReadPen, "sounds read");
        var overlay = ui.Host.MainViewModel.Overlay;
        ui.Host.MainViewModel.Zoom = 2;
        var source = Path.GetFullPath(Path.Combine(ui.Paths.Root, "..", "Lednice.m4a"));
        await File.WriteAllTextAsync(source, "a voice");

        (Type View, string Name, Action Open)[] panels =
        [
            (typeof(BackupsView), Loc.Get("BackupsTitle"), () => ui.Host.Pen.ShowBackupsCommand.Execute(null)),
            (typeof(AboutView), Loc.Get("AboutTitle"), () => ui.Host.MainViewModel.AboutCommand.Execute(null)),
            (typeof(ProblemReportView), Loc.Get("ReportTitle"), () => ui.Host.ShowProblemReport(ProblemReportKind.UserReport)),
            (typeof(SoundRecorderView), "REC302", () => ui.Host.Sounds!.Stickers[1].OpenCommand.Execute(null)),
            (typeof(SoundDetailView), "REC301", () => ui.Host.Sounds!.Stickers[0].OpenCommand.Execute(null)),
            (typeof(SoundEditorView), Loc.Get("SoundNew"), () => ui.Host.Sounds!.Add([source])),
            (typeof(ConfirmDialog), "Title", () => _ = overlay.ConfirmAsync("Title", "Text of the question", "OK")),
        ];
        foreach (var (type, name, open) in panels)
        {
            open();
            await ui.WaitUntil(() => ui.Visible<UserControl>().Any(v => v.GetType() == type), type.Name);
            await ui.WaitUntil(() => overlay.Panel is not SoundEditorViewModel { IsPreparing: true }, "sound prepared");
            var view = ui.Visible<UserControl>().Single(v => v.GetType() == type);
            ui.Screenshot(type.Name);

            var outside = Interactive(view).Where(c => c.TransformToVisual(ui.Window) is { } m
                    && new Rect(c.Bounds.Size).TransformToAABB(m) is var bounds && (bounds.Left < 0 || bounds.Right > ui.Window.Bounds.Width))
                .Select(Describe).ToList();
            Assert.True(outside.Count == 0, $"{type.Name}: {string.Join(Environment.NewLine, outside)}");
            var peer = ControlAutomationPeer.CreatePeerForElement(view);
            Assert.Equal((name, true), (peer.GetName(), peer.IsControlElement()));

            if (overlay.HasDialog)
            {
                var safe = view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "CancelButton");
                Assert.Equal("Text of the question", ControlAutomationPeer.CreatePeerForElement(safe).GetHelpText());
                overlay.Dialog!.Cancel();
            }
            overlay.ClosePanel();
            await ui.WaitUntil(() => !overlay.IsOpen, "closed");
        }
        var navigation = ui.Visible<StackPanel>().Single(p => AutomationProperties.GetName(p) == Loc.Get("A11yNavigation"));
        Assert.True(ControlAutomationPeer.CreatePeerForElement(navigation).IsControlElement());
    }

    private static bool IsScrolled(Control control) =>
        control.GetVisualAncestors().OfType<ScrollViewer>().Any();

    /// <summary>
    /// Text without an ellipsis must not be cut off silently (trimmed text has the full version in a tooltip
    /// and in the row name).
    /// </summary>
    private static void AssertNoTextIsClipped(UiSession ui)
    {
        var clipped = ui.Window.GetVisualDescendants().OfType<TextBlock>()
            .Where(t => t.IsEffectivelyVisible && t.TemplatedParent is null && t.TextTrimming == TextTrimming.None
                        // Not the space at the end of a wrapped line, which may hang over.
                        && !string.IsNullOrEmpty(t.Text) && t.TextLayout.Width > t.Bounds.Width + 1)
            .Select(t => $"'{t.Text}' {t.TextLayout.Width:0} > {t.Bounds.Width:0}").ToList();
        Assert.True(clipped.Count == 0, string.Join(Environment.NewLine, clipped));
    }

    // ---- full titles ----

    [AvaloniaFact]
    public async Task KeyboardFocusOnATrimmedRow_ShowsTheFullTitle_UntilEscOrLeaving()
    {
        await using var ui = await UiSession.StartAsync(nameof(KeyboardFocusOnATrimmedRow_ShowsTheFullTitle_UntilEscOrLeaving));
        var atlas = ui.CatalogRow(Atlas);
        var tipOwner = atlas.GetVisualDescendants().OfType<StackPanel>().First(c => ToolTip.GetTip(c) is not null);

        ui.FocusRow(atlas);
        Assert.True(ToolTip.GetIsOpen(tipOwner), "full title shown for the trimmed row");
        ui.Screenshot("tip");

        ui.PressKey(Key.Escape, PhysicalKey.Escape);
        Assert.False(ToolTip.GetIsOpen(tipOwner));
        Assert.Same(atlas, ui.Focused);

        // A short title fits, so its row shows nothing extra.
        var doprava = ui.CatalogRow(Doprava);
        ui.FocusRow(doprava);
        Assert.DoesNotContain(doprava.GetVisualDescendants().OfType<Control>(), ToolTip.GetIsOpen);

        ui.FocusRow(atlas);
        Assert.True(ToolTip.GetIsOpen(tipOwner));
        ui.FocusRow(doprava);
        Assert.False(ToolTip.GetIsOpen(tipOwner), "leaving the row hides it");
    }

    // ---- target size ----

    [AvaloniaFact]
    public async Task EveryControl_IsAtLeast24PixelsSquare()
    {
        await using var ui = await UiSession.StartAsync(nameof(EveryControl_IsAtLeast24PixelsSquare));
        await ui.ConnectAsync(FirstPen(ui));
        await WaitForMatchedPen(ui, Doprava, "V tužce");
        var small = new List<string>();
        Collect(small, ui, "main window");

        var file = (PenFileViewModel)ui.PenRow("neznama.bnl").DataContext!;
        file.DeleteCommand.Execute(null);
        await ui.WaitUntil(() => ui.Dialog is not null, "confirmation shown");
        Collect(small, ui, "confirmation");
        ui.ConfirmDialog(confirm: true);
        await ui.WaitUntil(() => ui.Host.MainViewModel.Transfers.HasMessage, "result shown");
        Collect(small, ui, "transfer result");

        ui.Host.MainViewModel.Pen.ShowBackupsCommand.Execute(null);
        await ui.WaitUntil(() => ui.Window.GetVisualDescendants().OfType<BackupsView>().Any(v => v.IsEffectivelyVisible),
            "backups shown");
        Collect(small, ui, "backups");

        Assert.True(small.Count == 0, string.Join(Environment.NewLine, small));
    }

    private static void Collect(List<string> small, UiSession ui, string where)
    {
        Dispatcher();
        small.AddRange(Interactive(ui.Window)
            .Where(c => c is not ListBoxItem && (c.Bounds.Width < 24 || c.Bounds.Height < 24))
            .Select(c => $"{where}: {Describe(c)}"));
    }

    // ---- helpers ----

    private static void Dispatcher() => Avalonia.Threading.Dispatcher.UIThread.RunJobs();

    private static IEnumerable<Control> Interactive(Visual root) =>
        root.GetVisualDescendants().OfType<Control>()
            .Where(c => c.IsEffectivelyVisible && c.TemplatedParent is null
                        && c is Button or ToggleButton or ComboBox or TextBox or GridSplitter or ListBoxItem);

    private static string Describe(Control c) =>
        $"{c.GetType().Name} '{AutomationProperties.GetName(c)}' {c.Bounds.Width:0}x{c.Bounds.Height:0}";

    private static double Scale(UiSession ui) =>
        ((ScaleTransform)ui.Window.FindControl<LayoutTransformControl>("ZoomHost")!.LayoutTransform!).ScaleX;

    private static TextBlock StatusLine<TPanel>(UiSession ui) where TPanel : Visual =>
        ui.PageOf<TPanel>().GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "PageStatus");

    private static TextBlock Named(UiSession ui, string name) =>
        ui.Window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == name);
}
