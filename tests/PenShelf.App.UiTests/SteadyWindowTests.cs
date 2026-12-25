using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PenShelf.App.UiTests.Fakes;
using PenShelf.App.ViewModels;
using PenShelf.App.Views;
using static PenShelf.App.UiTests.Fakes.TestCatalog;
using static PenShelf.App.UiTests.MainWindowTests;
using static PenShelf.App.UiTests.ResultsTests;

namespace PenShelf.App.UiTests;

/// <summary>
/// Nothing moves away from under the mouse, no click gets lost and nothing that matters is cut off, whatever comes, goes or gets
/// smaller meanwhile. See also <see cref="ResultsTests"/> and <see cref="SmallWindowTests"/>.
/// </summary>
public sealed class SteadyWindowTests
{
    private static async Task ResizeAsync(UiSession ui, int width, int height, double zoom)
    {
        (ui.Window.Width, ui.Window.Height) = (width, height);
        ui.Host.MainViewModel.Zoom = zoom;
        await ui.SettleAsync();
    }

    private static T Any<T>(UiSession ui, string name) where T : Control => ui.Window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
    private static bool IsFolded(UiSession ui) => Named<Border>(ui, "FailureBox").Classes.IndexOf("folded") >= 0;
    private static bool IsShown(UiSession ui, string name) => ui.Visible<Control>().Any(c => c.Name == name);
    private static string FileOf(ListBoxItem row) => ((BackupItemViewModel)row.DataContext!).Entry.FileName;
    private static List<ListBoxItem> Rows(UiSession ui) => ui.BackupRows().OrderBy(r => Place(ui, r).Y).ToList();

    /// <summary>The part of it that can be seen, from 0 to 1.</summary>
    private static double Seen(Control control)
    {
        var shown = control.GetTransformedBounds()!.Value;
        var whole = shown.Bounds.TransformToAABB(shown.Transform);
        return Math.Max(0, shown.Clip.Intersect(whole).Height) / whole.Height;
    }

    private static async Task WorkAsync(int milliseconds)
    {
        for (var since = Stopwatch.StartNew(); since.ElapsedMilliseconds < milliseconds;)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            await Task.Delay(10);
        }
    }

    private static void ClickAt(UiSession ui, Point point)
    {
        ui.Window.MouseDown(point, MouseButton.Left);
        ui.Window.MouseUp(point, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    private static async Task<(UiSession Ui, FakePen Pen)> WithSoundAsync(string name, TestCatalog? catalog = null, FakeEjector? ejector = null)
    {
        var ui = await UiSession.StartAsync(name, catalog: catalog, ejector: ejector);
        var pen = FirstPen(ui);
        Directory.CreateDirectory(pen.PathOf("Rec"));
        pen.WithFile("Rec/Rec301.wav", FakeSoundTools.Tone(TimeSpan.FromSeconds(2), 0.1));
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, VelkaKnihaHer, NotOnPen);
        return (ui, pen);
    }

    private static async Task FailAsync(UiSession ui, string book = VelkaKnihaHer)
    {
        ui.Writer.Failing[ui.Catalog.Book(book).Files[0].FileName] = new IOException("The device is not ready.");
        ui.Host.Pen.Upload(ui.Catalog.Book(book));
        await ui.WaitUntil(() => ui.Host.MainViewModel.Transfers.HasFailure && ui.Host.Pen.IsIdle && ui.Host.Pen.IsSettled, "failed");
        await ui.SettleAsync();
    }

    /// <summary>The panel gets longer because of what it says. There is room above it, but the new text and buttons are cut off.</summary>
    [AvaloniaTheory]
    [InlineData(1180, 800, 1.25)]
    [InlineData(1180, 800, 1.5)]
    [InlineData(720, 480, 1.0)]
    public async Task WhatToDoAboutTheMicrophone_IsSeen(int width, int height, double zoom)
    {
        var (ui, _) = await WithSoundAsync($"{nameof(WhatToDoAboutTheMicrophone_IsSeen)}-{width}-{zoom}");
        await using var session = ui;
        ui.Show(AppPage.Sounds);
        await ui.WaitUntil(() => ui.Host.Sounds!.CanReadPen, "sounds read");
        await ResizeAsync(ui, width, height, zoom);
        ui.Microphone.IsAllowed = false;
        Item(ui, 304).OpenCommand.Execute(null);
        await ui.WaitUntil(() => ui.Visible<SoundRecorderView>().Any(), "recorder open");
        await ui.SettleAsync();
        ui.Click(Named<Button>(ui, "RecordButton"));
        await ui.WaitUntil(() => IsShown(ui, "SettingsButton"), "not allowed");
        await ui.SettleAsync();
        ui.Screenshot("denied");
        var free = Place(ui, ui.Visible<Border>().Single(b => b.Classes.Contains("dialog"))).Top / zoom;
        foreach (var name in width == 720 ? new[] { "SettingsButton" } : ["ProblemText", "SettingsButton", "CancelButton"])
            Assert.True(Seen(Named<Control>(ui, name)) > 0.99, $"{name} is seen from {Seen(Named<Control>(ui, name)):P0}, above the panel {free:0} are free");
    }

    [AvaloniaTheory]
    [InlineData(1180, 800, 1.5)]
    [InlineData(1180, 800, 2.0)]
    [InlineData(720, 480, 1.0)]
    public async Task WhyTheSoundCannotBeSent_IsSeen(int width, int height, double zoom)
    {
        var (ui, pen) = await WithSoundAsync($"{nameof(WhyTheSoundCannotBeSent_IsSeen)}-{width}-{zoom}");
        await using var session = ui;
        ui.Show(AppPage.Sounds);
        await ui.WaitUntil(() => ui.Host.Sounds!.CanReadPen, "sounds read");
        await ResizeAsync(ui, width, height, zoom);
        var source = Path.GetFullPath(Path.Combine(ui.Paths.Root, "..", "Lednice.m4a"));
        await File.WriteAllTextAsync(source, "a voice");
        ui.Host.Sounds!.Add([source]);
        await ui.WaitUntil(() => ui.Host.MainViewModel.Overlay.Panel is SoundEditorViewModel { IsPreparing: false }, "prepared");
        await ui.SettleAsync();
        await ui.DisconnectAsync(pen);
        await ui.WaitUntil(() => IsShown(ui, "ProblemText"), "no pen");
        await ui.SettleAsync();
        ui.Screenshot("nopen");
        var free = Place(ui, ui.Visible<Border>().Single(b => b.Classes.Contains("dialog"))).Top / zoom;
        Assert.True(Seen(Named<Control>(ui, "ProblemText")) > 0.99, $"seen from {Seen(Named<Control>(ui, "ProblemText")):P0}, above the panel {free:0} are free");
    }

    /// <summary>Whoever asks for the whole message next to an open panel sees it, however much room it takes.</summary>
    [AvaloniaTheory]
    [InlineData(1180, 800, 2.0, 301)]
    [InlineData(1180, 800, 1.75, 301)]
    [InlineData(1100, 720, 2.0, 305)]
    public async Task ShowingTheWholeMessage_DoesNotHideIt(int width, int height, double zoom, int sticker)
    {
        var (ui, _) = await WithSoundAsync($"{nameof(ShowingTheWholeMessage_DoesNotHideIt)}-{width}-{zoom}");
        await using var session = ui;
        ui.Show(AppPage.Sounds);
        await ui.WaitUntil(() => ui.Host.Sounds!.CanReadPen, "sounds read");
        ui.Writer.Failing["Rec/Rec304.wav"] = new IOException("The device is not ready.");
        await RecordAsync(ui, 304, "Babička");
        await ui.WaitUntil(() => ui.Host.MainViewModel.Transfers.HasFailure && ui.Host.Pen.IsIdle && ui.Host.Pen.IsSettled, "failed");
        await ResizeAsync(ui, width, height, zoom);
        ui.Click(Named<Button>(ui, "FoldButton")); // it would do so itself after a while
        await ui.SettleAsync();
        Item(ui, sticker).OpenCommand.Execute(null);
        await ui.WaitUntil(() => ui.Host.MainViewModel.Overlay.IsOpen, "open");
        await ui.SettleAsync();
        Assert.True(IsShown(ui, "FailureText"));
        ui.Screenshot("before");

        ui.Click(Named<Button>(ui, "FoldButton"));
        await ui.SettleAsync();
        ui.Screenshot("after");
        Assert.True(IsShown(ui, "FailureText"), "the message is gone");
        Assert.False(IsFolded(ui));

        ui.Click(Named<Button>(ui, "FoldButton"));
        await ui.SettleAsync();
        Assert.True(IsShown(ui, "FailureText"), "the message is gone when it is small again");
        ui.Host.MainViewModel.Overlay.ClosePanel();
        ui.Host.Failed.GiveUp(ui.Host.Failed.All.ToList());
    }

    /// <summary>Ten seconds after a failure the last rows of a list move under the mouse, nobody has touched anything.</summary>
    [AvaloniaTheory]
    [InlineData(1180, 800, 2.0)]
    [InlineData(720, 480, 1.0)]
    public async Task TheEndOfAList_DoesNotMove_WhenTheFailureFolds(int width, int height, double zoom)
    {
        await using var ui = await UiSession.StartAsync($"{nameof(TheEndOfAList_DoesNotMove_WhenTheFailureFolds)}-{width}-{zoom}");
        var pen = FirstPen(ui);
        for (var i = 0; i < 20; i++) pen.WithFile($"soubor{i:00}.bnl", Bytes($"x{i}", 1_000 + i));
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, VelkaKnihaHer, NotOnPen);
        ui.Show(AppPage.Pen);
        await ResizeAsync(ui, width, height, zoom);
        var time = TransferBar.FoldsAfter;
        TransferBar.FoldsAfter = TimeSpan.FromSeconds(4);
        try
        {
            await FailAsync(ui);
            var scroll = ui.PenList.GetVisualDescendants().OfType<ScrollViewer>().First();
            for (var i = 0; i < 3; i++) // a list learns how long it is on the way
            {
                scroll.ScrollToEnd();
                await ui.SettleAsync();
            }
            var row = ui.PenRow("Zverolekar.bnl");
            var shown = row.GetTransformedBounds()!.Value;
            ui.Window.MouseMove(shown.Clip.Intersect(shown.Bounds.TransformToAABB(shown.Transform)).Center);
            Assert.True(row.IsPointerOver);
            var before = Place(ui, row).Y;
            Assert.False(IsFolded(ui));
            await WorkAsync(5_000);
            Assert.True(IsFolded(ui));
            Assert.True(Math.Abs(Place(ui, row).Y - before) < 1.5, $"moved by {Place(ui, row).Y - before:0} px");
            ui.Window.MouseMove(new Point(5, 5));
            await ui.SettleAsync();
            Assert.True(Place(ui, row).Y > before + 5, $"moved only by {Place(ui, row).Y - before:0} px when the mouse is elsewhere");
        }
        finally
        {
            TransferBar.FoldsAfter = time;
        }
    }

    /// <summary>The same with "Undo", when the mouse is over it.</summary>
    [AvaloniaFact]
    public async Task Undo_DoesNotMove_WhenTheFailureBelowItFolds()
    {
        await using var ui = await UiSession.StartAsync(nameof(Undo_DoesNotMove_WhenTheFailureBelowItFolds), catalog: new TestCatalog(more: 30));
        await ui.ConnectAsync(FirstPen(ui));
        await WaitForMatchedPen(ui, VelkaKnihaHer, NotOnPen);
        await ResizeAsync(ui, 1180, 800, 2);
        var time = TransferBar.FoldsAfter;
        TransferBar.FoldsAfter = TimeSpan.FromSeconds(3);
        try
        {
            await FailAsync(ui);
            ui.Host.Pen.Upload(ui.Catalog.Book(Zverolekar));
            await ui.WaitUntil(() => ui.Host.MainViewModel.Transfers.CanUndo && ui.Host.Pen.IsIdle && ui.Host.Pen.IsSettled, "updated");
            var undo = ui.ButtonWithText("Vrátit zpět");
            ui.Hover(undo);
            var before = Place(ui, undo);
            await WorkAsync(4_000);
            Assert.Equal(before, Place(ui, undo));
        }
        finally
        {
            TransferBar.FoldsAfter = time;
        }
    }

    /// <summary>A new backup waits while the mouse is over the list, but a tooltip on the way to the next button ends that.</summary>
    [AvaloniaFact]
    public async Task TheRowsOfTheBackups_DoNotMove_WhenTheMouseCrossesATooltip()
    {
        await using var ui = await UiSession.StartAsync(nameof(TheRowsOfTheBackups_DoNotMove_WhenTheMouseCrossesATooltip));
        var pen = FirstPen(ui);
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, Doprava, "V tužce");
        for (var i = 0; i < 6; i++) await BackUpAsync(ui, pen, $"kniha{i:00}.bnl", $"Knížka {i:00}");
        await BackUpAsync(ui, pen, "neznama.bnl", "Dřívější", Bytes("earlier", 1_500));
        await ui.OpenBackupsAsync();
        await ui.WaitUntil(() => ui.BackupRows().Count > 6, "listed");
        await ui.SettleAsync();
        ui.Click(ui.ButtonWithText("Obnovit", Rows(ui)[0])); // what it replaces gets a backup of its own
        var button = ui.ButtonWithText("Obnovit", Rows(ui)[1]);
        var (wanted, target) = (FileOf(Rows(ui)[3]), Place(ui, ui.ButtonWithText("Obnovit", Rows(ui)[3])).Center);
        ui.Hover(button);
        await ui.WaitUntil(() => ui.Host.Backups.List().Count == 8 && ui.Host.Pen.IsSettled && ToolTip.GetIsOpen(button), "it waits, and the tooltip is open");
        await ui.SettleAsync();

        var from = Place(ui, button).Center;
        for (var i = 1; i <= 16; i++)
        {
            ui.Window.MouseMove(from + (target - from) * i / 16.0);
            await WorkAsync(1);
        }
        ClickAt(ui, target);
        await ui.WaitUntil(() => Directory.GetFiles(pen.Root, "kniha*").Length > 0 && ui.Host.Pen.IsIdle, "restored");
        Assert.Equal([wanted], Directory.GetFiles(pen.Root, "kniha*").Select(f => Path.GetFileName(f)));
    }

    /// <summary>The same when the mouse moves by three pixels during the click: it is lost and all the rows move.</summary>
    [AvaloniaFact]
    public async Task AClickDuringWhichTheMouseMovesALittle_IsNotLost()
    {
        await using var ui = await UiSession.StartAsync(nameof(AClickDuringWhichTheMouseMovesALittle_IsNotLost));
        var pen = FirstPen(ui);
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, Doprava, "V tužce");
        for (var i = 0; i < 6; i++) await BackUpAsync(ui, pen, $"kniha{i:00}.bnl", $"Knížka {i:00}");
        await ui.OpenBackupsAsync();
        await ui.WaitUntil(() => ui.BackupRows().Count > 5, "listed");
        await ui.SettleAsync();
        var (wanted, button) = (FileOf(Rows(ui)[3]), ui.ButtonWithText("Obnovit", Rows(ui)[3]));
        var whole = Place(ui, button);
        var ink = Enumerable.Range(0, (int)whole.Height).Select(y => whole.Top + y + 0.5).Last(y => ui.Window.InputHitTest(new Point(whole.Center.X, y)) is TextBlock);
        var point = new Point(whole.Center.X, ink); // the lower edge of the text
        ui.Window.MouseMove(point);
        await BackUpAsync(ui, pen, "kniha99.bnl", "Knížka 99"); // waits
        await ui.SettleAsync();

        ui.Window.MouseDown(point, MouseButton.Left);
        ui.Window.MouseMove(new Point(point.X, point.Y + 3));
        await WorkAsync(60);
        ui.Window.MouseUp(new Point(point.X, point.Y + 3), MouseButton.Left);
        await WorkAsync(1_000);
        Assert.Equal([wanted], Directory.GetFiles(pen.Root, "kniha*").Select(f => Path.GetFileName(f)));
    }

    /// <summary>Three clicks a second on × of the waiting transfers. That is not a double click all the time.</summary>
    [AvaloniaFact]
    public async Task WaitingTransfers_CanBeCanceledOneAfterAnother()
    {
        await using var ui = await UiSession.StartAsync(nameof(WaitingTransfers_CanBeCanceledOneAfterAnother), catalog: new TestCatalog(more: 24));
        await ui.ConnectAsync(ui.NewPen("pen").WithFile("neznama.bnl", Bytes("unknown", 1_234)));
        await WaitForMatchedPen(ui, "Kniha 000", NotOnPen);
        var writing = new TaskCompletionSource();
        ui.Writer.Hold = _ => writing.Task;
        for (var i = 0; i < 20; i++) ui.Host.Pen.Upload(ui.Catalog.Book($"Kniha {i:000}"));
        var transfers = ui.Host.MainViewModel.Transfers;
        await ui.WaitUntil(() => transfers.QueuedCount == 19, "waits");
        transfers.IsQueueOpen = true;
        await ui.SettleAsync();
        var cancel = Named<ScrollViewer>(ui, "QueueList").GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("cancel")).OrderBy(b => Place(ui, b).Y).ElementAt(1);
        var point = Place(ui, cancel).Center;
        ui.Window.MouseMove(point);
        for (var i = 0; i < 6; i++)
        {
            ClickAt(ui, point);
            await WorkAsync(330);
        }
        var left = transfers.QueuedCount;
        transfers.CancelAllCommand.Execute(null);
        writing.SetResult();
        Assert.True(left <= 16, $"six clicks have canceled {19 - left}"); // some may count as the second click of a double click
    }

    /// <summary>The user clicks on a button that is still disabled, and goes on until something happens.</summary>
    [AvaloniaFact]
    public async Task AButtonThatHasJustBeenEnabled_ReactsToAnImpatientUser()
    {
        await using var ui = await UiSession.StartAsync(nameof(AButtonThatHasJustBeenEnabled_ReactsToAnImpatientUser));
        var refresh = ui.ButtonWithText("Obnovit", ui.PageOf<CatalogPanel>());
        var point = Place(ui, refresh).Center;
        var answer = new TaskCompletionSource();
        ui.Server.Delayed[Url] = answer.Task;
        refresh.Command!.Execute(null); // F5
        await ui.WaitUntil(() => !refresh.IsEffectivelyEnabled, "refreshes");
        ui.Window.MouseMove(point);
        for (var i = 0; i < 3; i++)
        {
            ClickAt(ui, point);
            await WorkAsync(330);
        }
        var before = ui.Server.Requests.Count(r => r == Url);
        answer.SetResult();
        await ui.WaitUntil(() => refresh.IsEffectivelyEnabled, "enabled again");
        for (var i = 0; i < 5; i++)
        {
            ClickAt(ui, point);
            await WorkAsync(330);
        }
        Assert.True(ui.Server.Requests.Count(r => r == Url) > before, "five clicks on an enabled button did nothing");
    }

    /// <summary>In a narrow page the state and the button are below the title. All the rows have the same height there, whatever they say.</summary>
    [AvaloniaTheory]
    [InlineData(1180, 800, 2.0)]
    [InlineData(720, 480, 1.0)]
    public async Task TheRowsOfThePen_KeepTheirPlace_WhileAFileAboveThemIsUpdated(int width, int height, double zoom)
    {
        await using var ui = await UiSession.StartAsync($"{nameof(TheRowsOfThePen_KeepTheirPlace_WhileAFileAboveThemIsUpdated)}-{width}", catalog: new TestCatalog(more: 12));
        var pen = ui.NewPen("pen");
        for (var i = 0; i < 8; i++) pen.WithFile($"kniha_{i:000}.bnl", Bytes($"old {i}", 3_000 + i));
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, "Kniha 000", "Starší v tužce");
        ui.Show(AppPage.Pen);
        await ResizeAsync(ui, width, height, zoom);
        var writing = new TaskCompletionSource();
        ui.Writer.Delayed["kniha_000.bnl"] = writing.Task;
        double Second() => Place(ui, ui.PenRow("kniha_001.bnl")).Y / zoom;
        var before = Second();
        ui.Screenshot("before");
        // The badge is left out when there is no room for it as well: the button says the same.
        var badge = ui.PenRow("kniha_000.bnl").GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("badge"));
        if (zoom < 2 || badge.Bounds.Width > 0) AssertWhole(ui, badge);
        foreach (var button in ui.PenRow("kniha_000.bnl").GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible)) AssertWhole(ui, button);
        ui.Host.Pen.Files.First(f => f.File.Name == "kniha_000.bnl").UpdateCommand.Execute(null);
        await ui.WaitUntil(() => ui.Host.MainViewModel.Transfers.HasActive, "runs");
        await ui.SettleAsync();
        var during = Second();
        ui.Screenshot("during");
        writing.SetResult();
        await ui.WaitUntil(() => ui.Host.Pen.IsIdle && ui.Host.Pen.IsSettled, "done");
        await ui.SettleAsync();
        Assert.Equal((before, before), (during, Second()));
    }

    /// <summary>There is room for the result below a small panel.</summary>
    [AvaloniaTheory]
    [InlineData(1180, 800, 2.0)]
    [InlineData(1100, 720, 2.0)]
    public async Task AResult_IsShownBelowASmallPanel(int width, int height, double zoom)
    {
        var (ui, _) = await WithSoundAsync($"{nameof(AResult_IsShownBelowASmallPanel)}-{width}");
        await using var session = ui;
        ui.Show(AppPage.Sounds);
        await ui.WaitUntil(() => ui.Host.Sounds!.CanReadPen, "sounds read");
        await ResizeAsync(ui, width, height, zoom);
        Item(ui, 301).OpenCommand.Execute(null);
        await ui.WaitUntil(() => ui.Visible<SoundDetailView>().Any(), "open");
        await ui.SettleAsync();
        ui.Host.Pen.Upload(ui.Catalog.Book(VelkaKnihaHer));
        await ui.WaitUntil(() => ui.Host.MainViewModel.Transfers.HasMessage && ui.Host.Pen.IsIdle, "uploaded");
        await ui.SettleAsync();
        ui.Screenshot("result");
        var free = ui.Window.ClientSize.Height - Place(ui, ui.Visible<Border>().Single(b => b.Classes.Contains("dialog"))).Bottom;
        Assert.True(IsShown(ui, "MessageText"), $"hidden, although {free / zoom:0} are free below the panel and it needs 74");
    }

    /// <summary>It does not get smaller before anybody could see it.</summary>
    [AvaloniaFact]
    public async Task AFailureThatCameBehindAPanel_IsShownWhole()
    {
        await using var ui = await UiSession.StartAsync(nameof(AFailureThatCameBehindAPanel_IsShownWhole));
        await ui.ConnectAsync(FirstPen(ui));
        await WaitForMatchedPen(ui, VelkaKnihaHer, NotOnPen);
        await ResizeAsync(ui, 944, 480, 2);
        var time = TransferBar.FoldsAfter;
        TransferBar.FoldsAfter = TimeSpan.FromSeconds(1.5);
        try
        {
            await ui.OpenBackupsAsync();
            await FailAsync(ui);
            Assert.False(IsShown(ui, "FailureText"));
            await WorkAsync(2_000);
            ui.PressKey(Key.Escape, PhysicalKey.Escape);
            await ui.WaitUntil(() => ui.BackupsPanel is null, "closed");
            await WorkAsync(700);
            ui.Screenshot("closed");
            Assert.False(IsFolded(ui), "folded before anybody has seen it");
            ui.Window.MouseMove(new Point(5, 5));
            await ui.WaitUntil(() => IsFolded(ui), "folded in time");
        }
        finally
        {
            TransferBar.FoldsAfter = time;
        }
    }

    /// <summary>In a small window the scroll viewer inside the list has nothing to scroll, so the keys are for the one around it.</summary>
    [AvaloniaTheory]
    [InlineData(944, 480, 2.0)]
    [InlineData(1180, 800, 2.0)]
    [InlineData(1100, 720, 1.0)]
    public async Task PageDown_ScrollsTheBackups(int width, int height, double zoom)
    {
        await using var ui = await UiSession.StartAsync($"{nameof(PageDown_ScrollsTheBackups)}-{width}-{zoom}");
        var pen = FirstPen(ui);
        await ui.ConnectAsync(pen);
        for (var i = 0; i < 20; i++) await BackUpAsync(ui, pen, $"kniha{i:00}.bnl", $"Knížka {i:00}");
        await ResizeAsync(ui, width, height, zoom);
        ui.PressKey(Key.B, PhysicalKey.B, RawInputModifiers.Control);
        await ui.WaitUntil(() => ui.BackupRows().Count > 0, "listed");
        await ui.SettleAsync();
        ui.PressKey(Key.Tab, PhysicalKey.Tab);
        Assert.IsType<ListBoxItem>(ui.Focused);
        var row = ui.Focused!;
        var before = Place(ui, row).Y;
        ui.PressKey(Key.PageDown, PhysicalKey.PageDown);
        await ui.SettleAsync();
        Assert.True(Place(ui, row).Y < before - 40, "nothing has moved");
        ui.PressKey(Key.PageUp, PhysicalKey.PageUp);
        await ui.SettleAsync();
        Assert.Equal(before, Place(ui, row).Y);
    }

    /// <summary>The row with the focus is brought into view above the failure (WCAG 2.4.11).</summary>
    [AvaloniaTheory]
    [InlineData(1180, 800, 2.0)]
    public async Task TheFocus_IsNotHiddenBelowAFailure(int width, int height, double zoom)
    {
        await using var ui = await UiSession.StartAsync($"{nameof(TheFocus_IsNotHiddenBelowAFailure)}-{width}");
        var pen = FirstPen(ui);
        for (var i = 0; i < 20; i++) pen.WithFile($"soubor{i:00}.bnl", Bytes($"x{i}", 1_000 + i));
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, VelkaKnihaHer, NotOnPen);
        ui.Show(AppPage.Pen);
        await ResizeAsync(ui, width, height, zoom);
        await FailAsync(ui);
        ui.Click(Named<Button>(ui, "FoldButton"));
        await ui.SettleAsync();
        ui.FocusRow(ui.PenRows().OrderBy(r => Place(ui, r).Y).First());
        for (var i = 0; i < 4; i++) ui.PressKey(Key.Down, PhysicalKey.ArrowDown);
        await ui.SettleAsync();
        ui.Screenshot("focus");
        var (row, top) = (Place(ui, ui.Focused!), Place(ui, Named<Border>(ui, "FailureBox")).Top);
        Assert.True(row.Bottom <= top + 1, $"the row is at {row.Top / zoom:0}-{row.Bottom / zoom:0}, the failure begins at {top / zoom:0}");
    }

    /// <summary>A click as long as that of a hand.</summary>
    private static async Task PressAsync(UiSession ui, Point point)
    {
        ui.Window.MouseMove(point);
        ui.Window.MouseDown(point, MouseButton.Left);
        await WorkAsync(80);
        ui.Window.MouseUp(point, MouseButton.Left);
        await ui.SettleAsync();
    }

    /// <summary>
    /// The upper part of a card is scrolled away, its button is wholly visible. The press gives the
    /// focus to the card, the page scrolls it into view, and the button is not under the mouse any more when it is released.
    /// </summary>
    [AvaloniaFact]
    public async Task TheButtonOfACardThatIsCutOff_Works()
    {
        await using var ui = await UiSession.StartAsync(nameof(TheButtonOfACardThatIsCutOff_Works), catalog: new TestCatalog(more: 60));
        var pen = FirstPen(ui);
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, VelkaKnihaHer, NotOnPen);
        await ResizeAsync(ui, 1180, 800, 1);
        var cards = Named<ScrollViewer>(ui, "CardsScroller");
        var top = cards.TranslatePoint(default, ui.Window)!.Value.Y;
        ListBoxItem? row = null;
        for (var offset = 100; offset < 900 && row is null; offset += 20)
        {
            cards.Offset = new Vector(0, offset);
            await ui.SettleAsync();
            row = ui.CatalogRows().FirstOrDefault(r => Place(ui, r).Top < top - 40 && r.GetVisualDescendants().OfType<Button>().Any(b => b.Content as string == "Nahrát" && b.IsEffectivelyVisible && Seen(b) > 0.99));
        }
        Assert.NotNull(row);
        var (title, before) = (((BookItemViewModel)row.DataContext!).Title, cards.Offset.Y);
        ui.Screenshot("before");
        await PressAsync(ui, Place(ui, ui.ButtonWithText("Nahrát", row)).Center);
        await ui.WaitUntil(() => ui.Host.Pen.IsIdle && ui.Host.Pen.IsSettled, "quiet");
        ui.Screenshot("after");
        Assert.True(File.Exists(pen.PathOf(ui.Catalog.Book(title).Files[0].FileName)), $"{title} is not on the pen, the page has scrolled from {before:0} to {cards.Offset.Y:0}");
    }

    /// <summary>The same in the list of the pen, in a window of the usual size.</summary>
    [AvaloniaFact]
    public async Task TheButtonOfARowThatIsCutOff_Works()
    {
        await using var ui = await UiSession.StartAsync(nameof(TheButtonOfARowThatIsCutOff_Works), catalog: new TestCatalog(more: 20));
        var pen = ui.NewPen("pen");
        for (var i = 0; i < 16; i++) pen.WithFile($"kniha_{i:000}.bnl", Bytes($"old {i}", 3_000 + i));
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, "Kniha 000", "Starší v tužce");
        ui.Show(AppPage.Pen);
        await ui.SettleAsync();
        var scroll = ui.PenList.GetVisualDescendants().OfType<ScrollViewer>().First();
        Button? cut = null;
        for (var y = 0; y < 200 && cut is null; y += 5)
        {
            scroll.Offset = new Vector(0, y);
            await ui.SettleAsync();
            cut = ui.PenRows().Where(r => Seen(r) < 0.8).SelectMany(r => r.GetVisualDescendants().OfType<Button>()).FirstOrDefault(b => b.Content as string == "Aktualizovat" && Seen(b) > 0.99);
        }
        Assert.NotNull(cut);
        var before = scroll.Offset.Y;
        await PressAsync(ui, Place(ui, cut).Center);
        await ui.WaitUntil(() => ui.Host.Pen.IsIdle && ui.Host.Pen.IsSettled, "quiet");
        Assert.True(ui.Host.Backups.List().Count == 1, $"nothing was updated, the list has scrolled from {before:0} to {scroll.Offset.Y:0}");
    }

    /// <summary>A half of a Full HD screen at 200 %: the results take all of its width.</summary>
    [AvaloniaFact]
    public async Task TheSidebar_DoesNotMove_WhenAResultComes()
    {
        await using var ui = await UiSession.StartAsync(nameof(TheSidebar_DoesNotMove_WhenAResultComes), ejector: new FakeEjector());
        await ui.ConnectAsync(FirstPen(ui));
        await WaitForMatchedPen(ui, VelkaKnihaHer, NotOnPen);
        await ResizeAsync(ui, 960, 1000, 2);
        var before = Place(ui, Named<Button>(ui, "EjectButton"));
        ui.Host.Pen.Upload(ui.Catalog.Book(VelkaKnihaHer));
        await ui.WaitUntil(() => ui.Host.MainViewModel.Transfers.HasMessage && ui.Host.Pen.IsIdle, "uploaded");
        await ui.SettleAsync();
        Assert.Equal(before, Place(ui, Named<Button>(ui, "EjectButton")));
    }

    /// <summary>These panels fit above the room for a result only when they are not quite in the middle.</summary>
    [AvaloniaTheory]
    [InlineData(1180, 800, 2.0, false)]
    [InlineData(720, 480, 1.0, true)]
    public async Task APanelThatFitsAboveTheResults_IsNotCut(int width, int height, double zoom, bool isAbout)
    {
        await using var ui = await UiSession.StartAsync($"{nameof(APanelThatFitsAboveTheResults_IsNotCut)}-{width}");
        await ui.ConnectAsync(FirstPen(ui));
        ui.Show(AppPage.Sounds);
        await ui.WaitUntil(() => ui.Host.Sounds!.CanReadPen, "sounds read");
        (ui.Window.Width, ui.Window.Height) = (width, height);
        ui.Host.MainViewModel.Zoom = zoom;
        await ui.SettleAsync();
        if (isAbout) ui.Host.MainViewModel.AboutCommand.Execute(null);
        else Item(ui, 304).OpenCommand.Execute(null);
        await ui.WaitUntil(() => ui.Host.MainViewModel.Overlay.IsOpen, "open");
        await ui.SettleAsync();
        UserControl view = isAbout ? ui.Single<AboutView>() : ui.Single<SoundRecorderView>();
        var scroll = view.GetVisualDescendants().OfType<ScrollViewer>().First();
        var (hidden, top) = (scroll.Extent.Height - scroll.Viewport.Height, Place(ui, ui.Visible<Border>().Single(b => b.Classes.Contains("dialog"))).Top / zoom);
        Assert.True(hidden < 1 || top < 9, $"{hidden:0} are cut off, and {top:0} are free above it"); // in some fonts it is higher than the window
    }
}
