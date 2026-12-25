using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PenShelf.App.UiTests.Fakes;
using PenShelf.App.ViewModels;
using PenShelf.App.Views;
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
