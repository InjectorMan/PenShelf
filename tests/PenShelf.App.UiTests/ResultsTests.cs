using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PenShelf.App.UiTests.Fakes;
using PenShelf.App.ViewModels;
using PenShelf.App.Views;
using PenShelf.Core.Backups;
using static PenShelf.App.UiTests.Fakes.TestCatalog;
using static PenShelf.App.UiTests.MainWindowTests;

namespace PenShelf.App.UiTests;

/// <summary>What the app says after a transfer, "Undo", "Try again" and restoring from the backups.</summary>
public sealed class ResultsTests
{
    private static readonly byte[] OldDoprava = Bytes("old doprava", 5_000), OldZverolekar = Bytes("old zverolekar", 6_500);

    internal static T Named<T>(UiSession ui, string name) where T : Control =>
        ui.Window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name && c.IsEffectivelyVisible);

    private static string[] FilesOn(FakePen pen) => Directory.GetFiles(pen.Root).Select(f => Path.GetFileName(f)).Order().ToArray();

    internal static SoundItemViewModel Item(UiSession ui, int number) => ui.Host.Sounds!.Stickers.Single(s => s.Number == number);

    internal static async Task RecordAsync(UiSession ui, int sticker, string name, int seconds = 3)
    {
        ui.Show(AppPage.Sounds);
        var item = Item(ui, sticker);
        await ui.WaitUntil(() => ui.Host.Sounds!.CanReadPen, "sounds read");
        item.OpenCommand.Execute(null);
        if (item.HasSound)
        {
            await ui.WaitUntil(() => ui.Visible<SoundDetailView>().Any(), "detail open");
            ui.Click(Named<Button>(ui, "ReplaceButton"));
        }
        await ui.WaitUntil(() => ui.Visible<SoundRecorderView>().Any(), "recorder open");
        ui.Microphone.Length = TimeSpan.FromSeconds(seconds);
        ui.Click(Named<Button>(ui, "RecordButton"));
        await ui.WaitUntil(() => ui.Microphone.IsOn, "records");
        ui.Click(Named<Button>(ui, "RecordButton"));
        await ui.WaitUntil(() => ui.Host.MainViewModel.Overlay.Panel is SoundEditorViewModel { IsPreparing: false }, "prepared");
        ui.Type(name);
        ui.PressKey(Key.Enter, PhysicalKey.Enter);
        await ui.WaitUntil(() => !ui.Host.MainViewModel.Overlay.IsOpen, "sent");
    }

    // ---- Undo ----

    [AvaloniaFact]
    public async Task UndoOfAnUpdate_IsOneStep_ThatSaysOnlyThatTheOldVersionIsBack()
    {
        await using var ui = await UiSession.StartAsync(nameof(UndoOfAnUpdate_IsOneStep_ThatSaysOnlyThatTheOldVersionIsBack));
        var pen = ui.NewPen("pen").WithFile("Zverolekar.bnl", OldZverolekar);
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, Zverolekar, "Starší v tužce");
        var transfers = ui.Host.MainViewModel.Transfers;
        ui.Click(ui.ButtonWithText("Aktualizovat", ui.CatalogRow(Zverolekar)));
        await ui.WaitUntil(() => transfers.CanUndo, "updated");
        await ui.SettleAsync();
        var writing = new TaskCompletionSource();
        ui.Writer.Delayed["Zverolekar.bnl"] = writing.Task; // the real pen needs seconds for that
        var said = new List<string>();
        transfers.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(transfers.Message) && transfers.Message is { } message) said.Add(message);
        };

        var undo = ui.ButtonWithText("Vrátit zpět");
        ui.Click(undo);
        ui.Click(undo); // a double click
        await ui.WaitUntil(() => transfers.HasActive, "being restored");
        await ui.SettleAsync();
        Assert.Equal(["zverolekar_2600.bnl"], FilesOn(pen)); // it is still there until the old one is complete
        writing.SetResult();
        await ui.WaitUntil(() => transfers is { HasActive: false, HasMessage: true }, "restored");

        Assert.Equal(["Obnoveno do tužky: " + Zverolekar], said);
        Assert.False(transfers.CanUndo);
        Assert.False(transfers.HasFailure);
        Assert.Equal(["Zverolekar.bnl"], FilesOn(pen));
        Assert.Equal(OldZverolekar, File.ReadAllBytes(pen.PathOf("Zverolekar.bnl")));
        Assert.Equal(2, ui.Host.Backups.List().Count);
    }

    /// <summary>The pen had the book twice, once under the very name it has in the catalog.</summary>
    [AvaloniaTheory]
    [InlineData("Zverolekar.bnl")]
    [InlineData("zverolekar_2600-20220222-123801.bnl")]
    public async Task UndoOfAnUpdate_ThatReplacedTwoFiles_BringsBothBack(string another)
    {
        await using var ui = await UiSession.StartAsync($"{nameof(UndoOfAnUpdate_ThatReplacedTwoFiles_BringsBothBack)}-{another.Length}");
        var older = Bytes("older zverolekar", 6_800);
        var pen = ui.NewPen("pen").WithFile(another, OldZverolekar).WithFile("zverolekar_2600.bnl", older);
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, Zverolekar, "Starší v tužce");
        var transfers = ui.Host.MainViewModel.Transfers;
        ui.Click(ui.ButtonWithText("Aktualizovat", ui.CatalogRow(Zverolekar)));
        await ui.WaitUntil(() => transfers.CanUndo, "updated");
        Assert.Equal(["zverolekar_2600.bnl"], FilesOn(pen));

        ui.Click(ui.ButtonWithText("Vrátit zpět"));
        await ui.WaitUntil(() => FilesOn(pen).Length == 2 && ui.Host.Pen.IsIdle, "both are back");

        Assert.Equal(older, File.ReadAllBytes(pen.PathOf("zverolekar_2600.bnl")));
        Assert.Equal(OldZverolekar, File.ReadAllBytes(pen.PathOf(another)));
        await WaitForMatchedPen(ui, Zverolekar, "Starší v tužce");
        Assert.False(transfers.HasFailure);
    }

    public enum Interruption { Canceled, Closed, Unplugged }

    /// <summary>One of the two old files is back, and the other one is just being written; the real pen needs a minute for that.</summary>
    [AvaloniaTheory]
    [InlineData(Interruption.Canceled)]
    [InlineData(Interruption.Closed)]
    [InlineData(Interruption.Unplugged)]
    public async Task AnUndoInterruptedInTheMiddle_LeavesThePenAsItWas_OrGoesOnLater(Interruption how)
    {
        await using var ui = await UiSession.StartAsync($"{nameof(AnUndoInterruptedInTheMiddle_LeavesThePenAsItWas_OrGoesOnLater)}-{how}");
        var older = Bytes("older zverolekar", 6_800);
        var pen = ui.NewPen("pen").WithFile("Zverolekar.bnl", OldZverolekar).WithFile("zverolekar_2600.bnl", older)
            .WithFile("neznama.bnl", Bytes("unknown", 1_234));
        var before = FilesOn(pen);
        string[] updated = ["neznama.bnl", "zverolekar_2600.bnl"];
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, Zverolekar, "Starší v tužce");
        var transfers = ui.Host.MainViewModel.Transfers;
        ui.Click(ui.ButtonWithText("Aktualizovat", ui.CatalogRow(Zverolekar)));
        await ui.WaitUntil(() => transfers.CanUndo && ui.Host.Pen.IsIdle, "updated");
        Assert.Equal(updated, FilesOn(pen));
        var (writes, second) = (0, new TaskCompletionSource());
        ui.Writer.Hold = _ => ++writes == 2 ? second.Task : Task.CompletedTask;
        ui.Click(ui.ButtonWithText("Vrátit zpět"));
        await ui.WaitUntil(() => writes == 2, "in the middle");
        await ui.SettleAsync();
        var closed = false;
        ui.Window.Closed += (_, _) => closed = true;

        if (how == Interruption.Unplugged)
        {
            await ui.DisconnectAsync(pen);
            await ui.WaitUntil(() => transfers.HasFailure, "failed");
            Assert.Equal(ui.Catalog.Content(Zverolekar), File.ReadAllBytes(pen.PathOf("zverolekar_2600.bnl"))); // so nothing is missing
            Assert.DoesNotContain("chybí", transfers.Failure);
            ui.Writer.Hold = null;
            await ui.ConnectAsync(pen);
            await ui.WaitUntil(() => ui.Host.Pen.IsSettled, "read");
            ui.Click(ui.ButtonWithText("Zkusit znovu"));
            await ui.WaitUntil(() => !transfers.HasFailure && ui.Host.Pen.IsIdle, "done");
            Assert.Equal(before, FilesOn(pen));
            Assert.Equal(older, File.ReadAllBytes(pen.PathOf("zverolekar_2600.bnl")));
            return;
        }

        if (how == Interruption.Canceled) ui.PressKey(Key.OemPeriod, PhysicalKey.Period, RawInputModifiers.Control);
        else
        {
            Assert.False(ui.CloseWindow());
            await ui.WaitUntil(() => ui.Dialog is not null, "asks");
            ui.ConfirmDialog(confirm: true);
            await ui.WaitUntil(() => closed, "closed");
        }
        await ui.WaitUntil(() => ui.Host.Pen.IsIdle, "quiet");
        Assert.False(transfers.HasFailure);
        Assert.Equal(updated, FilesOn(pen));
        Assert.Equal(ui.Catalog.Content(Zverolekar), File.ReadAllBytes(pen.PathOf("zverolekar_2600.bnl")));
    }

    /// <summary>The same book is on the pen under two names. There is one question, so there is one "Undo" as well.</summary>
    [AvaloniaFact]
    public async Task UndoOfADeletion_BringsBackEveryFileOfTheBook()
    {
        await using var ui = await UiSession.StartAsync(nameof(UndoOfADeletion_BringsBackEveryFileOfTheBook));
        var content = ui.Catalog.Content(Zverolekar);
        var pen = ui.NewPen("pen").WithFile("zverolekar_2600.bnl", content).WithFile("Zverolekar kopie.bnl", content).WithFile("neznama.bnl", Bytes("unknown", 1_234));
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, Zverolekar, "V tužce");
        var transfers = ui.Host.MainViewModel.Transfers;
        var results = new List<string?>();
        transfers.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(transfers.Message) && transfers.HasMessage) results.Add(transfers.Message);
        };
        var deletion = ui.Host.Pen.DeleteAsync(ui.Catalog.Book(Zverolekar)); // the bin on its card
        await ui.WaitUntil(() => ui.Dialog is not null, "asks");
        ui.ConfirmDialog(confirm: true);
        await deletion;
        await ui.WaitUntil(() => transfers.CanUndo && ui.CatalogBadge(Zverolekar) == NotOnPen, "deleted");
        Assert.Equal(["neznama.bnl"], FilesOn(pen));

        ui.Click(ui.ButtonWithText("Vrátit zpět"));
        await WaitForMatchedPen(ui, Zverolekar, "V tužce");
        Assert.Equal(["neznama.bnl", "Zverolekar kopie.bnl", "zverolekar_2600.bnl"], FilesOn(pen));
        Assert.Equal(["Smazáno z tužky: " + Zverolekar, "Obnoveno do tužky: " + Zverolekar], results);
    }

    [AvaloniaFact]
    public async Task UndoOfAReplacedRecording_BringsTheOldOneBack()
    {
        await using var ui = await UiSession.StartAsync(nameof(UndoOfAReplacedRecording_BringsTheOldOneBack));
        var pen = ui.NewPen("pen");
        await ui.ConnectAsync(pen);
        await RecordAsync(ui, 304, "Babička");
        await ui.WaitUntil(() => Item(ui, 304) is { Title: "Babička", IsBusy: false }, "the first one");
        await RecordAsync(ui, 304, "Děda", seconds: 5);
        await ui.WaitUntil(() => Item(ui, 304) is { Title: "Děda", IsBusy: false } && ui.Host.MainViewModel.Transfers.CanUndo, "replaced");

        ui.Click(ui.ButtonWithText("Vrátit zpět"));

        await ui.WaitUntil(() => Item(ui, 304) is { Title: "Babička", IsBusy: false }, "back");
        await ui.WaitUntil(() => ui.Host.MainViewModel.Transfers.Message == "Obnoveno do tužky: REC304 · Babička", "says so");
        Assert.Contains("REC304 · Děda", ui.Host.Backups.List().Select(b => b.Title));
    }

    [AvaloniaFact]
    public async Task Undo_IsNotOfferedOnAnotherPenInTheSamePlace_NotEvenForAResultThatHasWaited()
    {
        await using var ui = await UiSession.StartAsync(nameof(Undo_IsNotOfferedOnAnotherPenInTheSamePlace_NotEvenForAResultThatHasWaited));
        var pen = ui.NewPen("pen").WithFile("Doprava_1001.bnl", OldDoprava).WithFile("Zverolekar.bnl", OldZverolekar);
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, Doprava, "Starší v tužce");
        var transfers = ui.Host.MainViewModel.Transfers;
        var second = new TaskCompletionSource();
        ui.Writer.Delayed["zverolekar_2600.bnl"] = second.Task;
        ui.Click(ui.ButtonWithText("Aktualizovat vše"));
        await ui.WaitUntil(() => transfers.CanUndo, "the first one is done");
        ui.Hover(ui.ButtonWithText("Vrátit zpět"));
        second.SetResult();
        await ui.WaitUntil(() => !transfers.HasActive, "the second one is done as well");

        // The pen of the other child: the same model, the same name, the same drive, and the same book on it.
        await ui.DisconnectAsync(pen);
        await ui.WaitUntil(() => !transfers.CanUndo, "nothing to undo without the pen");
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, Zverolekar, "V tužce");
        ui.Hover(ui.SearchBox);
        transfers.HideMessage();

        Assert.Equal("Aktualizováno v tužce: " + Zverolekar, transfers.Message);
        Assert.False(transfers.CanUndo);
    }

    [AvaloniaFact]
    public async Task Undo_EndsWithItsBackup()
    {
        await using var ui = await UiSession.StartAsync(nameof(Undo_EndsWithItsBackup));
        await ui.ConnectAsync(ui.NewPen("pen").WithFile("Doprava_1001.bnl", OldDoprava));
        await WaitForMatchedPen(ui, Doprava, "Starší v tužce");
        ui.Click(ui.ButtonWithText("Aktualizovat", ui.CatalogRow(Doprava)));
        await ui.WaitUntil(() => ui.Host.MainViewModel.Transfers.CanUndo && ui.Host.Pen.IsIdle, "updated");

        await ui.OpenBackupsAsync();
        ui.Click(Named<Button>(ui, "DeleteAllButton"));
        await ui.WaitUntil(() => ui.Dialog is not null, "asks");
        ui.ConfirmDialog(confirm: true);

        await ui.WaitUntil(() => ui.BackupRows().Count == 0 && !ui.Host.MainViewModel.Transfers.CanUndo, "nothing to go back to");
    }

    // ---- results one after another ----

    [AvaloniaFact]
    public async Task AfterClosingAResult_TheNextOneDoesNotAppearUnderTheMouseAtOnce()
    {
        await using var ui = await UiSession.StartAsync(nameof(AfterClosingAResult_TheNextOneDoesNotAppearUnderTheMouseAtOnce));
        await ui.ConnectAsync(ui.NewPen("pen").WithFile("Doprava_1001.bnl", OldDoprava));
        await WaitForMatchedPen(ui, Doprava, "Starší v tužce");
        var transfers = ui.Host.MainViewModel.Transfers;
        var next = new TaskCompletionSource();
        ui.Writer.Delayed["velka_kniha_her_3000.bnl"] = next.Task;
        foreach (var book in new[] { Doprava, VelkaKnihaHer }) ui.Host.Pen.Upload(ui.Catalog.Book(book));
        await ui.WaitUntil(() => transfers.CanUndo, "the first one is done");

        var sinceClosed = System.Diagnostics.Stopwatch.StartNew();
        TimeSpan? shown = null;
        transfers.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(transfers.Message) && transfers.HasMessage) shown ??= sinceClosed.Elapsed;
        };
        ui.Click(ui.ButtonWithText("×", Named<Border>(ui, "Result")));
        next.SetResult();
        await ui.WaitUntil(() => transfers.Message == "Nahráno: " + VelkaKnihaHer, "shown a moment later");
        Assert.True(shown > TimeSpan.FromSeconds(0.9), $"shown after {shown}");
    }

    [AvaloniaFact]
    public async Task TheFocusOnAFailure_DoesNotHoldBackTheResults()
    {
        await using var ui = await UiSession.StartAsync(nameof(TheFocusOnAFailure_DoesNotHoldBackTheResults));
        await ui.ConnectAsync(FirstPen(ui));
        await WaitForMatchedPen(ui, VelkaKnihaHer, NotOnPen);
        var transfers = ui.Host.MainViewModel.Transfers;
        ui.Writer.Failing["Rec/Rec304.wav"] = new IOException("The device is not ready.");
        await RecordAsync(ui, 304, "Babička");
        await ui.WaitUntil(() => transfers.HasFailure, "failed");

        // The question is refused, and the focus returns to the button of the failure.
        ui.Click(Named<Button>(ui, "DismissFailureButton"));
        await ui.WaitUntil(() => ui.Dialog is not null, "asks");
        ui.ConfirmDialog(confirm: false);
        await ui.WaitUntil(() => ui.Dialog is null, "answered");
        await ui.SettleAsync();
        Assert.Equal("DismissFailureButton", ui.Focused?.Name);
        ui.Show(AppPage.Library);
        Named<Button>(ui, "DismissFailureButton").Focus(NavigationMethod.Tab);
        ui.Host.Pen.Upload(ui.Catalog.Book(VelkaKnihaHer));
        await ui.WaitUntil(() => transfers.Message == "Nahráno: " + VelkaKnihaHer, "the first one");
        ui.Host.Pen.Upload(ui.Catalog.Book(Atlas));

        await ui.WaitUntil(() => transfers.Message == "Nahráno: " + Atlas, "the next one takes its place");
    }

    // ---- what failed ----

    [AvaloniaFact]
    public async Task TryingAgainWithoutThePen_SaysWhatToDo_AndDoesNotForgetTheMissingBook()
    {
        await using var ui = await UiSession.StartAsync(nameof(TryingAgainWithoutThePen_SaysWhatToDo_AndDoesNotForgetTheMissingBook));
        var pen = ui.NewPen("pen").WithFile("Doprava_1001.bnl", OldDoprava).WithFile("neznama.bnl", Bytes("unknown", 1_234));
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, Doprava, "Starší v tužce");
        var transfers = ui.Host.MainViewModel.Transfers;
        ui.Writer.LosesOld = true;
        ui.Click(ui.ButtonWithText("Aktualizovat", ui.CatalogRow(Doprava)));
        await ui.WaitUntil(() => transfers.HasFailure, "failed");
        const string lost = " Původní soubor v tužce chybí, najdete ho v okně Zálohy.";
        Assert.EndsWith(lost, transfers.Failure);
        ui.Writer.LosesOld = false;

        await ui.DisconnectAsync(pen);
        await ui.WaitUntil(() => ui.Host.Pen.SelectedPen is null, "gone");
        ui.Click(ui.ButtonWithText("Zkusit znovu"));
        await ui.SettleAsync();
        Assert.Equal($"Nepodařilo se nahrát {Doprava}: nejdřív připojte tužku, do které patří.{lost}", transfers.Failure);

        // It is back. The user changes their mind while the new version is being written, and the old one returns.
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, Doprava, NotOnPen);
        Assert.DoesNotContain("připojte", transfers.Failure);
        var writing = new TaskCompletionSource();
        ui.Writer.Delayed["doprava_1001.bnl"] = writing.Task;
        ui.Click(ui.ButtonWithText("Zkusit znovu"));
        await ui.WaitUntil(() => transfers.HasActive && transfers.PhaseText.StartsWith("Nahrávám", StringComparison.Ordinal), "being written");
        ui.PressKey(Key.OemPeriod, PhysicalKey.Period, RawInputModifiers.Control);
        writing.SetResult(); // the old one has the same name, up to the case
        await WaitForMatchedPen(ui, Doprava, "Starší v tužce");
        Assert.Equal(["Doprava_1001.bnl", "neznama.bnl"], FilesOn(pen));
        Assert.False(transfers.HasFailure);
    }

    /// <summary>One cable, two pens, one after the other.</summary>
    [AvaloniaFact]
    public async Task TryingAgainOnAPenWithOtherBooks_AsksWhetherItIsTheRightOne()
    {
        await using var ui = await UiSession.StartAsync(nameof(TryingAgainOnAPenWithOtherBooks_AsksWhetherItIsTheRightOne));
        var (mine, other) = (FirstPen(ui), ui.NewPen("pen2").WithFile("Zverolekar.bnl", OldZverolekar));
        await ui.ConnectAsync(mine);
        await WaitForMatchedPen(ui, VelkaKnihaHer, NotOnPen);
        var transfers = ui.Host.MainViewModel.Transfers;
        ui.Writer.Failing["velka_kniha_her_3000.bnl"] = new Core.Pen.PenUnavailableException("unplugged");
        ui.Click(ui.ButtonWithText("Nahrát", ui.CatalogRow(VelkaKnihaHer)));
        await ui.WaitUntil(() => transfers.HasFailure, "failed");
        ui.Writer.Failing.Clear();
        await ui.DisconnectAsync(mine);
        await ui.ConnectAsync(other);
        await WaitForMatchedPen(ui, VelkaKnihaHer, NotOnPen);
        var before = FilesOn(other);

        var retry = ui.ButtonWithText("Zkusit znovu");
        ui.Click(retry);
        await ui.WaitUntil(() => ui.Dialog is not null, "asks");
        ui.Screenshot("asks");
        Assert.True(ui.ShowsText("Je to stejná tužka?"));
        Assert.Contains($"„{VelkaKnihaHer}“", Question(ui));
        Assert.EndsWith($"ALBI ({other.Root}).", Question(ui));
        ui.ConfirmDialog(confirm: false);
        await ui.WaitUntil(() => ui.Dialog is null, "answered");
        await ui.SettleAsync();
        Assert.True(transfers.HasFailure);
        Assert.Equal(before, FilesOn(other));

        ui.Click(retry);
        await ui.WaitUntil(() => ui.Dialog is not null, "asks again");
        transfers.DismissFailureCommand.Execute(null); // too late, it is just being ordered again
        Assert.True(ui.ShowsText("Je to stejná tužka?"));
        ui.ConfirmDialog(confirm: true);
        await WaitForMatchedPen(ui, VelkaKnihaHer, "V tužce");
        Assert.False(transfers.HasFailure);
    }

    /// <summary>The question has told the user that it is the wrong pen, so they connect the right one, and then say yes.</summary>
    [AvaloniaFact]
    public async Task PensExchangedDuringTheQuestion_TheTransferGoesToTheRightOne()
    {
        await using var ui = await UiSession.StartAsync(nameof(PensExchangedDuringTheQuestion_TheTransferGoesToTheRightOne));
        var (mine, other) = (FirstPen(ui), ui.NewPen("pen2").WithFile("Zverolekar.bnl", OldZverolekar));
        await ui.ConnectAsync(mine);
        await WaitForMatchedPen(ui, VelkaKnihaHer, NotOnPen);
        var transfers = ui.Host.MainViewModel.Transfers;
        ui.Writer.Failing["velka_kniha_her_3000.bnl"] = new IOException("The device is not ready.");
        ui.Click(ui.ButtonWithText("Nahrát", ui.CatalogRow(VelkaKnihaHer)));
        await ui.WaitUntil(() => transfers.HasFailure && ui.Host.Pen.IsIdle, "failed");
        ui.Writer.Failing.Clear();
        await ui.DisconnectAsync(mine);
        await ui.ConnectAsync(other);
        await WaitForMatchedPen(ui, VelkaKnihaHer, NotOnPen);
        var before = FilesOn(other);

        ui.Click(ui.ButtonWithText("Zkusit znovu"));
        await ui.WaitUntil(() => ui.Dialog is not null, "asks");
        await ui.DisconnectAsync(other);
        await ui.ConnectAsync(mine);
        await ui.WaitUntil(() => ui.Host.Pen.IsSettled, "the right pen is read");
        ui.ConfirmDialog(confirm: true);

        await WaitForMatchedPen(ui, VelkaKnihaHer, "V tužce");
        Assert.False(transfers.HasFailure);
        Assert.Contains("velka_kniha_her_3000.bnl", FilesOn(mine));
        Assert.Equal(before, FilesOn(other));
    }

    private static string Question(UiSession ui) => ((ConfirmDialogViewModel)ui.Dialog!.DataContext!).Text;

    /// <summary>
    /// Both children have their pens connected, with one book each, so nobody can tell them apart but the user. The one it failed on is
    /// in another place than before.
    /// </summary>
    [AvaloniaFact]
    public async Task TryingAgainWithTwoPens_AsksAboutTheShownOneFirst()
    {
        await using var ui = await UiSession.StartAsync(nameof(TryingAgainWithTwoPens_AsksAboutTheShownOneFirst));
        var before = ui.NewPen("pen").WithFile("Zverolekar.bnl", OldZverolekar);
        await ui.ConnectAsync(before);
        await WaitForMatchedPen(ui, Zverolekar, "Starší v tužce");
        var transfers = ui.Host.MainViewModel.Transfers;
        ui.Writer.Failing["zverolekar_2600.bnl"] = new IOException("The device is not ready.");
        ui.Click(ui.ButtonWithText("Aktualizovat", ui.CatalogRow(Zverolekar)));
        await ui.WaitUntil(() => transfers.HasFailure && ui.Host.Pen.IsIdle, "failed");
        ui.Writer.Failing.Clear();
        await ui.DisconnectAsync(before);
        var other = ui.NewPen("pen2").WithFile("Zverolekar.bnl", OldZverolekar);
        var mine = ui.NewPen("pen3").WithFile("Zverolekar.bnl", OldZverolekar);
        await ui.ConnectAsync(other);
        await ui.ConnectAsync(mine);
        await ui.SelectPenAsync(mine);
        await WaitForMatchedPen(ui, Zverolekar, "Starší v tužce");

        ui.Click(ui.ButtonWithText("Zkusit znovu"));
        await ui.WaitUntil(() => ui.Dialog is not null, "asks");
        Assert.EndsWith($"ALBI ({mine.Root}).", Question(ui));
        ui.ConfirmDialog(confirm: false);
        await ui.WaitUntil(() => ui.Dialog is not null && Question(ui).EndsWith($"ALBI ({other.Root}).", StringComparison.Ordinal), "asks about the other one");
        ui.ConfirmDialog(confirm: false);
        await ui.WaitUntil(() => ui.Dialog is null, "answered");
        await ui.SettleAsync();
        Assert.True(transfers.HasFailure);

        ui.Click(ui.ButtonWithText("Zkusit znovu"));
        await ui.WaitUntil(() => ui.Dialog is not null, "asks again");
        ui.ConfirmDialog(confirm: true);
        await WaitForMatchedPen(ui, Zverolekar, "V tužce");
        Assert.Equal(["zverolekar_2600.bnl"], FilesOn(mine));
        Assert.Equal(["Zverolekar.bnl"], FilesOn(other));
        Assert.False(transfers.HasFailure);
    }

    /// <summary>The message sends the user to the backups, and they restore the file.</summary>
    [AvaloniaFact]
    public async Task AfterTheMissingFileWasRestored_NothingSaysThatItIsMissing()
    {
        await using var ui = await UiSession.StartAsync(nameof(AfterTheMissingFileWasRestored_NothingSaysThatItIsMissing));
        var pen = ui.NewPen("pen").WithFile("Doprava_1001.bnl", OldDoprava);
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, Doprava, "Starší v tužce");
        var transfers = ui.Host.MainViewModel.Transfers;
        ui.Writer.LosesOld = true;
        ui.Click(ui.ButtonWithText("Aktualizovat", ui.CatalogRow(Doprava)));
        await ui.WaitUntil(() => transfers.HasFailure, "failed");
        Assert.Contains("chybí", transfers.Failure);
        ui.Writer.LosesOld = false;
        await WaitForMatchedPen(ui, Doprava, NotOnPen);

        var panel = await ui.OpenBackupsAsync();
        await ui.WaitUntil(() => ui.BackupRows().Count == 1, "listed");
        ui.Click(ui.ButtonWithText("Obnovit", panel));

        await ui.WaitUntil(() => transfers.Failure == $"Nepodařilo se nahrát {Doprava}: tužka se odpojila", "only that the update has failed");
        Assert.Equal(["Doprava_1001.bnl"], FilesOn(pen));
    }

    /// <summary>"Try again" waits behind another book, and there it is canceled.</summary>
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelingTheNextAttempt_BeforeItsTurn_DoesNotForgetTheMissingBook(bool isAll)
    {
        await using var ui = await UiSession.StartAsync(nameof(CancelingTheNextAttempt_BeforeItsTurn_DoesNotForgetTheMissingBook) + isAll);
        var pen = ui.NewPen("pen").WithFile("Doprava_1001.bnl", OldDoprava);
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, Doprava, "Starší v tužce");
        var transfers = ui.Host.MainViewModel.Transfers;
        ui.Writer.LosesOld = true;
        ui.Click(ui.ButtonWithText("Aktualizovat", ui.CatalogRow(Doprava)));
        await ui.WaitUntil(() => transfers.HasFailure, "failed");
        ui.Writer.LosesOld = false;
        await WaitForMatchedPen(ui, Doprava, NotOnPen);
        var writing = new TaskCompletionSource();
        ui.Writer.Delayed["velka_kniha_her_3000.bnl"] = writing.Task;
        ui.Click(ui.ButtonWithText("Nahrát", ui.CatalogRow(VelkaKnihaHer)));
        await ui.WaitUntil(() => transfers.HasActive, "another book is being written");
        ui.Click(ui.ButtonWithText("Zkusit znovu"));
        await ui.WaitUntil(() => transfers.QueuedCount == 1, "waits");

        if (isAll) ui.Click(ui.ButtonWithText("Zrušit vše"));
        else ui.Host.Pen.Cancel(ui.Catalog.Book(Doprava)); // × on its card
        await ui.WaitUntil(() => transfers.QueuedCount == 0, "canceled");
        writing.SetResult();
        await ui.WaitUntil(() => !transfers.HasActive && ui.Host.Pen.IsIdle, "quiet");

        await ui.WaitUntil(() => transfers.HasFailure, "still says it");
        Assert.Equal($"Zrušeno: {Doprava}. Původní soubor v tužce chybí, najdete ho v okně Zálohy.", transfers.Failure);
        ui.Click(ui.ButtonWithText("Zkusit znovu"));
        await WaitForMatchedPen(ui, Doprava, "V tužce");
    }

    [AvaloniaFact]
    public async Task ClosingRightWhenATransferOfARecordingFails_AsksAllTheSame()
    {
        await using var ui = await UiSession.StartAsync(nameof(ClosingRightWhenATransferOfARecordingFails_AsksAllTheSame));
        await ui.ConnectAsync(ui.NewPen("pen"));
        var writing = new TaskCompletionSource();
        ui.Writer.Delayed["Rec/Rec304.wav"] = writing.Task;
        ui.Writer.Failing["Rec/Rec304.wav"] = new IOException("The device is not ready.");
        await RecordAsync(ui, 304, "Babička");
        await ui.WaitUntil(() => ui.Host.MainViewModel.Transfers.HasActive, "runs");

        // It ends on its own thread while the window handles the click on its close button.
        writing.SetResult();
        Assert.True(SpinWait.SpinUntil(() => ui.Host.Pen.IsIdle, TimeSpan.FromSeconds(10)));

        Assert.False(ui.CloseWindow());
        await ui.WaitUntil(() => ui.Dialog is not null, "asks");
        Assert.True(ui.ShowsText("Nová nahrávka ještě není v tužce a ztratí se."));
    }

    [AvaloniaTheory]
    [InlineData(1.0, 1180, 800, "cs")]
    [InlineData(1.25, 1180, 800, "cs")]
    [InlineData(1.5, 1180, 800, "cs")]
    [InlineData(1.75, 1180, 800, "en")]
    [InlineData(2.0, 1180, 800, "pl")]
    [InlineData(2.0, 1180, 800, "cs")]
    [InlineData(1.0, 720, 480, "cs")]
    public async Task AFailure_DoesNotCoverTheButtonsOfAPanel_NorOfAQuestion(double zoom, double width, double height, string language)
    {
        await using var ui = await UiSession.StartAsync($"{nameof(AFailure_DoesNotCoverTheButtonsOfAPanel_NorOfAQuestion)}-{zoom}-{width}-{language}", language);
        await ui.ConnectAsync(ui.NewPen("pen"));
        ui.Writer.Failing["Rec/Rec304.wav"] = new Core.Pen.PenUnavailableException("unplugged");
        await RecordAsync(ui, 304, "Babička");
        await ui.WaitUntil(() => ui.Host.MainViewModel.Transfers.HasFailure, "failed");
        await RecordAnotherAsync(ui, 305);
        (ui.Window.Width, ui.Window.Height) = (width, height);
        ui.Host.MainViewModel.Zoom = zoom;
        await ui.SettleAsync();
        ui.Screenshot("panel");
        foreach (var name in new[] { "UploadButton", "CancelButton", "AgainButton", "RetryButton" }) AssertReachable(ui, Named<Button>(ui, name));

        ui.Click(Named<Button>(ui, "DismissFailureButton"));
        await ui.WaitUntil(() => ui.Dialog is not null, "asks");
        await ui.SettleAsync();
        ui.Screenshot("question");
        foreach (var name in new[] { "ConfirmButton", "CancelButton" })
            AssertReachable(ui, ui.Dialog!.GetVisualDescendants().OfType<Button>().Single(b => b.Name == name));
    }

    private static async Task RecordAnotherAsync(UiSession ui, int sticker)
    {
        Item(ui, sticker).OpenCommand.Execute(null);
        await ui.WaitUntil(() => ui.Visible<SoundRecorderView>().Any(), "recorder open");
        ui.Click(Named<Button>(ui, "RecordButton"));
        await ui.WaitUntil(() => ui.Microphone.IsOn, "records");
        ui.Click(Named<Button>(ui, "RecordButton"));
        await ui.WaitUntil(() => ui.Host.MainViewModel.Overlay.Panel is SoundEditorViewModel { IsPreparing: false }, "prepared");
    }

    internal static Button? Find(UiSession ui, string name) => ui.Visible<Button>().SingleOrDefault(b => b.Name == name);

    internal static Rect Place(UiSession ui, Visual control) => new Rect(control.Bounds.Size).TransformToAABB(control.TransformToVisual(ui.Window)!.Value);

    /// <summary>A Full HD screen scaled to 200 %, and the smallest window there is.</summary>
    [AvaloniaTheory]
    [InlineData(944, 480, 2.0, "cs")]
    [InlineData(944, 480, 2.0, "pl")]
    [InlineData(1180, 648, 2.0, "pl")]
    [InlineData(720, 480, 1.5, "pl")]
    [InlineData(720, 480, 2.0, "cs")]
    public async Task InASmallWindow_APanelGetsAllOfIt_AndTheFailureWaits(int width, int height, double zoom, string language)
    {
        await using var ui = await UiSession.StartAsync($"{nameof(InASmallWindow_APanelGetsAllOfIt_AndTheFailureWaits)}-{width}-{zoom}-{language}", language);
        await ui.ConnectAsync(ui.NewPen("pen"));
        ui.Writer.Failing["Rec/Rec304.wav"] = new Core.Pen.PenUnavailableException("unplugged");
        await RecordAsync(ui, 304, "Babička");
        await ui.WaitUntil(() => ui.Host.MainViewModel.Transfers.HasFailure, "failed");
        await RecordAnotherAsync(ui, 305);
        (ui.Window.Width, ui.Window.Height) = (width, height);
        ui.Host.MainViewModel.Zoom = zoom;
        await ui.SettleAsync();
        ui.Screenshot("panel");

        foreach (var name in new[] { "UploadButton", "CancelButton", "AgainButton" }) AssertWhole(ui, Named<Button>(ui, name));
        AssertWhole(ui, Named<TextBox>(ui, "TitleBox"));
        Assert.DoesNotContain(ui.Visible<TextBlock>(), t => t.Name == "FailureText");

        ui.Click(Named<Button>(ui, "CancelButton"));
        await ui.WaitUntil(() => ui.Dialog is not null, "asks");
        await ui.SettleAsync();
        ui.Screenshot("question");
        foreach (var name in new[] { "ConfirmButton", "CancelButton" })
            AssertWhole(ui, ui.Dialog!.GetVisualDescendants().OfType<Button>().Single(b => b.Name == name));
        ui.ConfirmDialog(confirm: true);
        await ui.WaitUntil(() => !ui.Host.MainViewModel.Overlay.IsOpen, "closed");
        await ui.SettleAsync();
        ui.Screenshot("page");
        foreach (var name in new[] { "RetryButton", "DismissFailureButton" }) AssertWhole(ui, Named<Button>(ui, name));
        await Task.Delay(300);
        await ui.SettleAsync();
        Assert.Single(ui.Announced, a => a.IsUrgent && a.Text.Contains("Babička", StringComparison.Ordinal)); // when the microphone was off again
    }

    /// <summary>"Undo" is offered only for a while, and that begins when somebody can see it.</summary>
    /// <summary>What was read out once is not news any more, but what has come behind the panel is.</summary>
    [AvaloniaFact]
    public async Task InASmallWindow_AFailureIsReadOnce_NotAfterEveryPanel()
    {
        await using var ui = await UiSession.StartAsync(nameof(InASmallWindow_AFailureIsReadOnce_NotAfterEveryPanel));
        await ui.ConnectAsync(FirstPen(ui));
        await WaitForMatchedPen(ui, VelkaKnihaHer, NotOnPen);
        (ui.Window.Width, ui.Window.Height) = (944, 480);
        ui.Host.MainViewModel.Zoom = 2;
        await ui.SettleAsync();
        foreach (var file in new[] { "velka_kniha_her_3000.bnl", "atlas_sveta.bnl" }) ui.Writer.Failing[file] = new IOException("The device is not ready.");
        int Times(string title) => ui.Announced.Count(a => a.Text.Contains("Nepodařilo", StringComparison.Ordinal) && a.Text.Contains(title, StringComparison.Ordinal));
        async Task OpenAsync()
        {
            ui.PressKey(Key.B, PhysicalKey.B, RawInputModifiers.Control);
            await ui.WaitUntil(() => ui.BackupsPanel is not null, "open");
            await ui.SettleAsync();
        }
        async Task CloseAsync()
        {
            ui.PressKey(Key.Escape, PhysicalKey.Escape);
            await ui.WaitUntil(() => ui.BackupsPanel is null, "closed");
            await Task.Delay(300);
            await ui.SettleAsync();
        }

        ui.Host.Pen.Upload(ui.Catalog.Book(VelkaKnihaHer));
        await ui.WaitUntil(() => Times(VelkaKnihaHer) == 1, "read");
        await OpenAsync();
        await CloseAsync();
        Assert.Equal(1, Times(VelkaKnihaHer));

        await OpenAsync();
        ui.Host.Pen.Upload(ui.Catalog.Book(Atlas));
        await ui.WaitUntil(() => ui.Host.MainViewModel.Transfers.Failure?.Contains(Atlas, StringComparison.Ordinal) == true, "the next one has failed");
        await ui.SettleAsync();
        Assert.Equal(0, Times(Atlas));
        await CloseAsync();
        Assert.Equal(1, Times(Atlas));
        await OpenAsync();
        await CloseAsync();
        Assert.Equal(1, Times(Atlas));
    }

    /// <summary>The offer of "Undo" waits behind the panel, so the keys must not take it.</summary>
    [AvaloniaFact]
    public async Task InASmallWindow_CtrlZDoesNotRevertWhatIsNotOffered()
    {
        await using var ui = await UiSession.StartAsync(nameof(InASmallWindow_CtrlZDoesNotRevertWhatIsNotOffered));
        var pen = FirstPen(ui);
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, Doprava, "V tužce");
        await PenFileOpsTests.DeleteFromPenAsync(ui, "neznama.bnl");
        ui.ConfirmDialog(confirm: true);
        var transfers = ui.Host.MainViewModel.Transfers;
        await ui.WaitUntil(() => transfers.CanUndo && ui.Host.Pen.IsSettled, "deleted");
        (ui.Window.Width, ui.Window.Height) = (944, 480);
        ui.Host.MainViewModel.Zoom = 2;
        ui.PressKey(Key.N, PhysicalKey.N, RawInputModifiers.Control);
        await ui.WaitUntil(() => ui.Visible<SoundRecorderView>().Any(), "recorder open");
        await ui.SettleAsync();
        Assert.True(transfers is { CanUndo: true, IsOutOfSight: true });

        ui.PressKey(Key.Z, PhysicalKey.Z, RawInputModifiers.Control);
        await ui.SettleAsync();
        Assert.True(transfers.CanUndo);
        Assert.False(File.Exists(pen.PathOf("neznama.bnl")));

        ui.PressKey(Key.Escape, PhysicalKey.Escape);
        await ui.WaitUntil(() => !ui.Host.MainViewModel.Overlay.IsOpen, "closed");
        await ui.SettleAsync();
        ui.PressKey(Key.Z, PhysicalKey.Z, RawInputModifiers.Control);
        await ui.WaitUntil(() => File.Exists(pen.PathOf("neznama.bnl")), "back");
    }

    [AvaloniaFact]
    public async Task InASmallWindow_AResultWaitsForItsTurn()
    {
        await using var ui = await UiSession.StartAsync(nameof(InASmallWindow_AResultWaitsForItsTurn));
        await ui.ConnectAsync(FirstPen(ui));
        await WaitForMatchedPen(ui, VelkaKnihaHer, NotOnPen);
        (ui.Window.Width, ui.Window.Height) = (944, 480);
        ui.Host.MainViewModel.Zoom = 2;
        await ui.OpenBackupsAsync();
        var transfers = ui.Host.MainViewModel.Transfers;
        ui.Host.Pen.Upload(ui.Catalog.Book(VelkaKnihaHer));
        await ui.WaitUntil(() => transfers.HasMessage, "uploaded");
        await ui.SettleAsync();
        bool IsShown() => ui.Visible<TextBlock>().Any(t => t.Name == "MessageText");
        Assert.False(IsShown());

        transfers.HideMessage(); // its time would be up
        ui.Host.MainViewModel.Overlay.ClosePanel();
        await ui.SettleAsync();

        Assert.True(IsShown());
        transfers.HideMessage();
        await ui.SettleAsync();
        Assert.False(IsShown());
    }

    /// <summary>The microphone is on, and the button that turns it off must not go away.</summary>
    [AvaloniaTheory]
    [InlineData(944, 480, 2.0)]
    [InlineData(1180, 688, 2.0)]
    [InlineData(720, 480, 1.0)]
    public async Task AFailureDuringARecording_LeavesTheStopButtonWithinReach(int width, int height, double zoom)
    {
        await using var ui = await UiSession.StartAsync($"{nameof(AFailureDuringARecording_LeavesTheStopButtonWithinReach)}-{width}-{zoom}", "pl");
        await ui.ConnectAsync(FirstPen(ui));
        ui.Show(AppPage.Sounds);
        await ui.WaitUntil(() => ui.Host.Sounds!.CanReadPen && ui.Host.Pen.Check(ui.Catalog.Book(Atlas)) == UploadAvailability.Ready, "sounds read");
        (ui.Window.Width, ui.Window.Height) = (width, height);
        ui.Host.MainViewModel.Zoom = zoom;
        var writing = new TaskCompletionSource();
        ui.Writer.Delayed["atlas_sveta.bnl"] = writing.Task;
        ui.Writer.Failing["atlas_sveta.bnl"] = new Core.Pen.PenUnavailableException("unplugged");
        ui.Host.Pen.Upload(ui.Catalog.Book(Atlas));
        Item(ui, 304).OpenCommand.Execute(null);
        await ui.WaitUntil(() => ui.Visible<SoundRecorderView>().Any(), "recorder open");
        await ui.SettleAsync();
        ((SoundRecorderViewModel)ui.Host.MainViewModel.Overlay.Panel!).ToggleCommand.Execute(null);
        await ui.WaitUntil(() => ui.Microphone.IsOn, "records");
        AssertReachable(ui, Named<Button>(ui, "RecordButton"));

        writing.SetResult();
        await ui.WaitUntil(() => ui.Host.MainViewModel.Transfers.HasFailure, "failed");
        await ui.SettleAsync();
        ui.Screenshot("failed");

        AssertReachable(ui, Named<Button>(ui, "RecordButton"));
    }

    /// <summary>The user is restoring one backup after another, and the mouse is over the next button when a result comes.</summary>
    [AvaloniaTheory]
    [InlineData(1180, 800, 1.0)]
    [InlineData(1100, 720, 1.0)]
    [InlineData(1180, 800, 1.25)]
    public async Task TheBackups_DoNotMove_WhenAResultComesAndGoes(int width, int height, double zoom)
    {
        await using var ui = await UiSession.StartAsync($"{nameof(TheBackups_DoNotMove_WhenAResultComesAndGoes)}-{height}-{zoom}");
        (ui.Window.Width, ui.Window.Height) = (width, height);
        ui.Host.MainViewModel.Zoom = zoom;
        var pen = FirstPen(ui);
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, Doprava, "V tužce");
        for (var i = 0; i < 12; i++)
        {
            var name = $"kniha{i:00}.bnl";
            pen.WithFile(name, Bytes(name, 2_000 + i));
            await ui.Host.Backups.CreateAsync(pen.Root, name, new BackupInfo($"Knížka {i:00}", "ALBI", BackupReason.Deleted), null, CancellationToken.None);
            File.Delete(pen.PathOf(name));
        }
        var panel = await ui.OpenBackupsAsync();
        await ui.WaitUntil(() => ui.BackupRows().Count > 3, "listed");
        await ui.SettleAsync();
        var frame = panel.GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains("dialog"));
        var before = Place(ui, frame);

        ui.Click(ui.ButtonWithText("Obnovit", ui.BackupRows()[0]));
        var transfers = ui.Host.MainViewModel.Transfers;
        await ui.WaitUntil(() => transfers.HasMessage && ui.Host.Pen.IsSettled, "restored");
        await ui.SettleAsync();
        ui.Screenshot("result");
        Assert.Equal(before, Place(ui, frame));
        Assert.True(before.Bottom < Place(ui, Named<Border>(ui, "Result")).Top, "the result is under the panel");

        transfers.IsResultInUse = false;
        transfers.HideMessage();
        await ui.SettleAsync();
        Assert.Equal(before, Place(ui, frame));
    }

    internal static async Task BackUpAsync(UiSession ui, FakePen pen, string file, string title, byte[]? content = null)
    {
        var there = File.Exists(pen.PathOf(file)) ? File.ReadAllBytes(pen.PathOf(file)) : null;
        pen.WithFile(file, content ?? Bytes(file, 2_000 + file[^5]));
        await ui.Host.Backups.CreateAsync(pen.Root, file, new BackupInfo(title, "ALBI", BackupReason.Deleted), null, CancellationToken.None);
        if (there is null) File.Delete(pen.PathOf(file));
        else pen.WithFile(file, there);
    }

    private static string FileOf(ListBoxItem row) => ((BackupItemViewModel)row.DataContext!).Entry.FileName;

    /// <summary>One restore ends well, the next one fails while the first result is still there, and the mouse is over the third button.</summary>
    [AvaloniaTheory]
    [InlineData(1180, 800, 12, false)]
    [InlineData(1180, 800, 6, false)]
    [InlineData(1100, 720, 5, false)]
    [InlineData(1180, 800, 12, true)] // something has failed before the panel was opened
    public async Task TheBackups_DoNotMove_WhenASuccessAndAFailureAreShown(int width, int height, int count, bool hasFailed)
    {
        await using var ui = await UiSession.StartAsync($"{nameof(TheBackups_DoNotMove_WhenASuccessAndAFailureAreShown)}-{width}-{count}-{hasFailed}");
        (ui.Window.Width, ui.Window.Height) = (width, height);
        var pen = FirstPen(ui);
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, VelkaKnihaHer, NotOnPen);
        for (var i = 0; i < count; i++) await BackUpAsync(ui, pen, $"kniha{i:00}.bnl", $"Knížka {i:00}");
        var transfers = ui.Host.MainViewModel.Transfers;
        if (hasFailed)
        {
            ui.Writer.Failing["velka_kniha_her_3000.bnl"] = new IOException("The device is not ready.");
            ui.Host.Pen.Upload(ui.Catalog.Book(VelkaKnihaHer));
            await ui.WaitUntil(() => transfers.HasFailure, "failed");
        }
        var panel = await ui.OpenBackupsAsync();
        await ui.WaitUntil(() => ui.BackupRows().Count > 3, "listed");
        await ui.SettleAsync();
        var frame = panel.GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains("dialog"));
        var before = Place(ui, frame);
        var rows = ui.BackupRows().OrderBy(r => Place(ui, r).Y).ToList();
        var (first, second) = (new TaskCompletionSource(), new TaskCompletionSource());
        ui.Writer.Delayed[FileOf(rows[0])] = first.Task;
        ui.Writer.Delayed[FileOf(rows[1])] = second.Task;
        if (!hasFailed) ui.Writer.Failing[FileOf(rows[1])] = new IOException("The device is not ready.");
        foreach (var row in rows.Take(2)) ui.Click(ui.ButtonWithText("Obnovit", row));
        var wanted = FileOf(rows[2]);
        var point = Place(ui, ui.ButtonWithText("Obnovit", rows[2])).Center;
        ui.Window.MouseMove(point);
        first.SetResult();
        await ui.WaitUntil(() => transfers.HasMessage, "restored");
        second.SetResult();
        await ui.WaitUntil(() => transfers.HasFailure && ui.Host.Pen.IsIdle && ui.Host.Pen.IsSettled, "the second one has ended");
        await ui.SettleAsync();
        ui.Screenshot("both");
        Assert.Equal(before.Position, Place(ui, frame).Position);
        Assert.True(Place(ui, frame).Bottom < Place(ui, Named<Border>(ui, "Result")).Top, "a result is over the panel");

        ui.Window.MouseDown(point, MouseButton.Left);
        ui.Window.MouseUp(point, MouseButton.Left);
        await ui.WaitUntil(() => File.Exists(pen.PathOf(wanted)), "the right one");
    }

    /// <summary>
    /// A recording waits for another attempt, and closing the message would throw it away. Meanwhile everything else must work: the
    /// buttons of the last books and files, and those at the bottom of the sidebar.
    /// </summary>
    [AvaloniaTheory]
    [InlineData(1180, 800, 1.0, AppPage.Library, AppPage.Pen)]
    [InlineData(1180, 800, 2.0, AppPage.Library, AppPage.Pen)]
    [InlineData(944, 700, 2.0, AppPage.Library)] // on the other page there is hardly any room for the list anyway
    [InlineData(944, 480, 1.5, AppPage.Library)]
    [InlineData(720, 480, 1.0, AppPage.Library, AppPage.Pen)]
    [InlineData(944, 480, 2.0)]
    public async Task AFailure_LeavesEverythingElseWithinReach(int width, int height, double zoom, params AppPage[] pages)
    {
        await using var ui = await UiSession.StartAsync($"{nameof(AFailure_LeavesEverythingElseWithinReach)}-{width}x{height}-{zoom}",
            catalog: new TestCatalog(more: 30), ejector: new FakeEjector());
        var pen = FirstPen(ui);
        for (var i = 0; i < 20; i++) pen.WithFile($"soubor{i:00}.bnl", Bytes($"x{i}", 1_000 + i));
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, VelkaKnihaHer, NotOnPen);
        (ui.Window.Width, ui.Window.Height) = (width, height);
        ui.Writer.Failing["Rec/Rec304.wav"] = new IOException("The device is not ready.");
        await RecordAsync(ui, 304, "Pohádka o Smolíčkovi");
        await ui.WaitUntil(() => ui.Host.MainViewModel.Transfers.HasFailure && ui.Host.Pen.IsIdle, "failed");
        ui.Host.MainViewModel.Zoom = zoom;
        await ui.SettleAsync();
        ui.Screenshot("whole");
        if (Find(ui, "FoldButton") is { } fold) ui.Click(fold); // it would do so itself after a while

        foreach (var page in pages)
        {
            ui.Show(page);
            await ui.SettleAsync();
            var scroll = page == AppPage.Library ? Named<ScrollViewer>(ui, "CardsScroller")
                : ui.PenList.GetVisualDescendants().OfType<ScrollViewer>().First();
            for (var i = 0; i < 3; i++) // a list learns how long it is on the way
            {
                scroll.ScrollToEnd();
                await ui.SettleAsync();
            }
            ui.Screenshot(page.ToString());
            var row = page == AppPage.Library ? ui.CatalogRow(Zverolekar) : ui.PenRow("Zverolekar.bnl");
            foreach (var button in row.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible && b.IsEffectivelyEnabled))
                AssertReachable(ui, button);
        }

        var sidebar = Named<Border>(ui, "Sidebar").GetVisualDescendants().OfType<Control>()
            .Where(c => c is Button or ComboBox or RadioButton && c.TemplatedParent is null && c.IsEffectivelyVisible && c.IsEffectivelyEnabled).ToList();
        Assert.Contains(sidebar, c => c.Name == "AboutButton");
        foreach (var control in sidebar)
        {
            control.BringIntoView();
            await ui.SettleAsync();
            AssertReachable(ui, control);
        }

        ui.Host.Failed.GiveUp(ui.Host.Failed.All.ToList());
        ui.Host.MainViewModel.Transfers.RefreshTexts();
        await ui.SettleAsync();
        Assert.Equal(default, Named<Panel>(ui, "Pages").Margin);
        Assert.Equal(default, MainWindow.GetRoomAtTheEnd(ui.PenList));
    }

    /// <summary>There it would cover half of the page for as long as the user does nothing about it.</summary>
    [AvaloniaFact]
    public async Task InASmallWindow_AFailureTakesOneLineAfterAWhile_AndAllOfItCanBeShownAgain()
    {
        await using var ui = await UiSession.StartAsync(nameof(InASmallWindow_AFailureTakesOneLineAfterAWhile_AndAllOfItCanBeShownAgain));
        await ui.ConnectAsync(FirstPen(ui));
        var time = TransferBar.FoldsAfter;
        TransferBar.FoldsAfter = TimeSpan.FromSeconds(0.7);
        try
        {
            ui.Writer.Failing["Rec/Rec304.wav"] = new IOException("The device is not ready.");
            await RecordAsync(ui, 304, "Pohádka o Smolíčkovi");
            await ui.WaitUntil(() => ui.Host.MainViewModel.Transfers.HasFailure, "failed");
            ui.Window.MouseMove(new Point(5, 5));
            await Task.Delay(900);
            await ui.SettleAsync();
            var text = Named<TextBlock>(ui, "FailureText");
            Assert.Null(Find(ui, "FoldButton")); // there is room for all of it
            var whole = text.Bounds.Height;

            (ui.Window.Width, ui.Window.Height) = (944, 480);
            ui.Host.MainViewModel.Zoom = 2;
            await ui.SettleAsync();
            var line = text.TextLayout.TextLines[0].Height;
            Assert.True(text.Bounds.Height > 2 * line);
            await ui.WaitUntil(() => text.Bounds.Height < 1.5 * line, "one line");
            ui.Screenshot("folded");
            var fold = Named<Button>(ui, "FoldButton");
            Assert.Equal("Zobrazit celou zprávu", AutomationProperties.GetName(fold));
            foreach (var name in new[] { "FoldButton", "RetryButton", "DismissFailureButton" }) AssertWhole(ui, Named<Button>(ui, name));

            fold.Focus(NavigationMethod.Tab);
            ui.PressKey(Key.Enter, PhysicalKey.Enter);
            await ui.SettleAsync();
            Assert.True(text.Bounds.Height > 2 * line);
            Assert.Equal("Zmenšit zprávu", AutomationProperties.GetName(fold));
            Assert.Same(fold, ui.Focused);
            await Task.Delay(900);
            await ui.SettleAsync();
            Assert.True(text.Bounds.Height > 2 * line, "folded while it is in use");
            Named<RadioButton>(ui, "LibraryNav").Focus(NavigationMethod.Tab);
            await ui.WaitUntil(() => text.Bounds.Height < 1.5 * line, "one line again");

            ui.Host.MainViewModel.Zoom = 1;
            (ui.Window.Width, ui.Window.Height) = (1180, 800);
            await ui.SettleAsync();
            Assert.Equal(whole, text.Bounds.Height);
        }
        finally
        {
            TransferBar.FoldsAfter = time;
        }
    }

    /// <summary>The buttons of the failure are more important than a result that goes away in a few seconds.</summary>
    [AvaloniaTheory]
    [InlineData("cs")]
    [InlineData("pl")]
    [InlineData("en")]
    public async Task ALongFailure_HasItsButtonsWithinReach_AlsoBelowAnotherResult(string language)
    {
        await using var ui = await UiSession.StartAsync($"{nameof(ALongFailure_HasItsButtonsWithinReach_AlsoBelowAnotherResult)}-{language}", language);
        await ui.ConnectAsync(FirstPen(ui));
        await RecordAsync(ui, 304, "Pohádka o Smolíčkovi a jeskyňkách, čte dědeček");
        await ui.WaitUntil(() => Item(ui, 304) is { HasSound: true, IsBusy: false }, "the first one is there");
        var transfers = ui.Host.MainViewModel.Transfers;
        ui.Writer.LosesOld = true;
        await RecordAsync(ui, 304, "Pohádka o Smolíčkovi a jeskyňkách, čte babička", 5);
        await ui.WaitUntil(() => transfers.HasFailure && ui.Host.Pen.IsIdle, "failed");
        ui.Writer.LosesOld = false;
        ui.Host.Pen.Upload(ui.Catalog.Book(VelkaKnihaHer));
        await ui.WaitUntil(() => transfers.HasMessage && ui.Host.Pen.IsIdle, "a book is uploaded");
        transfers.IsResultInUse = true; // otherwise it goes away
        ui.Show(AppPage.Library);

        foreach (var (width, height, zoom) in new[] { (720, 480, 1.0), (720, 480, 1.5), (720, 480, 2.0), (800, 500, 2.0), (944, 480, 2.0), (1008, 560, 2.0) })
        {
            (ui.Window.Width, ui.Window.Height) = (width, height);
            ui.Host.MainViewModel.Zoom = zoom;
            await ui.SettleAsync();
            ui.Screenshot($"{width}x{height}-{zoom}");
            foreach (var name in new[] { "RetryButton", "DismissFailureButton" }) AssertWhole(ui, Named<Button>(ui, name));
        }
    }

    /// <summary>The top edge stays only as long as the same panel is open in a window of the same size.</summary>
    [AvaloniaFact]
    public async Task EveryPanel_IsPlacedInTheMiddle()
    {
        await using var ui = await UiSession.StartAsync(nameof(EveryPanel_IsPlacedInTheMiddle));
        (ui.Window.Width, ui.Window.Height) = (1180, 800);
        var pen = FirstPen(ui);
        await ui.ConnectAsync(pen);
        for (var i = 0; i < 12; i++) await BackUpAsync(ui, pen, $"kniha{i:00}.bnl", $"Knížka {i:00}");
        ui.Show(AppPage.Sounds);
        await ui.WaitUntil(() => ui.Host.Sounds!.CanReadPen, "sounds read");
        async Task<double> HeightAsync(string panel)
        {
            await ui.SettleAsync();
            var frame = Place(ui, ui.Visible<Border>().Single(b => b.Classes.Contains("dialog")));
            Assert.True(Math.Abs(frame.Center.Y - ui.Window.ClientSize.Height / 2) < 2, $"{panel} is at {frame}");
            return frame.Height;
        }

        Item(ui, 304).OpenCommand.Execute(null);
        await ui.WaitUntil(() => ui.Visible<SoundRecorderView>().Any(), "recorder open");
        var recorder = await HeightAsync("the recorder");
        ui.Click(Named<Button>(ui, "RecordButton"));
        await ui.WaitUntil(() => ui.Microphone.IsOn, "records");
        ui.Click(Named<Button>(ui, "RecordButton"));
        await ui.WaitUntil(() => ui.Host.MainViewModel.Overlay.Panel is SoundEditorViewModel { IsPreparing: false }, "prepared");
        Assert.NotEqual(recorder, await HeightAsync("the new sound"));
        ui.Host.MainViewModel.Overlay.ClosePanel();
        await ui.OpenBackupsAsync();
        Assert.Equal(620, await HeightAsync("the backups"));
        ui.Window.Height = 900;
        await HeightAsync("the backups in a bigger window");
    }

    /// <summary>There is room for all of it above the failure, only not in the middle of the window.</summary>
    [AvaloniaFact]
    public async Task APanelOpenedNextToAFailure_IsRatherHigherUpThanShorter()
    {
        await using var ui = await UiSession.StartAsync(nameof(APanelOpenedNextToAFailure_IsRatherHigherUpThanShorter));
        (ui.Window.Width, ui.Window.Height) = (1180, 740);
        var pen = FirstPen(ui);
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, VelkaKnihaHer, NotOnPen);
        for (var i = 0; i < 12; i++) await BackUpAsync(ui, pen, $"kniha{i:00}.bnl", $"Knížka {i:00}");
        ui.Writer.Failing["velka_kniha_her_3000.bnl"] = new IOException("The device is not ready.");
        ui.Host.Pen.Upload(ui.Catalog.Book(VelkaKnihaHer));
        await ui.WaitUntil(() => ui.Host.MainViewModel.Transfers.HasFailure, "failed");
        await ui.OpenBackupsAsync();
        await ui.SettleAsync();
        ui.Screenshot("both");

        var panel = Place(ui, ui.Visible<Border>().Single(b => b.Classes.Contains("dialog")));
        Assert.Equal(620, panel.Height);
        Assert.InRange(panel.Top, 0, (740 - 620) / 2 - 1);
        Assert.True(panel.Bottom < Place(ui, Named<Border>(ui, "FailureBox")).Top);
    }

    /// <summary>The microphone is on, and the user is just about to end the recording.</summary>
    [AvaloniaTheory]
    [InlineData(720, 480, 1.0)]
    [InlineData(1180, 800, 1.5)]
    public async Task TheStopButton_StaysUnderTheMouse_WhenResultsCome(int width, int height, double zoom)
    {
        await using var ui = await UiSession.StartAsync($"{nameof(TheStopButton_StaysUnderTheMouse_WhenResultsCome)}-{width}");
        await ui.ConnectAsync(ui.NewPen("pen").WithFile("neznama.bnl", Bytes("unknown", 1_234)));
        await WaitForMatchedPen(ui, VelkaKnihaHer, NotOnPen);
        ui.Show(AppPage.Sounds);
        await ui.WaitUntil(() => ui.Host.Sounds!.CanReadPen, "read");
        (ui.Window.Width, ui.Window.Height) = (width, height);
        ui.Host.MainViewModel.Zoom = zoom;
        var (first, second) = (new TaskCompletionSource(), new TaskCompletionSource());
        ui.Writer.Delayed["velka_kniha_her_3000.bnl"] = first.Task;
        ui.Writer.Delayed["doprava_1001.bnl"] = second.Task;
        ui.Writer.Failing["doprava_1001.bnl"] = new IOException("The device is not ready.");
        foreach (var book in new[] { VelkaKnihaHer, Doprava }) ui.Host.Pen.Upload(ui.Catalog.Book(book));
        Item(ui, 304).OpenCommand.Execute(null);
        await ui.WaitUntil(() => ui.Visible<SoundRecorderView>().Any(), "recorder open");
        await ui.SettleAsync();
        ui.Click(Named<Button>(ui, "RecordButton"));
        await ui.WaitUntil(() => ui.Microphone.IsOn, "records");
        await ui.SettleAsync();
        var before = Place(ui, Named<Button>(ui, "RecordButton"));

        first.SetResult();
        await ui.WaitUntil(() => ui.Host.MainViewModel.Transfers.HasMessage, "uploaded");
        second.SetResult();
        await ui.WaitUntil(() => ui.Host.MainViewModel.Transfers.HasFailure, "failed");
        await ui.SettleAsync();
        ui.Screenshot("both");

        Assert.Equal(before, Place(ui, Named<Button>(ui, "RecordButton")));
        ui.Click(Named<Button>(ui, "RecordButton"));
        await ui.WaitUntil(() => !ui.Microphone.IsOn, "stopped");
    }

    /// <summary>What a restored file replaces gets a backup of its own, which comes to the top of the list.</summary>
    [AvaloniaTheory]
    [InlineData(5)] // all of them can be seen
    [InlineData(12)]
    public async Task ANewBackup_ComesToTheTopOnlyWhenTheMouseIsElsewhere(int count)
    {
        await using var ui = await UiSession.StartAsync($"{nameof(ANewBackup_ComesToTheTopOnlyWhenTheMouseIsElsewhere)}-{count}");
        var pen = FirstPen(ui);
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, Doprava, "V tužce");
        for (var i = 0; i < count; i++) await BackUpAsync(ui, pen, $"kniha{i:00}.bnl", $"Knížka {i:00}");
        await BackUpAsync(ui, pen, "neznama.bnl", "Dřívější", Bytes("earlier", 1_500));
        await ui.OpenBackupsAsync();
        await ui.WaitUntil(() => ui.BackupRows().Count > 5, "listed");
        await ui.SettleAsync();
        List<ListBoxItem> Rows() => ui.BackupRows().OrderBy(r => Place(ui, r).Y).ToList();
        string Title(int row) => ((BackupItemViewModel)Rows()[row].DataContext!).Title;
        Assert.Equal("Dřívější", Title(0));
        var writing = new TaskCompletionSource();
        ui.Writer.Delayed["neznama.bnl"] = writing.Task;
        ui.Click(ui.ButtonWithText("Obnovit", Rows()[0]));
        var wanted = FileOf(Rows()[3]);
        var button = ui.ButtonWithText("Obnovit", Rows()[3]);
        ui.Hover(button);

        writing.SetResult();
        await ui.WaitUntil(() => ui.Host.Backups.List().Count == count + 2 && ui.Host.Pen.IsSettled, "a new one is there");
        await ui.SettleAsync();
        Assert.Equal("Dřívější", Title(0));
        var point = Place(ui, button).Center;
        ui.Window.MouseDown(point, MouseButton.Left);
        ui.Window.MouseUp(point, MouseButton.Left);
        await ui.WaitUntil(() => File.Exists(pen.PathOf(wanted)), "the right one");

        ui.Window.MouseMove(new Point(5, 5));
        await ui.WaitUntil(() => ((BackupsViewModel)ui.Host.MainViewModel.Overlay.Panel!).Items.Count == count + 2, "now it is in the list");
        await ui.SettleAsync();
        Assert.NotEqual("Dřívější", Title(0));
    }

    /// <summary>The mouse is over a card, and the result of another transfer appears just there.</summary>
    [AvaloniaFact]
    public async Task AClickInTheMomentAResultAppears_IsNotForItsButtons()
    {
        await using var ui = await UiSession.StartAsync(nameof(AClickInTheMomentAResultAppears_IsNotForItsButtons));
        var pen = FirstPen(ui);
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, Doprava, "V tužce");
        TransferBar.ClicksPass = TimeSpan.FromSeconds(1);
        try
        {
            var transfers = ui.Host.MainViewModel.Transfers;
            ui.Host.Pen.Files.Single(f => f.File.Name == "neznama.bnl").DeleteCommand.Execute(null);
            await ui.WaitUntil(() => ui.Dialog is not null, "asks");
            ui.ConfirmDialog(confirm: true);
            await ui.WaitUntil(() => transfers.CanUndo && ui.Host.Pen.IsIdle, "deleted");
            await ui.SettleAsync();
            var undo = ui.ButtonWithText("Vrátit zpět");

            ui.Click(undo);
            Assert.True(transfers.CanUndo); // it was not meant for the button

            await Task.Delay(1_200);
            ui.Click(undo);
            await ui.WaitUntil(() => File.Exists(pen.PathOf("neznama.bnl")), "this one was");
        }
        finally
        {
            TransferBar.ClicksPass = TimeSpan.Zero;
        }
    }

    /// <summary>At 200 % there is more of the message than of the window; it must be readable and possible to close.</summary>
    [AvaloniaTheory]
    [InlineData("cs")]
    [InlineData("pl")]
    public async Task ResultsOnAPage_CanBeReadAndUsed_InEveryWindow(string language)
    {
        await using var ui = await UiSession.StartAsync($"{nameof(ResultsOnAPage_CanBeReadAndUsed_InEveryWindow)}-{language}", language);
        await ui.ConnectAsync(ui.NewPen("pen"));
        ui.Writer.Failing["Rec/Rec304.wav"] = new Core.Pen.PenUnavailableException("unplugged");
        await RecordAsync(ui, 304, "Pohádka o Smolíčkovi a jeskyňkách, čte dědeček");
        await ui.WaitUntil(() => ui.Host.MainViewModel.Transfers.HasFailure, "failed");
        ui.Show(AppPage.Library);
        foreach (var (width, height, zoom) in new[] { (720, 480, 1.0), (720, 480, 1.25), (720, 480, 2.0), (944, 480, 2.0), (1008, 700, 2.0), (1180, 800, 1.75), (1180, 800, 2.0), (1366, 728, 2.0) })
        {
            (ui.Window.Width, ui.Window.Height) = (width, height);
            ui.Host.MainViewModel.Zoom = zoom;
            await ui.SettleAsync();
            ui.Screenshot($"{width}x{height}-{zoom}");
            foreach (var name in new[] { "RetryButton", "DismissFailureButton" }) AssertWhole(ui, Named<Button>(ui, name));
            var text = Named<TextBlock>(ui, "FailureText");
            Assert.True(text.Bounds.Width >= 180, $"{width}x{height} {zoom}: the text has only {text.Bounds.Width}");
            Assert.True(new Rect(ui.Window.ClientSize).Contains(Place(ui, text)), $"{width}x{height} {zoom}: the text is at {Place(ui, text)}");
        }
    }

    /// <summary>Nothing of it is cut off, neither its text.</summary>
    internal static void AssertWhole(UiSession ui, Control control)
    {
        AssertReachable(ui, control);
        var needed = control.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible)
            .Select(t => (t.Text, Needs: t.TextLayout.WidthIncludingTrailingWhitespace, Has: t.Bounds.Width)).FirstOrDefault(t => t.Needs > t.Has + 1);
        Assert.True(needed.Text is null, $"'{needed.Text}' needs {needed.Needs} and has {needed.Has}");
        var shown = control.GetTransformedBounds()!.Value;
        var whole = shown.Bounds.TransformToAABB(shown.Transform);
        Assert.True(shown.Clip.Inflate(1).Contains(whole), $"{control.Name} is at {whole}, but only {shown.Clip} can be seen");
    }

    internal static void AssertReachable(UiSession ui, Control button)
    {
        var center = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), ui.Window)!.Value;
        var hit = ui.Window.InputHitTest(center) as Visual;
        Assert.True(hit == button || hit is not null && button.IsVisualAncestorOf(hit),
            $"{button.Name} at {center} is under {hit?.FindAncestorOfType<UserControl>(includeSelf: true)?.GetType().Name}");
    }

    // ---- from the backups ----

    [AvaloniaFact]
    public async Task ARestoredSong_DoesNotReplaceAnotherOne_ThatHasGotItsShortName()
    {
        await using var ui = await UiSession.StartAsync(nameof(ARestoredSong_DoesNotReplaceAnotherOne_ThatHasGotItsShortName));
        var pen = ui.NewPen("pen");
        await ui.ConnectAsync(pen);
        ui.Show(AppPage.Sounds);
        await ui.WaitUntil(() => ui.Host.Sounds!.CanReadPen, "sounds read");
        ui.Click(Named<RadioButton>(ui, "MusicTab"));
        IEnumerable<string> Titles() => ui.Host.Sounds!.Music.Where(m => !m.IsBusy).Select(m => m.Title).Order();
        async Task AddAsync(string title, string content)
        {
            var path = Path.GetFullPath(Path.Combine(ui.Paths.Root, "..", title + ".mp3"));
            File.WriteAllText(path, content);
            ui.Host.Sounds!.Add([path]);
            await ui.WaitUntil(() => ui.Host.MainViewModel.Overlay.Panel is SoundEditorViewModel { IsPreparing: false }, "prepared");
            ui.Click(Named<Button>(ui, "UploadButton"));
            await ui.WaitUntil(() => Titles().Contains(title), title);
        }
        await AddAsync("Pohádka o Smolíčkovi", "smolicek");
        ui.Host.Sounds!.Music.Single().DeleteCommand.Execute(null);
        await ui.WaitUntil(() => ui.Dialog is not null, "asks");
        ui.ConfirmDialog(confirm: true);
        await ui.WaitUntil(() => !Titles().Any() && ui.Host.Pen.IsIdle, "deleted");
        await AddAsync("Pohádka o Budulínkovi", "budulinek is longer");
        Assert.Equal(["Pohadka_o.mp3"], FilesOn(pen));

        var panel = await ui.OpenBackupsAsync();
        await ui.WaitUntil(() => ui.BackupRows().Count == 1, "listed");
        ui.Click(ui.ButtonWithText("Obnovit", panel));

        await ui.WaitUntil(() => Titles().SequenceEqual(["Pohádka o Budulínkovi", "Pohádka o Smolíčkovi"]), "both are there, with their names");
        Assert.Equal(["Pohadka_o.mp3", "Pohadka_o2.mp3"], FilesOn(pen));
        Assert.Equal("smolicek", File.ReadAllText(pen.PathOf("Pohadka_o2.mp3")));
        Assert.Single(ui.Host.Backups.List());
    }

    /// <summary>A song waits for another attempt, and the one restored meanwhile would have the same short name.</summary>
    [AvaloniaFact]
    public async Task ARestoredSong_DoesNotTakeTheNameOfOneThatWaitsForAnotherAttempt()
    {
        await using var ui = await UiSession.StartAsync(nameof(ARestoredSong_DoesNotTakeTheNameOfOneThatWaitsForAnotherAttempt));
        var pen = ui.NewPen("pen");
        await ui.ConnectAsync(pen);
        ui.Show(AppPage.Sounds);
        await ui.WaitUntil(() => ui.Host.Sounds!.CanReadPen, "sounds read");
        ui.Click(Named<RadioButton>(ui, "MusicTab"));
        var transfers = ui.Host.MainViewModel.Transfers;
        await SendAndDeleteAsync(ui, "Pohádka o Smolíčkovi", "smolicek");
        ui.Writer.Failing["Pohadka_o.mp3"] = new IOException("The device is not ready.");
        await SendAsync(ui, "Pohádka o Budulínkovi", "budulinek is longer");
        await ui.WaitUntil(() => transfers.HasFailure && ui.Host.Pen.IsIdle, "failed");
        ui.Writer.Failing.Clear();

        var panel = await ui.OpenBackupsAsync();
        await ui.WaitUntil(() => ui.BackupRows().Count == 1 && ui.ButtonWithText("Obnovit", panel).IsEffectivelyEnabled, "listed");
        ui.Click(ui.ButtonWithText("Obnovit", panel));
        await ui.WaitUntil(() => FilesOn(pen).Length == 1 && ui.Host.Pen.IsIdle, "restored");
        ui.Host.MainViewModel.Overlay.ClosePanel();
        await ui.SettleAsync();
        ui.Click(ui.ButtonWithText("Zkusit znovu"));

        await ui.WaitUntil(() => Songs(ui).SequenceEqual(["Pohádka o Budulínkovi", "Pohádka o Smolíčkovi"]), "both are there");
        Assert.False(transfers.HasFailure);
        Assert.Equal(["Pohadka_o.mp3", "Pohadka_o2.mp3"], FilesOn(pen));
    }

    private static IEnumerable<string> Songs(UiSession ui) => ui.Host.Sounds!.Music.Where(m => !m.IsBusy).Select(m => m.Title).Order();

    private static async Task SendAsync(UiSession ui, string title, string content)
    {
        var path = Path.GetFullPath(Path.Combine(ui.Paths.Root, "..", title + ".mp3"));
        File.WriteAllText(path, content);
        ui.Host.Sounds!.Add([path]);
        await ui.WaitUntil(() => ui.Host.MainViewModel.Overlay.Panel is SoundEditorViewModel { IsPreparing: false }, "prepared");
        ui.Click(Named<Button>(ui, "UploadButton"));
    }

    private static async Task SendAndDeleteAsync(UiSession ui, string title, string content)
    {
        await SendAsync(ui, title, content);
        await ui.WaitUntil(() => Songs(ui).Contains(title), title);
        ui.Host.Sounds!.Music.Single().DeleteCommand.Execute(null);
        await ui.WaitUntil(() => ui.Dialog is not null, "asks");
        ui.ConfirmDialog(confirm: true);
        await ui.WaitUntil(() => !Songs(ui).Any() && ui.Host.Pen.IsIdle && ui.Host.MainViewModel.Transfers.CanUndo, "deleted");
    }

    /// <summary>"Undo" has failed and waits for another attempt. A new song must not get the short name of the old one.</summary>
    [AvaloniaFact]
    public async Task ANewSong_DoesNotTakeTheNameOfOneThatWaitsToBeRestored()
    {
        await using var ui = await UiSession.StartAsync(nameof(ANewSong_DoesNotTakeTheNameOfOneThatWaitsToBeRestored));
        var pen = ui.NewPen("pen");
        await ui.ConnectAsync(pen);
        ui.Show(AppPage.Sounds);
        await ui.WaitUntil(() => ui.Host.Sounds!.CanReadPen, "sounds read");
        ui.Click(Named<RadioButton>(ui, "MusicTab"));
        var transfers = ui.Host.MainViewModel.Transfers;
        await SendAndDeleteAsync(ui, "Pohádka o Smolíčkovi", "smolicek");
        ui.Writer.Failing["Pohadka_o.mp3"] = new IOException("The device is not ready.");
        ui.Click(ui.ButtonWithText("Vrátit zpět"));
        await ui.WaitUntil(() => transfers.HasFailure && ui.Host.Pen.IsIdle, "failed");
        ui.Writer.Failing.Clear();

        await SendAsync(ui, "Pohádka o Budulínkovi", "budulinek is longer");
        await ui.WaitUntil(() => Songs(ui).Contains("Pohádka o Budulínkovi"), "another one");
        ui.Click(ui.ButtonWithText("Zkusit znovu"));

        await ui.WaitUntil(() => Songs(ui).SequenceEqual(["Pohádka o Budulínkovi", "Pohádka o Smolíčkovi"]), "both are there");
        Assert.False(transfers.HasFailure);
        Assert.Equal(["Pohadka_o.mp3", "Pohadka_o2.mp3"], FilesOn(pen));
        Assert.Equal("smolicek", File.ReadAllText(pen.PathOf("Pohadka_o.mp3")));
    }

    /// <summary>The same with a sticker: a new recording is not offered the one an old recording is going to come back to.</summary>
    [AvaloniaFact]
    public async Task ANewRecording_IsNotOfferedTheStickerOfOneThatWaitsToBeRestored()
    {
        await using var ui = await UiSession.StartAsync(nameof(ANewRecording_IsNotOfferedTheStickerOfOneThatWaitsToBeRestored));
        await ui.ConnectAsync(ui.NewPen("pen"));
        await RecordAsync(ui, 301, "Babička");
        await ui.WaitUntil(() => Item(ui, 301) is { HasSound: true, IsBusy: false }, "recorded");
        Item(ui, 301).DeleteCommand.Execute(null);
        await ui.WaitUntil(() => ui.Dialog is not null, "asks");
        ui.ConfirmDialog(confirm: true);
        var transfers = ui.Host.MainViewModel.Transfers;
        await ui.WaitUntil(() => transfers.CanUndo && Item(ui, 301) is { HasSound: false, IsBusy: false }, "deleted");
        ui.Writer.Failing["Rec/Rec301.wav"] = new IOException("The device is not ready.");
        ui.Click(ui.ButtonWithText("Vrátit zpět"));
        await ui.WaitUntil(() => transfers.HasFailure && Item(ui, 301) is { IsBusy: false }, "failed");

        ui.PressKey(Key.N, PhysicalKey.N, RawInputModifiers.Control);
        await ui.WaitUntil(() => ui.Visible<SoundRecorderView>().Any(), "recorder open");
        ui.Click(Named<Button>(ui, "RecordButton"));
        await ui.WaitUntil(() => ui.Microphone.IsOn, "records");
        ui.Click(Named<Button>(ui, "RecordButton"));
        await ui.WaitUntil(() => ui.Host.MainViewModel.Overlay.Panel is SoundEditorViewModel { IsPreparing: false }, "prepared");

        Assert.Equal(302, ((SoundEditorViewModel)ui.Host.MainViewModel.Overlay.Panel!).Target?.Number);
    }

    /// <summary>One book is missing on the pen, another one has only not been updated.</summary>
    [AvaloniaFact]
    public async Task TheWindowSays_WhichBookIsMissing()
    {
        await using var ui = await UiSession.StartAsync(nameof(TheWindowSays_WhichBookIsMissing));
        var pen = ui.NewPen("pen").WithFile("Doprava_1001.bnl", Bytes("old doprava", 5_000)).WithFile("Zverolekar.bnl", OldZverolekar);
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, Doprava, "Starší v tužce");
        var transfers = ui.Host.MainViewModel.Transfers;
        ui.Writer.LosesOld = true;
        ui.Click(ui.ButtonWithText("Aktualizovat", ui.CatalogRow(Doprava)));
        await ui.WaitUntil(() => transfers.HasFailure && ui.Host.Pen.IsSettled, "failed");
        Assert.EndsWith("Původní soubor v tužce chybí, najdete ho v okně Zálohy.", transfers.Failure);

        ui.Writer.LosesOld = false;
        ui.Writer.Failing["zverolekar_2600.bnl"] = new IOException("The device is not ready.");
        await WaitForMatchedPen(ui, Zverolekar, "Starší v tužce");
        ui.Click(ui.ButtonWithText("Aktualizovat", ui.CatalogRow(Zverolekar)));
        await ui.WaitUntil(() => transfers.Failure!.StartsWith("Nepodařilo se nahrát " + Zverolekar, StringComparison.Ordinal), "failed as well");

        Assert.EndsWith($"(celkem nedokončených: 2). V tužce teď něco chybí ({Doprava}), najdete to v okně Zálohy.", transfers.Failure);
        Assert.True(File.Exists(pen.PathOf("Zverolekar.bnl")));
    }

    /// <summary>The old recording is among the backups; the new one is only here, and whoever closes the message throws it away.</summary>
    [AvaloniaFact]
    public async Task TheWindowSays_WhichRecordingIsMissing()
    {
        await using var ui = await UiSession.StartAsync(nameof(TheWindowSays_WhichRecordingIsMissing));
        await ui.ConnectAsync(FirstPen(ui));
        await RecordAsync(ui, 304, "Babička");
        await ui.WaitUntil(() => Item(ui, 304) is { HasSound: true, IsBusy: false }, "the first one is there");
        var transfers = ui.Host.MainViewModel.Transfers;
        ui.Writer.LosesOld = true;
        await RecordAsync(ui, 304, "Děda", 5);
        await ui.WaitUntil(() => transfers.HasFailure && ui.Host.Pen.IsIdle, "failed");
        ui.Writer.LosesOld = false;
        ui.Writer.Failing["velka_kniha_her_3000.bnl"] = new IOException("The device is not ready.");
        ui.Show(AppPage.Library);
        await WaitForMatchedPen(ui, VelkaKnihaHer, NotOnPen);
        ui.Host.Pen.Upload(ui.Catalog.Book(VelkaKnihaHer));
        await ui.WaitUntil(() => transfers.Failure!.StartsWith("Nepodařilo se nahrát " + VelkaKnihaHer, StringComparison.Ordinal), "failed as well");

        Assert.Contains("V tužce teď něco chybí (REC304 · Babička), najdete to v okně Zálohy.", transfers.Failure);
        Assert.Equal(["REC304 · Babička"], ui.Host.Backups.List().Select(b => b.Title));
    }

    [AvaloniaFact]
    public async Task TwoVersionsOfARecording_AreRestoredOneAfterTheOther()
    {
        await using var ui = await UiSession.StartAsync(nameof(TwoVersionsOfARecording_AreRestoredOneAfterTheOther));
        await ui.ConnectAsync(ui.NewPen("pen"));
        foreach (var (name, seconds) in new[] { ("Jedna", 2), ("Dva", 3), ("Tři", 5) })
        {
            await RecordAsync(ui, 304, name, seconds);
            await ui.WaitUntil(() => Item(ui, 304).Title == name && !Item(ui, 304).IsBusy, name);
        }
        await ui.OpenBackupsAsync();
        await ui.WaitUntil(() => ui.BackupRows().Count == 2 && ui.Host.Pen.IsIdle, "two backups");
        Button Restore(string name) => ui.ButtonWithText("Obnovit", ui.BackupRows().Single(r => ((BackupItemViewModel)r.DataContext!).Title.EndsWith(name, StringComparison.Ordinal)));
        var writing = new TaskCompletionSource();
        ui.Writer.Delayed["Rec/Rec304.wav"] = writing.Task;

        ui.Click(Restore("Jedna"));
        Assert.False(Restore("Dva").IsEffectivelyEnabled); // nobody knows what it would replace
        writing.SetResult();
        await ui.WaitUntil(() => Item(ui, 304) is { Title: "Jedna", IsBusy: false } && Restore("Dva").IsEffectivelyEnabled, "the first one");
        ui.Click(Restore("Dva"));
        await ui.WaitUntil(() => Item(ui, 304) is { Title: "Dva", IsBusy: false }, "the second one");

        Assert.False(ui.Host.MainViewModel.Transfers.HasFailure);
        Assert.Contains("REC304 · Tři", ui.Host.Backups.List().Select(b => b.Title));
    }

    [AvaloniaFact]
    public async Task ABackup_CannotBeRestored_BeforeThePenIsRead()
    {
        await using var ui = await UiSession.StartAsync(nameof(ABackup_CannotBeRestored_BeforeThePenIsRead));
        var (first, other) = (ui.NewPen("pen1").WithFile("doprava_1001.bnl", ui.Catalog.Content(Doprava)),
            ui.NewPen("pen2").WithFile("doprava_1001.bnl", Bytes("another version", 4_444)));
        await ui.ConnectAsync(first);
        await ui.ConnectAsync(other);
        await WaitForMatchedPen(ui, Doprava, "V tužce");
        var backup = await ui.Host.Backups.CreateAsync(first.Root, "doprava_1001.bnl", new BackupInfo(Doprava, "ALBI", BackupReason.Replaced), null, CancellationToken.None);
        var pen = ui.Host.Pen;
        Assert.True(pen.CanRestoreNow(backup));
        var before = new List<bool>();
        pen.PropertyChanged += (_, e) =>
        {
            if (pen.SelectedPen?.Root == other.Root && !pen.HasContent) before.Add(pen.CanRestoreNow(backup));
        };

        await ui.DisconnectAsync(first);
        await ui.WaitUntil(() => pen.SelectedPen?.Root == other.Root && pen.CanRestoreNow(backup), "the other one is read");
        Assert.NotEmpty(before);
        Assert.DoesNotContain(true, before);
        pen.Restore(backup);

        await ui.WaitUntil(() => File.ReadAllBytes(other.PathOf("doprava_1001.bnl")).SequenceEqual(ui.Catalog.Content(Doprava)), "restored");
        await ui.WaitUntil(() => ui.Host.Backups.List().Count == 2, "what was there has a backup");
    }

    // ---- ejecting ----

    [AvaloniaFact]
    public async Task AFailedEject_IsToldOfThatPen_AndOnlyUntilTheUserGoesOn()
    {
        var answer = new TaskCompletionSource();
        await using var ui = await UiSession.StartAsync(nameof(AFailedEject_IsToldOfThatPen_AndOnlyUntilTheUserGoesOn),
            ejector: new FakeEjector { Delay = answer.Task, OnEject = _ => false });
        var (first, other) = (FirstPen(ui), SecondPen(ui));
        await ui.ConnectAsync(first);
        await ui.ConnectAsync(other);
        await WaitForMatchedPen(ui, Doprava, "V tužce");
        const string busy = "Tužku ještě něco používá. Zkuste to za chvíli.";
        ui.Click(ui.ButtonWithText("Vysunout"));
        await ui.SelectPenAsync(other);
        answer.SetResult();
        await ui.WaitUntil(() => !ui.Host.Pen.IsEjecting, "answered");
        Assert.NotEqual(busy, ui.Host.Pen.CardText);

        await ui.SelectPenAsync(first);
        await ui.WaitUntil(() => ui.Host.Pen.CardText == busy, "told of the right one");
        await WaitForMatchedPen(ui, VelkaKnihaHer, NotOnPen);
        ui.Click(ui.ButtonWithText("Nahrát", ui.CatalogRow(VelkaKnihaHer)));
        await WaitForMatchedPen(ui, VelkaKnihaHer, "V tužce");
        Assert.Equal("Připojená", ui.Host.Pen.CardText);
    }
}
