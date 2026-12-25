using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PenShelf.App.Diagnostics;
using PenShelf.App.Localization;
using PenShelf.App.UiTests.Fakes;
using PenShelf.App.ViewModels;
using PenShelf.App.Views;
using static PenShelf.App.UiTests.Fakes.TestCatalog;
using static PenShelf.App.UiTests.MainWindowTests;
using static PenShelf.App.UiTests.ResultsTests;

namespace PenShelf.App.UiTests;

/// <summary>
/// The smallest windows, and bigger ones at 200 %: everything can be read and used there as well, with the mouse and without it
/// (WCAG 1.4.4, 1.4.10, 2.1.1). See also <see cref="ResultsTests"/>.
/// </summary>
public sealed class SmallWindowTests
{
    private static async Task ResizeAsync(UiSession ui, int width, int height, double zoom)
    {
        (ui.Window.Width, ui.Window.Height) = (width, height);
        ui.Host.MainViewModel.Zoom = zoom;
        await ui.SettleAsync();
    }

    /// <summary>The part of it that can be seen, from 0 to 1.</summary>
    private static double Seen(Control control)
    {
        var shown = control.GetTransformedBounds()!.Value;
        var whole = shown.Bounds.TransformToAABB(shown.Transform);
        return Math.Max(0, shown.Clip.Intersect(whole).Height) / whole.Height;
    }

    [AvaloniaTheory]
    [InlineData("cs")]
    [InlineData("pl")]
    [InlineData("en")]
    public async Task EveryPanel_CanBeUsed(string language)
    {
        await using var ui = await UiSession.StartAsync($"{nameof(EveryPanel_CanBeUsed)}-{language}", language);
        var pen = FirstPen(ui);
        Directory.CreateDirectory(pen.PathOf("Rec"));
        pen.WithFile("Rec/Rec301.wav", FakeSoundTools.Tone(TimeSpan.FromSeconds(2), 0.1));
        await ui.ConnectAsync(pen);
        for (var i = 0; i < 12; i++) await BackUpAsync(ui, pen, $"kniha{i:00}.bnl", $"Knížka {i:00}");
        ui.Show(AppPage.Sounds);
        await ui.WaitUntil(() => ui.Host.Sounds!.CanReadPen, "sounds read");
        var overlay = ui.Host.MainViewModel.Overlay;
        var source = Path.GetFullPath(Path.Combine(ui.Paths.Root, "..", "Lednice.m4a"));
        await File.WriteAllTextAsync(source, "a voice");
        (Type View, Action Open)[] panels =
        [
            (typeof(BackupsView), () => ui.Host.Pen.ShowBackupsCommand.Execute(null)),
            (typeof(AboutView), () => ui.Host.MainViewModel.AboutCommand.Execute(null)),
            (typeof(ProblemReportView), () => ui.Host.ShowProblemReport(ProblemReportKind.UserReport)),
            (typeof(SoundRecorderView), () => Item(ui, 304).OpenCommand.Execute(null)),
            (typeof(SoundDetailView), () => Item(ui, 301).OpenCommand.Execute(null)),
            (typeof(SoundEditorView), () => ui.Host.Sounds!.Add([source])),
            (typeof(ConfirmDialog), () => _ = AskAsync(ui)),
        ];
        foreach (var (width, height, zoom) in new[] { (720, 480, 1.0), (720, 480, 2.0), (944, 480, 2.0), (1180, 800, 2.0) })
        {
            await ResizeAsync(ui, width, height, zoom);
            foreach (var (type, open) in panels)
            {
                open();
                Control? View() => ui.Visible<UserControl>().SingleOrDefault(v => v.GetType() == type);
                await ui.WaitUntil(() => View() is not null && overlay.Panel is not SoundEditorViewModel { IsPreparing: true }, type.Name);
                await ui.SettleAsync();
                ui.Screenshot($"{type.Name}-{width}x{height}-{zoom}");
                foreach (var control in View()!.GetVisualDescendants().OfType<Control>()
                    .Where(c => c.IsEffectivelyVisible && c.IsEffectivelyEnabled && c.TemplatedParent is null && c is Button or ToggleButton or ComboBox or TextBox).ToList())
                {
                    control.BringIntoView();
                    for (var i = 0; i < 3; i++)
                    {
                        Dispatcher.UIThread.RunJobs();
                        AvaloniaHeadlessPlatform.ForceRenderTimerTick(); // only then a click finds it there
                    }
                    if (control is not TextBox { Name: "ReportBox" }) AssertWhole(ui, control); // that one scrolls by itself
                    AssertReachable(ui, control);
                }
                if (overlay.HasDialog) overlay.Dialog!.Cancel();
                overlay.ClosePanel();
                await ui.WaitUntil(() => !overlay.IsOpen, "closed");
            }
        }
    }

    /// <summary>Next to the texts there was no room for a single row.</summary>
    [AvaloniaFact]
    public async Task TheBackups_ShowWholeRows()
    {
        await using var ui = await UiSession.StartAsync(nameof(TheBackups_ShowWholeRows));
        var pen = FirstPen(ui);
        await ui.ConnectAsync(pen);
        for (var i = 0; i < 12; i++) await BackUpAsync(ui, pen, $"kniha{i:00}.bnl", $"Knížka {i:00}");
        await ResizeAsync(ui, 720, 480, 2);
        await ui.OpenBackupsAsync();
        await ui.SettleAsync();
        Assert.True(Seen(ui.BackupRows().OrderBy(r => Place(ui, r).Y).First()) > 0.99);
    }

    private static Task<bool> AskAsync(UiSession ui) => ui.Host.MainViewModel.Overlay.ConfirmAsync(Loc.Get("BackupsDeleteAllTitle"),
        Loc.Format("BackupsDeleteAllText", 12, "1,5 GB") + " " + Loc.Format("BackupsDeleteAllSounds", 3) + " " + Loc.Format("BackupsDeleteAllSounds", 3), Loc.Get("BackupsDeleteAllConfirm"), true);

    /// <summary>The question says at its end that the user's own recordings are among the backups.</summary>
    [AvaloniaTheory]
    [InlineData(720, 480, "cs")]
    [InlineData(720, 480, "pl")]
    public async Task ALongQuestion_CanBeReadToTheEnd_WithTheKeyboard(int width, int height, string language)
    {
        await using var ui = await UiSession.StartAsync($"{nameof(ALongQuestion_CanBeReadToTheEnd_WithTheKeyboard)}-{width}-{language}", language);
        await ResizeAsync(ui, width, height, 2);
        var answer = AskAsync(ui);
        await ui.WaitUntil(() => ui.Dialog is not null, "asks");
        await ui.SettleAsync();
        var view = ui.Dialog!.GetVisualDescendants().OfType<ScrollViewer>().First();
        var hidden = view.Extent.Height - view.Viewport.Height;
        Assert.True(hidden > 1, "nothing to scroll");
        async Task<double> PressAsync(Key key, PhysicalKey physical)
        {
            ui.PressKey(key, physical);
            await ui.SettleAsync();
            return view.Offset.Y;
        }

        Assert.True(await PressAsync(Key.Down, PhysicalKey.ArrowDown) > 0);
        Assert.Equal(hidden, await PressAsync(Key.End, PhysicalKey.End), 1.0);
        ui.Screenshot("end");
        Assert.True(await PressAsync(Key.Up, PhysicalKey.ArrowUp) < hidden);
        Assert.Equal(0, await PressAsync(Key.Home, PhysicalKey.Home));
        Assert.True(await PressAsync(Key.PageDown, PhysicalKey.PageDown) > 0);
        Assert.Equal(0, await PressAsync(Key.PageUp, PhysicalKey.PageUp));
        Assert.Equal("CancelButton", ui.Focused?.Name);
        ui.PressKey(Key.Enter, PhysicalKey.Enter);
        Assert.False(await answer);
    }

    /// <summary>The microphone was unplugged during the second take. The panel says so, and that the first one is still there.</summary>
    [AvaloniaTheory]
    [InlineData(1180, 800, 2.0, "cs")]
    [InlineData(944, 480, 2.0, "cs")]
    [InlineData(944, 480, 2.0, "pl")]
    [InlineData(944, 480, 2.0, "en")]
    [InlineData(720, 480, 1.5, "cs")]
    public async Task WhatHappenedToTheRecording_IsSeenAtOnce(int width, int height, double zoom, string language)
    {
        await using var ui = await UiSession.StartAsync($"{nameof(WhatHappenedToTheRecording_IsSeenAtOnce)}-{width}x{height}-{zoom}-{language}", language);
        await ui.ConnectAsync(FirstPen(ui));
        ui.Show(AppPage.Sounds);
        await ui.WaitUntil(() => ui.Host.Sounds!.CanReadPen, "sounds read");
        bool IsPrepared() => ui.Host.MainViewModel.Overlay.Panel is SoundEditorViewModel { IsPreparing: false };
        Item(ui, 304).OpenCommand.Execute(null);
        await ui.WaitUntil(() => ui.Visible<SoundRecorderView>().Any(), "recorder open");
        ui.Click(Named<Button>(ui, "RecordButton"));
        await ui.WaitUntil(() => ui.Microphone.IsOn, "records");
        ui.Click(Named<Button>(ui, "RecordButton"));
        await ui.WaitUntil(IsPrepared, "prepared");
        await ResizeAsync(ui, width, height, zoom);
        ui.Click(Named<Button>(ui, "AgainButton"));
        await ui.WaitUntil(() => ui.Visible<SoundRecorderView>().Any(), "recorder open");
        await ui.SettleAsync();
        ui.PressKey(Key.Enter, PhysicalKey.Enter);
        await ui.WaitUntil(() => ui.Microphone.IsOn, "records");

        ui.Microphone.IsStuck = true;
        await ui.WaitUntil(IsPrepared, "ended by itself");
        await ui.SettleAsync();
        ui.Screenshot("warning");
        foreach (var name in new[] { "WarningText", "KeptText" }) Assert.True(Seen(Named<TextBlock>(ui, name)) > 0.99, $"{name} is seen only from {Seen(Named<TextBlock>(ui, name)):P0}");
    }

    /// <summary>The state and the button took all of the row, and nobody could tell which book it was.</summary>
    [AvaloniaTheory]
    [InlineData(1180, 800, 2.0)]
    [InlineData(1000, 700, 1.75)]
    [InlineData(720, 480, 1.0)]
    public async Task EveryFileOnThePen_HasATitleThatCanBeRead(int width, int height, double zoom)
    {
        await using var ui = await UiSession.StartAsync($"{nameof(EveryFileOnThePen_HasATitleThatCanBeRead)}-{width}x{height}-{zoom}");
        await ui.ConnectAsync(FirstPen(ui));
        await WaitForMatchedPen(ui, Zverolekar, "Starší v tužce");
        ui.Show(AppPage.Pen);
        await ResizeAsync(ui, width, height, zoom);
        ui.Screenshot("rows");

        var row = ui.PenRow("Zverolekar.bnl");
        row.BringIntoView();
        await ui.SettleAsync();
        var title = row.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == Zverolekar);
        Assert.False(title.TextLayout.TextLines[0].HasCollapsed);
        foreach (var button in row.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible)) AssertWhole(ui, button);
    }

    [AvaloniaFact]
    public async Task InANarrowWindow_TheSearchFitsIntoThePage()
    {
        await using var ui = await UiSession.StartAsync(nameof(InANarrowWindow_TheSearchFitsIntoThePage));
        await ui.ConnectAsync(FirstPen(ui));
        await WaitForMatchedPen(ui, Zverolekar, "Starší v tužce");
        Assert.Equal(250, ui.SearchBox.Bounds.Width);
        await ResizeAsync(ui, 944, 700, 2);
        AssertWhole(ui, ui.SearchBox);
        ui.Show(AppPage.Pen);
        await ui.SettleAsync();
        AssertWhole(ui, ui.PenSearchBox);
    }

    [AvaloniaFact]
    public async Task KeysThatAPanelNeedsItself_DoNotScrollIt()
    {
        await using var ui = await UiSession.StartAsync(nameof(KeysThatAPanelNeedsItself_DoNotScrollIt));
        await ui.ConnectAsync(FirstPen(ui));
        await WaitForMatchedPen(ui, Zverolekar, "Starší v tužce");
        await ResizeAsync(ui, 944, 480, 2);
        ui.PressKey(Key.N, PhysicalKey.N, RawInputModifiers.Control);
        await ui.WaitUntil(() => ui.Visible<SoundRecorderView>().Any(), "recorder open");
        await ui.SettleAsync();
        ui.PressKey(Key.Enter, PhysicalKey.Enter);
        await ui.WaitUntil(() => ui.Microphone.IsOn, "records");
        ui.PressKey(Key.Enter, PhysicalKey.Enter);
        await ui.WaitUntil(() => ui.Host.MainViewModel.Overlay.Panel is SoundEditorViewModel { IsPreparing: false }, "prepared");
        await ui.SettleAsync();
        var editor = (SoundEditorViewModel)ui.Host.MainViewModel.Overlay.Panel!;
        var target = editor.Target;

        Named<ComboBox>(ui, "TargetPicker").Focus(NavigationMethod.Tab);
        await ui.SettleAsync();
        ui.PressKey(Key.Down, PhysicalKey.ArrowDown);
        await ui.SettleAsync();
        Assert.NotEqual(target, editor.Target);
        Assert.Equal("TargetPicker", ui.Focused?.Name);
    }
}
