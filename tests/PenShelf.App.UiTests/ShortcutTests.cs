using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using PenShelf.App.UiTests.Fakes;
using PenShelf.App.ViewModels;
using PenShelf.App.Views;
using static PenShelf.App.UiTests.Fakes.TestCatalog;
using static PenShelf.App.UiTests.MainWindowTests;

namespace PenShelf.App.UiTests;

/// <summary>Shortcuts of the whole window; on a Mac the same commands sit in the menu bar with ⌘.</summary>
public sealed class ShortcutTests
{
    private const RawInputModifiers Ctrl = RawInputModifiers.Control;

    private static async Task<UiSession> StartAsync(string name)
    {
        var ui = await UiSession.StartAsync(name);
        var pen = FirstPen(ui);
        Directory.CreateDirectory(pen.PathOf("Rec"));
        await ui.ConnectAsync(pen.WithFile("Rec/Rec301.wav", FakeSoundTools.Tone(TimeSpan.FromSeconds(2), 0.1)));
        await WaitForMatchedPen(ui, Doprava, "V tužce");
        return ui;
    }

    private static T Named<T>(UiSession ui, string name) where T : Control =>
        ui.Window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name && c.IsEffectivelyVisible);

    private static async Task AskToDeleteAsync(UiSession ui)
    {
        ui.FocusRow(ui.PenRow("doprava_1001.bnl"));
        ui.PressKey(Key.Delete, PhysicalKey.Delete);
        await ui.WaitUntil(() => ui.Dialog is not null, "asks first");
        await ui.SettleAsync();
    }

    [AvaloniaTheory]
    [InlineData(RawInputModifiers.Control)]
    [InlineData(RawInputModifiers.Meta)]
    public async Task EnterWithCommand_ConfirmsTheDeletion_ButEnterAloneDoesNot(RawInputModifiers command)
    {
        await using var ui = await StartAsync($"{nameof(EnterWithCommand_ConfirmsTheDeletion_ButEnterAloneDoesNot)}-{command}");
        await AskToDeleteAsync(ui);
        // The keys are written on the buttons, but a screen reader says only what the button does.
        Assert.True(ui.ShowsText("esc"));
        Assert.True(ui.ShowsText(OperatingSystem.IsMacOS() ? "⌘↩" : "Ctrl+Enter"));
        Assert.Equal(["Zrušit", "Smazat"], new[] { "CancelButton", "ConfirmButton" }
            .Select(n => ControlAutomationPeer.CreatePeerForElement(Named<Button>(ui, n)).GetName()));
        ui.PressKey(Key.Enter, PhysicalKey.Enter);
        await ui.WaitUntil(() => ui.Dialog is null, "answered");
        Assert.Contains("doprava_1001.bnl", ui.PenFileNames());
        Assert.Empty(ui.Host.Backups.List());

        await AskToDeleteAsync(ui);
        ui.PressKey(Key.Enter, PhysicalKey.Enter, command);
        await ui.WaitUntil(() => !ui.PenFileNames().Contains("doprava_1001.bnl"), "deleted");
        Assert.Null(ui.Dialog);
    }

    [AvaloniaTheory]
    [InlineData(Key.Delete, RawInputModifiers.None)]
    [InlineData(Key.Back, RawInputModifiers.Meta)]
    public async Task DeleteKey_WorksOnACardOfTheLibrary(Key key, RawInputModifiers modifiers)
    {
        await using var ui = await StartAsync($"{nameof(DeleteKey_WorksOnACardOfTheLibrary)}-{key}");
        void Press() => ui.PressKey(key, key == Key.Back ? PhysicalKey.Backspace : PhysicalKey.Delete, modifiers);

        ui.FocusRow(ui.CatalogRow(VelkaKnihaHer)); // not on the pen
        Press();
        Assert.Null(ui.Dialog);

        ui.FocusRow(ui.CatalogRow(Doprava));
        Press();
        await ui.WaitUntil(() => ui.Dialog is not null, "asks first");
        await ui.SettleAsync();
        ui.PressKey(Key.Enter, PhysicalKey.Enter, Ctrl);
        await ui.WaitUntil(() => ui.CatalogBadge(Doprava) == "Není v tužce", "deleted");
    }

    [AvaloniaFact]
    public async Task DeleteKey_InTheDetailOfASound_ButNotWhileTypingItsName()
    {
        await using var ui = await StartAsync(nameof(DeleteKey_InTheDetailOfASound_ButNotWhileTypingItsName));
        ui.Show(AppPage.Sounds);
        await ui.WaitUntil(() => ui.Host.Sounds!.CanReadPen, "sounds read");
        ui.Host.Sounds!.Stickers[0].OpenCommand.Execute(null);
        await ui.WaitUntil(() => ui.Visible<SoundDetailView>().Any(), "detail open");

        ui.ReplaceText(Named<TextBox>(ui, "TitleBox"), "Babička");
        ui.PressKey(Key.Back, PhysicalKey.Backspace, RawInputModifiers.Meta);
        ui.PressKey(Key.Delete, PhysicalKey.Delete);
        Assert.Null(ui.Dialog);

        Named<Button>(ui, "PlayButton").Focus();
        ui.PressKey(Key.Back, PhysicalKey.Backspace, RawInputModifiers.Meta);
        await ui.WaitUntil(() => ui.Dialog is not null, "asks first");
        ui.ConfirmDialog(confirm: true);
        await ui.WaitUntil(() => ui.Host.Sounds!.Stickers[0].IsFree, "deleted");
    }

    [AvaloniaFact]
    public async Task EnterWithCommand_DoesNothingWithoutAQuestion()
    {
        await using var ui = await StartAsync(nameof(EnterWithCommand_DoesNothingWithoutAQuestion));
        ui.FocusRow(ui.PenRow("doprava_1001.bnl"));
        ui.PressKey(Key.Enter, PhysicalKey.Enter, Ctrl);
        Assert.False(ui.Host.MainViewModel.Overlay.IsOpen);
        Assert.Empty(ui.Host.MainViewModel.Transfers.Queue);
    }

    [AvaloniaFact]
    public async Task Undo_BringsTheDeletedBookBack_ButInATextBoxOnlyTheText()
    {
        await using var ui = await StartAsync(nameof(Undo_BringsTheDeletedBookBack_ButInATextBoxOnlyTheText));
        await AskToDeleteAsync(ui);
        ui.PressKey(Key.Enter, PhysicalKey.Enter, Ctrl);
        await ui.WaitUntil(() => ui.Host.MainViewModel.Transfers.CanUndo, "undo offered");

        ui.ReplaceText(ui.PenSearchBox, "zver");
        ui.PressKey(Key.Z, PhysicalKey.Z, Ctrl);
        Assert.NotEqual("zver", ui.PenSearchBox.Text ?? "");
        Assert.True(ui.Host.MainViewModel.Transfers.CanUndo, "the pen is left alone");

        ui.Host.Pen.SearchQuery = "";
        await ui.WaitUntil(() => ui.PenRows().Count > 0, "rows shown");
        ui.FocusRow(ui.PenRows()[0]);
        ui.PressKey(Key.Z, PhysicalKey.Z, Ctrl);
        await ui.WaitUntil(() => ui.PenFileNames().Contains("doprava_1001.bnl"), "book is back");
    }

    [AvaloniaFact]
    public async Task Find_MovesToTheSearchOfThePage()
    {
        await using var ui = await StartAsync(nameof(Find_MovesToTheSearchOfThePage));
        foreach (var (from, to) in new[] { (AppPage.Library, AppPage.Library), (AppPage.Pen, AppPage.Pen), (AppPage.Sounds, AppPage.Library) })
        {
            ui.Show(from);
            ui.PressKey(Key.F, PhysicalKey.F, Ctrl);
            await ui.WaitUntil(() => ui.Focused is TextBox { Name: "SearchBox" }, $"search from {from}");
            Assert.Equal(to, ui.Host.MainViewModel.Page);
            Assert.Same(to == AppPage.Pen ? ui.PenSearchBox : ui.SearchBox, ui.Focused);
        }
        ui.Type("dopr");
        await ui.WaitUntil(() => ui.CatalogTitles().SequenceEqual([Doprava]), "filtered");
    }

    [AvaloniaFact]
    public async Task NewSound_FromTheMicrophoneToThePen_WithoutTheMouse()
    {
        await using var ui = await StartAsync(nameof(NewSound_FromTheMicrophoneToThePen_WithoutTheMouse));

        ui.PressKey(Key.N, PhysicalKey.N, Ctrl);
        await ui.WaitUntil(() => ui.Focused?.Name == "RecordButton", "microphone ready");
        Assert.False(ui.Microphone.IsOn);
        ui.PressKey(Key.Enter, PhysicalKey.Enter);
        await ui.WaitUntil(() => ui.Microphone.IsOn, "records");
        ui.PressKey(Key.Enter, PhysicalKey.Enter);
        await ui.WaitUntil(() => ui.Focused?.Name == "TitleBox"
            && ui.Host.MainViewModel.Overlay.Panel is SoundEditorViewModel { IsPreparing: false }, "asks for the name");
        ui.Type("Pes a kočka"); // the space belongs to the text
        ui.PressKey(Key.Enter, PhysicalKey.Enter);

        await ui.WaitUntil(() => ui.Host.Sounds!.Stickers[1] is { Title: "Pes a kočka", IsBusy: false }, "on the first free sticker");
        Assert.Equal(AppPage.Sounds, ui.Host.MainViewModel.Page);
    }

    [AvaloniaFact]
    public async Task SoundFromAFile_AlsoWhenTheMicrophoneIsOffered()
    {
        await using var ui = await StartAsync(nameof(SoundFromAFile_AlsoWhenTheMicrophoneIsOffered));
        ui.PressKey(Key.O, PhysicalKey.O, Ctrl); // changed their mind: nothing was chosen
        Assert.Equal((1, false), (ui.Shell.Picks, ui.Host.MainViewModel.Overlay.IsOpen));

        ui.PressKey(Key.N, PhysicalKey.N, Ctrl);
        await ui.WaitUntil(() => ui.Visible<SoundRecorderView>().Any(), "microphone offered");
        var file = Path.GetFullPath(Path.Combine(ui.Paths.Root, "..", "Lednice.m4a"));
        await File.WriteAllTextAsync(file, "a voice");
        ui.Shell.FilesToPick = [file];
        ui.PressKey(Key.O, PhysicalKey.O, Ctrl);
        await ui.WaitUntil(() => ui.Host.MainViewModel.Overlay.Panel is SoundEditorViewModel { Title: "Lednice" }, "file taken");

        // What is being written must not be lost by a wrong key.
        ui.PressKey(Key.N, PhysicalKey.N, Ctrl);
        ui.PressKey(Key.O, PhysicalKey.O, Ctrl);
        Assert.IsType<SoundEditorViewModel>(ui.Host.MainViewModel.Overlay.Panel);
        Assert.Equal(2, ui.Shell.Picks);
    }

    [AvaloniaFact]
    public async Task SpaceBar_PlaysAndStopsTheSelectedSound()
    {
        await using var ui = await StartAsync(nameof(SpaceBar_PlaysAndStopsTheSelectedSound));
        ui.Show(AppPage.Sounds);
        await ui.WaitUntil(() => ui.Host.Sounds!.CanReadPen, "sounds read");
        ui.FocusRow(ui.Window.GetVisualDescendants().OfType<ListBoxItem>()
            .Single(i => i.IsEffectivelyVisible && i.DataContext is SoundItemViewModel { Number: 301 }));

        ui.PressKey(Key.Space, PhysicalKey.Space);
        await ui.WaitUntil(() => ui.SoundTools.Playing is not null, "plays");
        ui.PressKey(Key.Space, PhysicalKey.Space);
        await ui.WaitUntil(() => ui.SoundTools.Playing is null, "stopped");
        Assert.False(ui.Host.MainViewModel.Overlay.IsOpen);
    }

    [AvaloniaFact]
    public async Task UpdateAll_AndCancel()
    {
        await using var ui = await StartAsync(nameof(UpdateAll_AndCancel));
        Assert.True(ui.Host.Catalog.UpdateAllCommand.CanExecute(null));
        ui.Server.HoldBooks = true;

        ui.PressKey(Key.U, PhysicalKey.U, Ctrl | RawInputModifiers.Shift);
        await ui.WaitUntil(() => ui.Host.MainViewModel.Transfers.HasActive, "updating");
        ui.PressKey(Key.OemPeriod, PhysicalKey.Period, Ctrl);

        await ui.WaitUntil(() => !ui.Host.MainViewModel.Transfers.HasActive, "canceled");
        Assert.Empty(ui.Host.Backups.List());
    }

    [AvaloniaFact]
    public async Task MenuBar_HasEveryShortcutOnce_AndAlwaysWithCommand()
    {
        await using var ui = await StartAsync(nameof(MenuBar_HasEveryShortcutOnce_AndAlwaysWithCommand));
        MacMenu.Install(Application.Current!, ui.Window, ui.Host.MainViewModel);

        var items = NativeMenu.GetMenu(ui.Window)!.Items.OfType<NativeMenuItem>().SelectMany(g => g.Menu!.Items.OfType<NativeMenuItem>()).ToList();
        var shortcuts = items.Select(i => i.Gesture).OfType<KeyGesture>().ToList();

        Assert.All(shortcuts, g => Assert.True(g.KeyModifiers.HasFlag(KeyModifiers.Meta), g.ToString()));
        Assert.Equal(shortcuts.Count, shortcuts.Distinct().Count());
        Assert.All(new[] { Key.N, Key.O, Key.Z, Key.F, Key.U, Key.OemPeriod, Key.E, Key.B, Key.W, Key.M },
            key => Assert.Contains(shortcuts, g => g.Key == key));
        Assert.All(items, i => Assert.False(string.IsNullOrWhiteSpace(i.Header)));
        NativeMenu.SetMenu(Application.Current!, null!);
    }

    [AvaloniaFact]
    public async Task MenuBar_ClosesWhatIsOnTop_AndTheWindowOnlyWhenNothingIsLost()
    {
        await using var ui = await StartAsync(nameof(MenuBar_ClosesWhatIsOnTop_AndTheWindowOnlyWhenNothingIsLost));
        MacMenu.Install(Application.Current!, ui.Window, ui.Host.MainViewModel);
        NativeMenu.SetMenu(Application.Current!, null!);
        void Choose(string header) => NativeMenu.GetMenu(ui.Window)!.Items.OfType<NativeMenuItem>()
            .SelectMany(g => g.Menu!.Items.OfType<NativeMenuItem>()).Single(i => i.Header == header).Command!.Execute(null);
        var closed = false;
        ui.Window.Closed += (_, _) => closed = true;

        Choose("Minimalizovat");
        Assert.Equal(WindowState.Minimized, ui.Window.WindowState);
        ui.Window.WindowState = WindowState.Normal;

        ui.Host.Pen.ShowBackupsCommand.Execute(null);
        await ui.WaitUntil(() => ui.BackupsPanel is not null, "backups open");
        Choose("Zavřít okno");
        await ui.WaitUntil(() => ui.BackupsPanel is null, "only the panel closed");

        ui.Server.HoldBooks = true;
        ui.Click(ui.ButtonWithText("Nahrát", ui.CatalogRow(VelkaKnihaHer)));
        await ui.WaitUntil(() => ui.Host.MainViewModel.Transfers.HasActive, "uploading");
        Choose("Zavřít okno");
        await ui.WaitUntil(() => ui.Dialog is not null, "asks first");
        Choose("Zavřít okno"); // the question is on top now
        await ui.WaitUntil(() => ui.Dialog is null, "stays");
        Assert.False(closed);

        ui.PressKey(Key.OemPeriod, PhysicalKey.Period, Ctrl);
        await ui.WaitUntil(() => !ui.Host.MainViewModel.Transfers.HasActive, "canceled");
        Choose("Zavřít okno");
        await ui.WaitUntil(() => closed, "window closed");
    }

    [AvaloniaFact]
    public async Task NumbersWithCtrl_SwitchThePages()
    {
        await using var ui = await StartAsync(nameof(NumbersWithCtrl_SwitchThePages));
        foreach (var (key, physical, page) in new[]
                 {
                     (Key.D2, PhysicalKey.Digit2, AppPage.Pen), (Key.D3, PhysicalKey.Digit3, AppPage.Sounds),
                     (Key.D1, PhysicalKey.Digit1, AppPage.Library),
                 })
        {
            ui.PressKey(key, physical, Ctrl);
            Assert.Equal(page, ui.Host.MainViewModel.Page);
        }
    }

    [AvaloniaFact]
    public async Task Backups_DoNotThrowAwayARecording()
    {
        await using var ui = await StartAsync(nameof(Backups_DoNotThrowAwayARecording));
        ui.PressKey(Key.N, PhysicalKey.N, Ctrl);
        await ui.WaitUntil(() => ui.Visible<SoundRecorderView>().Any(), "recorder open");
        ui.Click(Named<Button>(ui, "RecordButton"));
        await ui.WaitUntil(() => ui.Microphone.IsOn, "records");

        ui.PressKey(Key.B, PhysicalKey.B, Ctrl);

        await ui.SettleAsync();
        Assert.True(ui.Microphone.IsOn);
        Assert.True(ui.Visible<SoundRecorderView>().Any());
    }

    [Theory]
    [InlineData(2560, 1392, 1.0, 1180, 800)] // room enough
    [InlineData(1366, 728, 1.0, 1180, 688)]
    [InlineData(1920, 1032, 1.5, 1180, 648)]
    [InlineData(1920, 1032, 2.0, 944, 480)] // never below the smallest size
    public void Window_IsNotLargerThanTheScreen(int width, int height, double scaling, double expectedWidth, double expectedHeight) =>
        Assert.Equal(new Size(expectedWidth, expectedHeight),
            MainWindow.Fit(new Size(1180, 800), new Size(720, 480), new PixelSize(width, height), scaling));
}
