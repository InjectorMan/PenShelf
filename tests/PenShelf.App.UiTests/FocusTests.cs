using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PenShelf.App.UiTests.Fakes;
using PenShelf.App.ViewModels;
using PenShelf.App.Views;
using PenShelf.Core.Backups;
using static PenShelf.App.UiTests.Fakes.TestCatalog;
using static PenShelf.App.UiTests.MainWindowTests;

namespace PenShelf.App.UiTests;

/// <summary>
/// Where the focus goes when the control that had it is gone. Somebody with a mouse should not notice anything: the list does
/// not move and nothing gets selected; with the keyboard it is always clear what the keys work with.
/// </summary>
public sealed class FocusTests
{
    private static async Task<UiSession> StartAsync(string name, int moreBooks = 0, FakeEjector? ejector = null)
    {
        var ui = await UiSession.StartAsync(name, catalog: new TestCatalog(more: moreBooks), ejector: ejector);
        await ui.ConnectAsync(FirstPen(ui));
        await WaitForMatchedPen(ui, Doprava, "V tužce");
        return ui;
    }

    private static ScrollViewer Cards(UiSession ui) => ui.Window.GetVisualDescendants().OfType<ScrollViewer>().Single(s => s.Name == "CardsScroller");

    private static async Task ScrollAsync(UiSession ui, double to)
    {
        Cards(ui).Offset = new Vector(0, to);
        await ui.SettleAsync();
    }

    private static T Named<T>(UiSession ui, string name) where T : Control =>
        ui.Window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name && c.IsEffectivelyVisible);

    [AvaloniaFact]
    public async Task ACardThatLeavesTheFilter_DoesNotMoveTheListUnderTheMouse()
    {
        await using var ui = await StartAsync(nameof(ACardThatLeavesTheFilter_DoesNotMoveTheListUnderTheMouse), moreBooks: 60);
        ui.ClickChip<CatalogPanel>("Není v tužce");
        await ui.SettleAsync();
        var writing = new TaskCompletionSource();
        ui.Writer.Delayed["kniha_000.bnl"] = writing.Task;
        ui.Click(ui.ButtonWithText("Nahrát", ui.CatalogRow("Kniha 000")));
        await ui.SettleAsync();
        await ScrollAsync(ui, 1200);

        writing.SetResult();
        await ui.WaitUntil(() => !ui.CatalogTitles().Contains("Kniha 000"), "it has left");
        await ui.SettleAsync();

        Assert.Equal(1200, Cards(ui).Offset.Y);
        Assert.Null(ui.Host.Catalog.SelectedBook); // Ctrl+U would upload it without a question
        Assert.IsType<ListBoxItem>(ui.Focused);
        Assert.DoesNotContain(ui.Window.GetVisualDescendants().OfType<Control>(), ToolTip.GetIsOpen);
        ui.PressKey(Key.Down, PhysicalKey.ArrowDown);
        Assert.NotNull(ui.Host.Catalog.SelectedBook); // the arrow keys go on from what is on the screen
        Assert.InRange(Cards(ui).Offset.Y, 900, 1700);
    }

    [AvaloniaTheory]
    [InlineData("Obnovit")]
    [InlineData("Vysunout")]
    public async Task AButtonThatGoesAway_DoesNotMoveTheListToTheSelectedCard(string button)
    {
        await using var ui = await StartAsync($"{nameof(AButtonThatGoesAway_DoesNotMoveTheListToTheSelectedCard)}-{button}", moreBooks: 60, ejector: new FakeEjector());
        ui.Click(ui.CatalogRow(Atlas));
        await ScrollAsync(ui, 1500);

        ui.Click(button == "Obnovit" ? ui.ButtonWithText(button, ui.Single<CatalogPanel>()) : ui.ButtonWithText(button));
        await ui.SettleAsync();
        await Task.Delay(1_200); // the time a button gets to come back
        await ui.SettleAsync();

        Assert.Equal(1500, Cards(ui).Offset.Y);
        Assert.Equal(Atlas, ui.Host.Catalog.SelectedBook?.Title);
        Assert.NotNull(ui.Focused);
    }

    [AvaloniaFact]
    public async Task AButtonThatIsDisabledForAMoment_KeepsTheFocus()
    {
        await using var ui = await StartAsync(nameof(AButtonThatIsDisabledForAMoment_KeepsTheFocus), moreBooks: 60);
        await ScrollAsync(ui, 900);
        var refresh = ui.ButtonWithText("Obnovit", ui.Single<CatalogPanel>());
        refresh.Focus(NavigationMethod.Tab);

        ui.PressKey(Key.Enter, PhysicalKey.Enter);
        await ui.WaitUntil(() => ui.Focused == refresh && refresh.IsEffectivelyEnabled, "back on the button");

        Assert.Equal(900, Cards(ui).Offset.Y);
        Assert.Null(ui.Host.Catalog.SelectedBook);
    }

    /// <summary>A slow server. Who does not want to wait goes on from the list.</summary>
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AButtonThatIsDisabledForLong_GetsTheFocusBack_UnlessAKeyIsPressed(bool goesOn)
    {
        await using var ui = await StartAsync($"{nameof(AButtonThatIsDisabledForLong_GetsTheFocusBack_UnlessAKeyIsPressed)}-{goesOn}", moreBooks: 60);
        await ScrollAsync(ui, 900);
        var refresh = ui.ButtonWithText("Obnovit", ui.Single<CatalogPanel>());
        refresh.Focus(NavigationMethod.Tab);
        var answer = new TaskCompletionSource();
        ui.Server.Delayed[Url] = answer.Task;
        ui.PressKey(Key.Enter, PhysicalKey.Enter);
        await ui.WaitUntil(() => !refresh.IsEffectivelyEnabled, "refreshes");
        await Task.Delay(1_600);
        await ui.SettleAsync();
        Assert.Equal(900, Cards(ui).Offset.Y);
        Assert.Null(ui.Host.Catalog.SelectedBook);

        if (goesOn)
        {
            ui.PressKey(Key.Tab, PhysicalKey.Tab);
            Assert.IsType<ListBoxItem>(ui.Focused);
            Assert.NotNull(ui.Host.Catalog.SelectedBook);
        }
        answer.SetResult();
        await ui.WaitUntil(() => refresh.IsEffectivelyEnabled, "done");
        await Task.Delay(200);
        await ui.SettleAsync();

        if (goesOn) Assert.IsType<ListBoxItem>(ui.Focused);
        else Assert.Same(refresh, ui.Focused);
    }

    /// <summary>The notice about newer versions goes away with the last update, and comes with a pen that has an older one.</summary>
    [AvaloniaFact]
    public async Task TheCards_StayWhereTheyAre_WhenTheNoticeAboveThemComesOrGoes()
    {
        await using var ui = await UiSession.StartAsync(nameof(TheCards_StayWhereTheyAre_WhenTheNoticeAboveThemComesOrGoes), catalog: new TestCatalog(more: 60));
        var pen = ui.NewPen("pen").WithFile("Zverolekar.bnl", Bytes("old zverolekar", 6_500));
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, Zverolekar, "Starší v tužce");
        var notice = ui.Window.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "UpdatesNotice");
        Assert.True(notice.IsEffectivelyVisible);
        await ScrollAsync(ui, 1200);
        var button = ui.ButtonWithText("Nahrát", ui.CatalogRow("Kniha 030"));
        Point Place() => button.TranslatePoint(default, ui.Window)!.Value;
        var before = Place();

        ui.Host.Pen.Upload(ui.Catalog.Book(Zverolekar));
        await ui.WaitUntil(() => !notice.IsEffectivelyVisible && ui.Host.Pen.IsSettled, "all are up to date");
        await ui.SettleAsync();
        Assert.Equal(before, Place());

        File.WriteAllBytes(pen.PathOf("Zverolekar.bnl"), Bytes("old zverolekar", 6_500));
        File.Delete(pen.PathOf("zverolekar_2600.bnl"));
        ui.Host.Pen.RefreshCommand.Execute(null);
        await ui.WaitUntil(() => notice.IsEffectivelyVisible, "there is an older one again");
        await ui.SettleAsync();
        Assert.Equal(before, Place());
    }

    /// <summary>Some people click everything twice. The question about the deletion must not be answered by that.</summary>
    [AvaloniaFact]
    public async Task ADoubleClick_IsForOneThingOnly()
    {
        await using var ui = await StartAsync(nameof(ADoubleClick_IsForOneThingOnly));
        ui.Show(AppPage.Sounds);
        await ui.WaitUntil(() => ui.Host.Sounds!.CanReadPen, "stickers shown");
        await ui.SettleAsync();
        ui.Host.Sounds!.Stickers.Single(s => s.Number == 304).OpenCommand.Execute(null);
        await ui.WaitUntil(() => ui.Visible<SoundRecorderView>().Any(), "recorder");
        await ui.SettleAsync();
        var record = Named<Button>(ui, "RecordButton");
        var point = record.TranslatePoint(new Point(record.Bounds.Width / 2, record.Bounds.Height / 2), ui.Window)!.Value;
        ui.Host.MainViewModel.Overlay.ClosePanel();
        await ui.SettleAsync();
        // A sticker just where the button of the panel is going to be.
        var row = ui.PageOf<SoundsPanel>().GetVisualDescendants().OfType<ListBoxItem>()
            .First(r => new Rect(r.Bounds.Size).TransformToAABB(r.TransformToVisual(ui.Window)!.Value).Contains(point));
        void Press()
        {
            ui.Window.MouseDown(point, MouseButton.Left);
            ui.Window.MouseUp(point, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
        }

        ui.Window.MouseMove(point);
        Press();
        await ui.WaitUntil(() => ui.Visible<SoundRecorderView>().Any(), $"opened by a click on {row}");
        Press();
        await ui.SettleAsync();
        Assert.False(ui.Microphone.IsOn);

        await Task.Delay(700); // the double click is over
        Press();
        await ui.WaitUntil(() => ui.Microphone.IsOn, "records");
    }

    private static string? RowName(Control? row) => row is not ListBoxItem ? null : row.DataContext switch
    {
        PenFileViewModel f => f.File.Name,
        BackupItemViewModel b => b.Title,
        BookItemViewModel b => b.Title,
        _ => null,
    };

    /// <summary>A pen with many files, shown on its page, with the focus on one of them.</summary>
    private static async Task<(UiSession Ui, FakePen Pen)> ManyFilesAsync(string name, string focused)
    {
        var ui = await UiSession.StartAsync(name);
        var pen = ui.NewPen("many").WithFile("Zverolekar.bnl", Bytes("old zverolekar", 6_500));
        for (var i = 0; i < 40; i++) pen.WithFile($"soubor{i:00}.bnl", Bytes($"x{i}", 1_000 + i));
        await ui.ConnectAsync(pen);
        ui.Show(AppPage.Pen);
        await ui.WaitUntil(() => ui.PenRows().Count > 6 && ui.Host.Pen.IsSettled, "rows");
        await ui.SettleAsync();
        ui.FocusRow(ui.PenRow(focused));
        ui.PressKey(Key.Down, PhysicalKey.ArrowDown);
        ui.PressKey(Key.Up, PhysicalKey.ArrowUp);
        Assert.Equal((focused, focused), (RowName(ui.Focused), ui.Host.Pen.SelectedFile?.File.Name));
        return (ui, pen);
    }

    private static async Task<BackupEntry> BackUpAsync(UiSession ui, FakePen pen, string fileName, string title)
    {
        pen.WithFile(fileName, Bytes(fileName, 2_000 + fileName.Length));
        var entry = await ui.Host.Backups.CreateAsync(pen.Root, fileName, new BackupInfo(title, "ALBI", BackupReason.Deleted), null, CancellationToken.None);
        File.Delete(pen.PathOf(fileName));
        return entry;
    }

    /// <summary>The list behind the panel is read again, and its rows are used for other files then.</summary>
    [AvaloniaTheory]
    [InlineData("aaa.bnl", "soubor05.bnl")]
    [InlineData("zzz.bnl", "soubor00.bnl")]
    [InlineData("zzz.bnl", "soubor03.bnl")]
    public async Task ThePanelOfBackups_ReturnsTheFocusToTheSameFile_AlsoAfterARestore(string restored, string focused)
    {
        var (ui, pen) = await ManyFilesAsync($"{nameof(ThePanelOfBackups_ReturnsTheFocusToTheSameFile_AlsoAfterARestore)}-{restored}-{focused}", focused);
        await using var _ = ui;
        await BackUpAsync(ui, pen, restored, "Obnovená");
        ui.PressKey(Key.B, PhysicalKey.B, RawInputModifiers.Control);
        await ui.WaitUntil(() => ui.BackupRows().Count == 1, "listed");
        await ui.SettleAsync();
        for (var i = 0; i < 5 && ui.Focused is not ListBoxItem; i++) ui.PressKey(Key.Tab, PhysicalKey.Tab);
        ui.PressKey(Key.R, PhysicalKey.R, RawInputModifiers.Control);
        await ui.WaitUntil(() => ui.Host.Pen.Files.Count == 42 && ui.Host.Pen.IsSettled, "restored");
        await ui.SettleAsync();

        ui.PressKey(Key.Escape, PhysicalKey.Escape);
        await ui.WaitUntil(() => ui.BackupsPanel is null, "closed");
        await ui.SettleAsync();

        // Otherwise Delete or Ctrl+U would be about another file than before.
        Assert.Equal((focused, focused), (RowName(ui.Focused), ui.Host.Pen.SelectedFile?.File.Name));
    }

    /// <summary>The selected file is replaced by a new version behind the panel, so nothing is selected any more.</summary>
    [AvaloniaFact]
    public async Task ThePanelOfBackups_ReturnsTheFocusToTheSamePlace_WhenTheFileIsGone()
    {
        var (ui, _) = await ManyFilesAsync(nameof(ThePanelOfBackups_ReturnsTheFocusToTheSamePlace_WhenTheFileIsGone), "soubor00.bnl");
        await using var session = ui;
        for (var i = 0; i < 40; i++) ui.PressKey(Key.Down, PhysicalKey.ArrowDown);
        Assert.Equal("Zverolekar.bnl", RowName(ui.Focused));
        ui.PressKey(Key.B, PhysicalKey.B, RawInputModifiers.Control);
        await ui.WaitUntil(() => ui.BackupsPanel is not null, "open");
        await ui.SettleAsync();
        ui.Host.Pen.Upload(ui.Catalog.Book(Zverolekar));
        await ui.WaitUntil(() => ui.Host.Pen.IsIdle && ui.Host.Pen.IsSettled && ui.Host.Pen.Files.Any(f => f.File.Name == "zverolekar_2600.bnl"), "updated");
        await ui.SettleAsync();

        ui.PressKey(Key.Escape, PhysicalKey.Escape);
        await ui.WaitUntil(() => ui.BackupsPanel is null, "closed");
        await ui.SettleAsync();

        Assert.Equal("zverolekar_2600.bnl", RowName(ui.Focused));
    }

    /// <summary>Uploads end while the user is being asked about a file.</summary>
    [AvaloniaFact]
    public async Task AQuestion_ReturnsTheFocusToTheSameFile_AlsoWhenTheListWasReadAgain()
    {
        var (ui, _) = await ManyFilesAsync(nameof(AQuestion_ReturnsTheFocusToTheSameFile_AlsoWhenTheListWasReadAgain), "soubor05.bnl");
        await using var session = ui;
        var writing = new TaskCompletionSource();
        foreach (var file in new[] { "doprava_1001.bnl", "atlas_sveta.bnl" }) ui.Writer.Delayed[file] = writing.Task;
        foreach (var book in new[] { Doprava, Atlas }) ui.Host.Pen.Upload(ui.Catalog.Book(book));
        ui.PressKey(Key.Delete, PhysicalKey.Delete);
        await ui.WaitUntil(() => ui.Dialog is not null, "asks");
        await ui.SettleAsync();
        writing.SetResult();
        await ui.WaitUntil(() => ui.Host.Pen.Files.Count == 43 && ui.Host.Pen.IsSettled, "uploaded");
        await ui.SettleAsync();

        ui.PressKey(Key.Escape, PhysicalKey.Escape);
        await ui.WaitUntil(() => ui.Dialog is null, "answered");
        await ui.SettleAsync();

        Assert.Equal(("soubor05.bnl", "soubor05.bnl"), (RowName(ui.Focused), ui.Host.Pen.SelectedFile?.File.Name));
    }

    [AvaloniaTheory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(6)]
    public async Task ADeletedBackup_PassesTheFocusToItsNeighbour(int index)
    {
        await using var ui = await StartAsync($"{nameof(ADeletedBackup_PassesTheFocusToItsNeighbour)}-{index}");
        for (var i = 0; i < 12; i++) await BackUpAsync(ui, ui.NewPen($"old{i}"), "kniha.bnl", $"Knížka {i:00}");
        ui.PressKey(Key.B, PhysicalKey.B, RawInputModifiers.Control);
        await ui.WaitUntil(() => ui.BackupRows().Count > 3, "listed");
        await ui.SettleAsync();
        var titles = ((BackupsViewModel)ui.Host.MainViewModel.Overlay.Panel!).Items.Select(i => i.Title).ToList();
        for (var i = 0; i < 5 && ui.Focused is not ListBoxItem; i++) ui.PressKey(Key.Tab, PhysicalKey.Tab);
        for (var i = 0; i < index; i++) ui.PressKey(Key.Down, PhysicalKey.ArrowDown);
        Assert.Equal(titles[index], RowName(ui.Focused));

        ui.PressKey(Key.Delete, PhysicalKey.Delete);
        await ui.WaitUntil(() => ui.Dialog is not null, "asks");
        await ui.SettleAsync();
        ui.PressKey(Key.Enter, PhysicalKey.Enter, RawInputModifiers.Control);
        await ui.WaitUntil(() => ui.Host.Backups.List().Count == 11, "deleted");
        await ui.SettleAsync();

        Assert.Equal(titles[index + 1], RowName(ui.Focused));
    }

    /// <summary>The pen is read again after every transfer. The other buttons stay as they are meanwhile.</summary>
    [AvaloniaFact]
    public async Task AButtonInTheBackups_KeepsTheFocus_WhenATransferEnds()
    {
        await using var ui = await UiSession.StartAsync(nameof(AButtonInTheBackups_KeepsTheFocus_WhenATransferEnds));
        var pen = FirstPen(ui);
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, Doprava, "V tužce");
        for (var i = 0; i < 4; i++) await BackUpAsync(ui, pen, $"kniha{i}.bnl", $"Knížka {i}");
        await ui.OpenBackupsAsync();
        await ui.WaitUntil(() => ui.BackupRows().Count == 4, "listed");
        await ui.SettleAsync();
        var writing = new TaskCompletionSource();
        ui.Writer.Delayed["kniha3.bnl"] = writing.Task;
        Button Restore(int row) => ui.ButtonWithText("Obnovit", ui.BackupRows()[row]);
        Restore(0).Focus(NavigationMethod.Tab);
        ui.PressKey(Key.Enter, PhysicalKey.Enter);
        await ui.SettleAsync();
        var other = Restore(2);
        other.Focus(NavigationMethod.Tab);
        var wasDisabled = false;
        other.PropertyChanged += (_, e) => wasDisabled |= e.Property == InputElement.IsEffectivelyEnabledProperty && e.NewValue is false;

        writing.SetResult();
        await ui.WaitUntil(() => ui.Host.Pen.IsIdle && ui.Host.Pen.IsSettled, "restored and read again");
        await ui.SettleAsync();

        Assert.Same(other, ui.Focused);
        Assert.False(wasDisabled);
        ui.PressKey(Key.Enter, PhysicalKey.Enter);
        await ui.WaitUntil(() => File.Exists(pen.PathOf("kniha1.bnl")) && ui.Host.Pen.IsIdle, "that one, too");
    }

    /// <summary>The old version comes back while the pen is just being read after the update.</summary>
    [AvaloniaFact]
    public async Task ABackupOfAFileThatHasJustChanged_CanBeRestoredOnlyOnceItIsKnownWhatIsThere()
    {
        await using var ui = await UiSession.StartAsync(nameof(ABackupOfAFileThatHasJustChanged_CanBeRestoredOnlyOnceItIsKnownWhatIsThere));
        var old = Bytes("old zverolekar", 6_500);
        var pen = ui.NewPen("pen").WithFile("Zverolekar.bnl", old).WithFile("neznama.bnl", Bytes("unknown", 1_234));
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, Zverolekar, "Starší v tužce");
        var states = new List<bool>();
        ui.Host.Pen.Changed += (_, _) =>
        {
            // In the moment the transfer is over, and until the pen is read again.
            if (ui.Host.Backups.List() is [var backup] && ui.Host.Pen.IsIdle && !ui.Host.Pen.IsLoaded) states.Add(ui.Host.Pen.CanRestoreNow(backup));
        };

        ui.Host.Pen.Upload(ui.Catalog.Book(Zverolekar));
        await ui.WaitUntil(() => ui.Host.Backups.List().Count == 1 && ui.Host.Pen.IsIdle && ui.Host.Pen.IsSettled, "updated");

        Assert.NotEmpty(states);
        Assert.DoesNotContain(true, states);
        ui.Host.Pen.Restore(ui.Host.Backups.List().Single());
        await ui.WaitUntil(() => File.Exists(pen.PathOf("Zverolekar.bnl")) && ui.Host.Pen.IsIdle, "the old one is back");
        Assert.Equal(old, File.ReadAllBytes(pen.PathOf("Zverolekar.bnl")));
        Assert.False(ui.Host.MainViewModel.Transfers.HasFailure);
    }

    /// <summary>A question answered with the mouse selects no card, opens no tooltip and moves nothing.</summary>
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AQuestionAnsweredWithTheMouse_LeavesTheCardsAsTheyWere(bool deletes)
    {
        await using var ui = await UiSession.StartAsync($"{nameof(AQuestionAnsweredWithTheMouse_LeavesTheCardsAsTheyWere)}-{deletes}", catalog: new TestCatalog(more: 60));
        var pen = ui.NewPen("pen");
        for (var i = 0; i < 60; i++) pen.WithFile($"kniha_{i:000}.bnl", ui.Catalog.Content($"Kniha {i:000}"));
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, "Kniha 003", "V tužce");
        ui.ClickChip<CatalogPanel>("V tužce");
        await ui.SettleAsync();
        ui.Click(ui.CatalogRow("Kniha 003").GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible && b.Classes.Contains("icon")));
        await ui.WaitUntil(() => ui.Dialog is not null, "asks");
        ui.ConfirmDialog(confirm: deletes);
        await ui.WaitUntil(() => ui.Dialog is null, "answered");
        await ui.SettleAsync();
        Assert.Null(ui.Host.Catalog.SelectedBook);
        Assert.DoesNotContain(ui.Window.GetVisualDescendants().OfType<Control>(), ToolTip.GetIsOpen);

        await ScrollAsync(ui, 1200); // goes on with other books
        if (deletes) await ui.WaitUntil(() => !ui.CatalogTitles().Contains("Kniha 003"), "it has left");
        await ui.SettleAsync();

        Assert.Equal(1200, Cards(ui).Offset.Y);
        Assert.Null(ui.Host.Catalog.SelectedBook); // Ctrl+U or Delete would be about a book nobody has chosen
    }

    [AvaloniaFact]
    public async Task ARowDeletedWithTheMouse_DoesNotMoveTheListOfThePen()
    {
        await using var ui = await UiSession.StartAsync(nameof(ARowDeletedWithTheMouse_DoesNotMoveTheListOfThePen));
        var pen = ui.NewPen("many");
        for (var i = 0; i < 40; i++) pen.WithFile($"soubor{i:00}.bnl", Bytes($"x{i}", 1_000 + i));
        await ui.ConnectAsync(pen);
        ui.Show(AppPage.Pen);
        await ui.WaitUntil(() => ui.PenRows().Count > 6 && ui.Host.Pen.IsSettled, "rows");
        await ui.SettleAsync();
        var scroll = ui.PenList.GetVisualDescendants().OfType<ScrollViewer>().First();
        ui.Click(ui.PenRow("soubor02.bnl").GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible && b.Classes.Contains("icon")));
        await ui.WaitUntil(() => ui.Dialog is not null, "asks");
        ui.ConfirmDialog(confirm: true);
        await ui.WaitUntil(() => ui.Dialog is null, "answered");
        await ui.SettleAsync();
        scroll.Offset = new Vector(0, 900);
        await ui.WaitUntil(() => ui.Host.Pen.Files.Count == 39 && ui.Host.Pen.IsSettled, "deleted");
        await ui.SettleAsync();

        Assert.Equal(900, scroll.Offset.Y);
        Assert.Null(ui.Host.Pen.SelectedFile);
    }

    [AvaloniaFact]
    public async Task FindFromTheSounds_LeavesTheLibraryAsItWas()
    {
        await using var ui = await StartAsync(nameof(FindFromTheSounds_LeavesTheLibraryAsItWas), moreBooks: 60);
        await ScrollAsync(ui, 900);
        ui.Show(AppPage.Sounds);
        await ui.WaitUntil(() => ui.Host.Sounds!.CanReadPen, "stickers shown");
        ui.FocusRow(ui.PageOf<SoundsPanel>().GetVisualDescendants().OfType<ListBoxItem>().First(i => i.IsEffectivelyVisible));

        ui.PressKey(Key.F, PhysicalKey.F, RawInputModifiers.Control);
        await ui.WaitUntil(() => ui.Host.MainViewModel.IsLibrary && ui.Focused == ui.SearchBox, "in the search box");
        await ui.SettleAsync();

        Assert.Equal(900, Cards(ui).Offset.Y);
        Assert.Null(ui.Host.Catalog.SelectedBook);
    }

    [AvaloniaFact]
    public async Task UploadsThatFinishWhileTheUserIsAway_DoNotSeparateTheFocusFromTheSelection()
    {
        await using var ui = await UiSession.StartAsync(nameof(UploadsThatFinishWhileTheUserIsAway_DoNotSeparateTheFocusFromTheSelection));
        var pen = ui.NewPen("many");
        for (var i = 0; i < 40; i++) pen.WithFile($"soubor{i:00}.bnl", Bytes($"x{i}", 1_000 + i));
        await ui.ConnectAsync(pen);
        ui.Show(AppPage.Pen);
        await ui.WaitUntil(() => ui.PenRows().Count > 6 && !ui.Host.Pen.IsMatching, "rows");
        await ui.SettleAsync();
        var writing = new TaskCompletionSource();
        foreach (var file in new[] { "doprava_1001.bnl", "atlas_sveta.bnl", "velka_kniha_her_3000.bnl" }) ui.Writer.Delayed[file] = writing.Task;
        foreach (var book in new[] { Doprava, Atlas, VelkaKnihaHer }) ui.Host.Pen.Upload(ui.Catalog.Book(book));
        ui.FocusRow(ui.PenRow("soubor04.bnl"));
        ui.PressKey(Key.Down, PhysicalKey.ArrowDown);

        await ui.SwitchAppAsync(back: false);
        writing.SetResult();
        await ui.WaitUntil(() => ui.Host.Pen.Files.Count == 43 && !ui.Host.Pen.IsMatching, "uploaded");
        await ui.SwitchAppAsync(back: true);

        string Focused() => ((PenFileViewModel)ui.Focused!.DataContext!).File.Name;
        await ui.WaitUntil(() => ui.Focused is ListBoxItem && Focused() == "soubor05.bnl", "where it was");
        Assert.Equal("soubor05.bnl", ui.Host.Pen.SelectedFile?.File.Name);
        ui.PressKey(Key.Down, PhysicalKey.ArrowDown);
        Assert.Equal(("soubor06.bnl", "soubor06.bnl"), (Focused(), ui.Host.Pen.SelectedFile!.File.Name));
    }

    [AvaloniaFact]
    public async Task APenThatComesBackWhileTheUserIsAway_DoesNotTakeTheFocus()
    {
        await using var ui = await UiSession.StartAsync(nameof(APenThatComesBackWhileTheUserIsAway_DoesNotTakeTheFocus));
        var pen = FirstPen(ui);
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, Doprava, "V tužce");
        ui.FocusRow(ui.PenRow("neznama.bnl"));
        await ui.DisconnectAsync(pen);
        await ui.SwitchAppAsync(back: false);

        await ui.ConnectAsync(pen);
        await ui.WaitUntil(() => ui.PenRows().Count == 3, "read again");
        await ui.SettleAsync();
        Assert.Null(ui.Focused);

        await ui.SwitchAppAsync(back: true);
        await ui.WaitUntil(() => ui.Focused is { IsEffectivelyVisible: true }, "something has it again");
    }

    [AvaloniaFact]
    public async Task ThrowingARecordingAway_ReturnsStraightToTheButton()
    {
        await using var ui = await StartAsync(nameof(ThrowingARecordingAway_ReturnsStraightToTheButton));
        ui.Show(AppPage.Sounds);
        await ui.WaitUntil(() => ui.Host.Sounds!.CanReadPen, "stickers shown");
        var add = Named<Button>(ui, "AddSoundButton");
        add.Focus(NavigationMethod.Tab);
        ui.PressKey(Key.Enter, PhysicalKey.Enter);
        await ui.WaitUntil(() => ui.Visible<SoundRecorderView>().Any(), "recorder");
        await ui.SettleAsync();
        ui.PressKey(Key.Enter, PhysicalKey.Enter);
        await ui.WaitUntil(() => ui.Host.Sounds!.IsMicrophoneOn, "records");
        ui.PressKey(Key.Escape, PhysicalKey.Escape);
        await ui.WaitUntil(() => ui.Dialog is not null, "asks");
        await ui.SettleAsync();
        var path = new List<object?>();
        ui.Window.AddHandler(InputElement.GotFocusEvent, (_, e) => path.Add(e.Source), RoutingStrategies.Bubble, handledEventsToo: true);

        ui.PressKey(Key.Enter, PhysicalKey.Enter, RawInputModifiers.Control);
        await ui.WaitUntil(() => ui.Focused == add, "back");

        Assert.Equal([add], path);
        Assert.Null(ui.Host.Sounds!.Selected);
    }

    /// <summary>The microphone is unplugged while the user is being asked whether to throw the recording away.</summary>
    [AvaloniaFact]
    public async Task ARecordingThatEndsByItself_LeavesTheFocusInTheQuestion()
    {
        await using var ui = await StartAsync(nameof(ARecordingThatEndsByItself_LeavesTheFocusInTheQuestion));
        await ui.WaitUntil(() => ui.Host.Sounds!.CanReadPen, "stickers shown");
        ui.PressKey(Key.N, PhysicalKey.N, RawInputModifiers.Control);
        await ui.WaitUntil(() => ui.Visible<SoundRecorderView>().Any(), "recorder");
        await ui.SettleAsync();
        ui.PressKey(Key.Enter, PhysicalKey.Enter);
        await ui.WaitUntil(() => ui.Microphone.IsOn, "records");
        ui.PressKey(Key.Escape, PhysicalKey.Escape);
        await ui.WaitUntil(() => ui.Dialog is not null, "asks");
        await ui.SettleAsync();
        Assert.True(ui.Dialog!.IsVisualAncestorOf(ui.Focused!));

        ui.Microphone.IsStuck = true;
        await ui.WaitUntil(() => ui.Host.MainViewModel.Overlay.Panel is SoundEditorViewModel { IsPreparing: false }, "ended by itself");
        await ui.SettleAsync();
        Assert.True(ui.Dialog!.IsVisualAncestorOf(ui.Focused!), $"{ui.Focused?.Name} has the focus");

        ui.PressKey(Key.Enter, PhysicalKey.Enter); // the safe answer
        await ui.WaitUntil(() => ui.Dialog is null, "answered");
        await ui.SettleAsync();
        Assert.IsType<SoundEditorViewModel>(ui.Host.MainViewModel.Overlay.Panel);
        Assert.True(ui.Single<SoundEditorView>().IsVisualAncestorOf(ui.Focused!), $"{ui.Focused?.Name} has the focus");
    }

    /// <summary>In a small window the panel hides the button it was opened from.</summary>
    [AvaloniaTheory]
    [InlineData(944, 480, 2.0)]
    [InlineData(1180, 800, 1.0)]
    public async Task APanelOpenedFromTheButtonOfAFailure_LeadsBackToIt(int width, int height, double zoom)
    {
        await using var ui = await StartAsync($"{nameof(APanelOpenedFromTheButtonOfAFailure_LeadsBackToIt)}-{width}", moreBooks: 40);
        (ui.Window.Width, ui.Window.Height) = (width, height);
        ui.Host.MainViewModel.Zoom = zoom;
        ui.Writer.Failing["velka_kniha_her_3000.bnl"] = new IOException("The device is not ready.");
        ui.Host.Pen.Upload(ui.Catalog.Book(VelkaKnihaHer));
        await ui.WaitUntil(() => ui.Host.MainViewModel.Transfers.HasFailure, "failed");
        await ui.SettleAsync();
        var retry = Named<Button>(ui, "RetryButton");
        retry.Focus(NavigationMethod.Tab);

        ui.PressKey(Key.B, PhysicalKey.B, RawInputModifiers.Control);
        await ui.WaitUntil(() => ui.BackupsPanel is not null, "open");
        await ui.SettleAsync();
        Assert.Equal(width == 944, !retry.IsEffectivelyVisible);
        ui.PressKey(Key.Escape, PhysicalKey.Escape);
        await ui.WaitUntil(() => ui.BackupsPanel is null, "closed");
        await ui.SettleAsync();

        Assert.Same(retry, ui.Focused);
        Assert.Null(ui.Host.Catalog.SelectedBook);
    }

    /// <summary>One item is selected, and a button of another one was clicked: that one has the focus then.</summary>
    [AvaloniaTheory]
    [InlineData(AppPage.Library)]
    [InlineData(AppPage.Pen)]
    public async Task APanel_LeavesTheSelectedItemSelected(AppPage page)
    {
        await using var ui = await StartAsync($"{nameof(APanel_LeavesTheSelectedItemSelected)}-{page}", moreBooks: 12);
        ui.Show(page);
        await ui.SettleAsync();
        string? Selected() => page == AppPage.Library ? ui.Host.Catalog.SelectedBook?.Title : ui.Host.Pen.SelectedFile?.File.Name;
        if (page == AppPage.Library)
        {
            ui.Click(ui.CatalogRow("Kniha 003"));
            await ui.SettleAsync();
            ui.Click(ui.ButtonWithText("Nahrát", ui.CatalogRow("Kniha 007")));
            await ui.WaitUntil(() => ui.CatalogBadge("Kniha 007") == "V tužce" && ui.Host.Pen.IsSettled, "uploaded");
        }
        else
        {
            ui.Click(ui.PenRow("Zverolekar.bnl"));
            await ui.SettleAsync();
            ui.Click(ui.PenRow("neznama.bnl").GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible && b.Classes.Contains("icon")));
            await ui.WaitUntil(() => ui.Dialog is not null, "asks");
            ui.ConfirmDialog(confirm: false);
            await ui.WaitUntil(() => ui.Dialog is null, "answered");
        }
        await ui.SettleAsync();
        var selected = Selected();
        Assert.Equal(page == AppPage.Library ? "Kniha 003" : "Zverolekar.bnl", selected);

        ui.PressKey(Key.B, PhysicalKey.B, RawInputModifiers.Control);
        await ui.WaitUntil(() => ui.BackupsPanel is not null, "open");
        await ui.SettleAsync();
        ui.PressKey(Key.Escape, PhysicalKey.Escape);
        await ui.WaitUntil(() => ui.BackupsPanel is null, "closed");
        await ui.SettleAsync();

        Assert.Equal(selected, Selected());
    }

    [AvaloniaFact]
    public async Task AFilePickerThatIsCanceled_LeavesTheFocusOnItsButton()
    {
        await using var ui = await StartAsync(nameof(AFilePickerThatIsCanceled_LeavesTheFocusOnItsButton));
        ui.Show(AppPage.Sounds);
        await ui.WaitUntil(() => ui.Host.Sounds!.CanReadPen, "stickers shown");
        ui.PressKey(Key.N, PhysicalKey.N, RawInputModifiers.Control);
        await ui.WaitUntil(() => ui.Visible<SoundRecorderView>().Any(), "recorder");
        await ui.SettleAsync();
        var pick = Named<Button>(ui, "PickButton");
        pick.Focus(NavigationMethod.Tab);
        var picker = ui.Shell.OpenPicker = new TaskCompletionSource<IReadOnlyList<string>>();

        ui.PressKey(Key.Enter, PhysicalKey.Enter);
        await ui.WaitUntil(() => ui.Shell.Picks == 1, "picker open");
        await ui.SwitchAppAsync(back: false);
        picker.SetResult([]);
        await ui.SwitchAppAsync(back: true);
        Assert.Same(pick, ui.Focused);

        ui.Shell.OpenPicker = null;
        ui.PressKey(Key.Enter, PhysicalKey.Enter);
        await ui.WaitUntil(() => ui.Shell.Picks == 2, "picker open again");
        Assert.False(ui.Host.Sounds!.IsMicrophoneOn);
    }
}
