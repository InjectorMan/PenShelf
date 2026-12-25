using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using PenShelf.App.UiTests.Fakes;
using PenShelf.App.ViewModels;
using PenShelf.App.Views;
using static PenShelf.App.UiTests.Fakes.TestCatalog;
using static PenShelf.App.UiTests.MainWindowTests;

namespace PenShelf.App.UiTests;

/// <summary>
/// Everything works without a mouse (WCAG 2.1.1 Keyboard) and the focus goes where the user expects
/// (2.4.3 Focus Order, 2.4.7 Focus Visible).
/// </summary>
public sealed class KeyboardTests
{
    [AvaloniaFact]
    public async Task CtrlU_UploadsTheSelectedBook()
    {
        await using var ui = await UiSession.StartAsync(nameof(CtrlU_UploadsTheSelectedBook));
        var pen = FirstPen(ui);
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, VelkaKnihaHer, "Není v tužce");

        ui.FocusRow(ui.CatalogRow(VelkaKnihaHer));
        ui.PressKey(Key.U, PhysicalKey.U, RawInputModifiers.Control);

        await WaitForMatchedPen(ui, VelkaKnihaHer, "V tužce");
        Assert.True(File.Exists(pen.PathOf("velka_kniha_her_3000.bnl")));
    }

    [AvaloniaFact]
    public async Task TabIntoTheList_SelectsTheFocusedRow_SoItsKeysActOnIt()
    {
        await using var ui = await UiSession.StartAsync(nameof(TabIntoTheList_SelectsTheFocusedRow_SoItsKeysActOnIt));
        await ui.ConnectAsync(FirstPen(ui));
        await WaitForMatchedPen(ui, Doprava, "V tužce");
        ui.Click(ui.SearchBox);
        Assert.Null(ui.CatalogList.SelectedItem);

        for (var i = 0; i < 10 && ui.Focused is not ListBoxItem; i++) ui.PressKey(Key.Tab, PhysicalKey.Tab);

        var row = Assert.IsType<ListBoxItem>(ui.Focused);
        Assert.Same(row.DataContext, ui.CatalogList.SelectedItem);
    }

    [AvaloniaFact]
    public async Task CtrlU_OnABookAlreadyOnThePen_DoesNothing()
    {
        await using var ui = await UiSession.StartAsync(nameof(CtrlU_OnABookAlreadyOnThePen_DoesNothing));
        var pen = FirstPen(ui);
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, Doprava, "V tužce");

        ui.FocusRow(ui.CatalogRow(Doprava));
        ui.PressKey(Key.U, PhysicalKey.U, RawInputModifiers.Control);

        Assert.False(ui.Host.MainViewModel.Transfers.HasActive);
        Assert.Equal("V tužce", ui.CatalogBadge(Doprava));
    }

    [AvaloniaFact]
    public async Task DeleteKey_AsksFirst_FocusesCancel_AndEscReturnsToTheRow()
    {
        await using var ui = await UiSession.StartAsync(nameof(DeleteKey_AsksFirst_FocusesCancel_AndEscReturnsToTheRow));
        var pen = FirstPen(ui);
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, Doprava, "V tužce");

        var row = ui.PenRow("neznama.bnl");
        ui.FocusRow(row);
        ui.PressKey(Key.Delete, PhysicalKey.Delete);

        await ui.WaitUntil(() => ui.Dialog is not null, "confirmation shown");
        // The safe button has the focus, so a stray Enter does not delete anything.
        await ui.WaitUntil(() => ui.Focused is Button { Name: "CancelButton" }, "focus on Cancel");

        ui.PressKey(Key.Escape, PhysicalKey.Escape);
        await ui.WaitUntil(() => ui.Dialog is null, "dialog closed");
        await ui.WaitUntil(() => ReferenceEquals(ui.Focused, row), "focus back on the row");
        Assert.True(File.Exists(pen.PathOf("neznama.bnl")));
    }

    [AvaloniaFact]
    public async Task DeleteKey_Confirmed_MovesFocusBackToTheList()
    {
        await using var ui = await UiSession.StartAsync(nameof(DeleteKey_Confirmed_MovesFocusBackToTheList));
        var pen = FirstPen(ui);
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, Doprava, "V tužce");

        ui.FocusRow(ui.PenRow("neznama.bnl"));
        ui.PressKey(Key.Delete, PhysicalKey.Delete);
        await ui.WaitUntil(() => ui.Focused is Button { Name: "CancelButton" }, "focus on Cancel");
        ui.PressKey(Key.Tab, PhysicalKey.Tab, RawInputModifiers.Shift);
        Assert.Equal("ConfirmButton", ui.Focused?.Name);
        ui.PressKey(Key.Enter, PhysicalKey.Enter);

        await ui.WaitUntil(() => !File.Exists(pen.PathOf("neznama.bnl")), "file deleted");
        // The row is gone; the focus must not be lost with it.
        await ui.WaitUntil(() => ui.Focused?.FindAncestorOfType<PenPanel>() is not null, "focus back in the pen list");
    }

    [AvaloniaFact]
    public async Task CtrlB_OpensBackups_TabStaysInside_EscReturnsFocus()
    {
        await using var ui = await UiSession.StartAsync(nameof(CtrlB_OpensBackups_TabStaysInside_EscReturnsFocus));
        await ui.ConnectAsync(FirstPen(ui));
        await WaitForMatchedPen(ui, Doprava, "V tužce");
        ui.Click(ui.SearchBox);
        Assert.Same(ui.SearchBox, ui.Focused);

        ui.PressKey(Key.B, PhysicalKey.B, RawInputModifiers.Control);
        await ui.WaitUntil(() => ui.BackupsPanel is not null, "backups open");
        await ui.WaitUntil(() => ui.Focused?.FindAncestorOfType<BackupsView>() is not null, "focus in the backups panel");

        for (var i = 0; i < 6; i++)
        {
            ui.PressKey(Key.Tab, PhysicalKey.Tab);
            Assert.NotNull(ui.Focused?.FindAncestorOfType<BackupsView>());
        }

        ui.PressKey(Key.Escape, PhysicalKey.Escape);
        await ui.WaitUntil(() => ui.BackupsPanel is null, "backups closed");
        await ui.WaitUntil(() => ReferenceEquals(ui.Focused, ui.SearchBox), "focus back in the search box");
    }

    [AvaloniaFact]
    public async Task Backups_TabReachesTheRowButtons_AndTheKeysActOnThatRow()
    {
        await using var ui = await UiSession.StartAsync(nameof(Backups_TabReachesTheRowButtons_AndTheKeysActOnThatRow));
        var pen = FirstPen(ui);
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, Doprava, "V tužce");
        foreach (var name in new[] { "neznama.bnl", "Zverolekar.bnl" })
            await ui.Host.Backups.CreateAsync(pen.Root, name,
                new Core.Backups.BackupInfo(name, "ALBI", Core.Backups.BackupReason.Deleted), null, CancellationToken.None);

        ui.PressKey(Key.B, PhysicalKey.B, RawInputModifiers.Control);
        await ui.WaitUntil(() => ui.BackupRows().Count == 2, "two backups listed");
        Assert.True(ui.ShowsTextStartingWith("Klávesy: Delete smaže vybranou zálohu"));

        // Close, row 1, its two buttons, row 2, its two buttons.
        var names = new List<string?>();
        for (var i = 0; i < 6; i++)
        {
            ui.PressKey(Key.Tab, PhysicalKey.Tab);
            names.Add(ui.Focused is Button b ? Avalonia.Automation.AutomationProperties.GetName(b) : ui.Focused?.GetType().Name);
        }
        var second = ((ViewModels.BackupItemViewModel)ui.BackupRows()[1].DataContext!).Title;
        Assert.Contains($"Obnovit do tužky: {second}", names);
        Assert.Contains($"Smazat zálohu: {second}", names);

        // Focus on the second row's delete button selected that row, so Delete asks about this backup.
        await ui.WaitUntil(() => ui.Focused is Button b
            && Avalonia.Automation.AutomationProperties.GetName(b) == $"Smazat zálohu: {second}", "on the delete button");
        ui.PressKey(Key.Delete, PhysicalKey.Delete);
        await ui.WaitUntil(() => ui.Dialog is not null, "confirmation shown");
        Assert.True(ui.ShowsTextStartingWith($"Záloha „{second}“"));
        ui.PressKey(Key.Escape, PhysicalKey.Escape);
        await ui.WaitUntil(() => ui.Dialog is null, "dialog closed");

        // Ctrl+R restores the selected backup to the pen.
        ui.PressKey(Key.R, PhysicalKey.R, RawInputModifiers.Control);
        await ui.WaitUntil(() => File.Exists(pen.PathOf(second)), "backup restored to the pen");
    }

    [AvaloniaFact]
    public async Task SwitchingThePage_MovesTheFocusToItsList_AndBackToTheSameRow()
    {
        await using var ui = await UiSession.StartAsync(nameof(SwitchingThePage_MovesTheFocusToItsList_AndBackToTheSameRow));
        var pen = FirstPen(ui);
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, Doprava, "V tužce");
        var row = ui.CatalogRow(VelkaKnihaHer);
        ui.FocusRow(row);

        ui.PressKey(Key.D2, PhysicalKey.Digit2, RawInputModifiers.Control);
        await ui.WaitUntil(() => ui.Focused is ListBoxItem { DataContext: ViewModels.PenFileViewModel }, "focus in the list of the pen");
        ui.PressKey(Key.Down, PhysicalKey.ArrowDown);
        Assert.Equal(1, ui.PenList.SelectedIndex);

        ui.PressKey(Key.D3, PhysicalKey.Digit3, RawInputModifiers.Control);
        await ui.WaitUntil(() => ui.Focused is ListBoxItem { DataContext: ViewModels.SoundItemViewModel }, "focus on a sticker");

        ui.PressKey(Key.D1, PhysicalKey.Digit1, RawInputModifiers.Control);
        await ui.WaitUntil(() => ReferenceEquals(ui.Focused, row), "back on the same card");

        // Without a pen there is no list; the focus is at least on the page.
        await ui.DisconnectAsync(pen);
        ui.PressKey(Key.D2, PhysicalKey.Digit2, RawInputModifiers.Control);
        await ui.WaitUntil(() => ui.Focused?.FindAncestorOfType<PenPanel>() is not null, "focus on the page of the pen");
    }

    [AvaloniaFact]
    public async Task TheResult_StaysWhileItsButtonHasTheFocus_AndPassesItOnToThePage()
    {
        await using var ui = await UiSession.StartAsync(nameof(TheResult_StaysWhileItsButtonHasTheFocus_AndPassesItOnToThePage));
        var pen = FirstPen(ui);
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, Doprava, "V tužce");
        ui.FocusRow(ui.PenRow("neznama.bnl"));
        ui.PressKey(Key.Delete, PhysicalKey.Delete);
        await ui.WaitUntil(() => ui.Dialog is not null, "confirmation shown");
        ui.PressKey(Key.Enter, PhysicalKey.Enter, RawInputModifiers.Control);
        var transfers = ui.Host.MainViewModel.Transfers;
        await ui.WaitUntil(() => transfers.CanUndo, "undo offered");

        ui.ButtonWithText("Vrátit zpět").Focus(NavigationMethod.Tab);
        transfers.HideMessage(); // its time is up
        Assert.True(transfers.HasMessage);
        ui.PressKey(Key.Enter, PhysicalKey.Enter);

        await ui.WaitUntil(() => ui.PenFileNames().Contains("neznama.bnl"), "restored");
        await ui.WaitUntil(() => ui.Focused?.FindAncestorOfType<PenPanel>() is not null, "focus on the page");
        await ui.WaitUntil(() => transfers.Message == "Obnoveno do tužky: neznama.bnl", "says so");
        transfers.HideMessage();
        Assert.False(transfers.HasMessage);
    }

    [AvaloniaFact]
    public async Task ComingBackFromAnotherApp_KeepsTheFocusWhereItWas()
    {
        await using var ui = await UiSession.StartAsync(nameof(ComingBackFromAnotherApp_KeepsTheFocusWhereItWas));
        ui.Click(ui.SearchBox);
        ui.Type("do");

        await ui.SwitchAppAsync(back: false);
        Assert.Null(ui.Focused);
        await ui.SwitchAppAsync(back: true);

        Assert.Same(ui.SearchBox, ui.Focused);
        ui.Type("prava");
        Assert.Equal("doprava", ui.SearchBox.Text);
        Assert.Null(ui.Host.Catalog.SelectedBook);
    }

    [AvaloniaFact]
    public async Task ACardThatLeavesTheList_PassesTheFocusToItsNeighbour()
    {
        await using var ui = await UiSession.StartAsync(nameof(ACardThatLeavesTheList_PassesTheFocusToItsNeighbour));
        await ui.ConnectAsync(ui.NewPen("pen").WithFile("Doprava_1001.bnl", Bytes("old doprava", 5_000)).WithFile("Zverolekar.bnl", Bytes("old zverolekar", 6_500)));
        await WaitForMatchedPen(ui, Doprava, "Starší v tužce");
        ui.ClickChip<CatalogPanel>("Starší v tužce");
        await ui.WaitUntil(() => ui.CatalogRows().Count == 2, "only the older ones");
        ui.FocusRow(ui.CatalogRow(Doprava));

        ui.PressKey(Key.U, PhysicalKey.U, RawInputModifiers.Control);

        await ui.WaitUntil(() => ui.CatalogTitles().SequenceEqual([Zverolekar]), "the updated one left");
        await ui.WaitUntil(() => ui.Focused == ui.CatalogRow(Zverolekar), "its neighbour has the focus");
    }

    [AvaloniaFact]
    public async Task AWaitingTransferTakenOut_PassesTheFocusToThePage()
    {
        await using var ui = await UiSession.StartAsync(nameof(AWaitingTransferTakenOut_PassesTheFocusToThePage));
        await ui.ConnectAsync(FirstPen(ui));
        await WaitForMatchedPen(ui, VelkaKnihaHer, "Není v tužce");
        ui.Server.HoldBooks = true;
        foreach (var title in new[] { VelkaKnihaHer, Atlas }) ((BookItemViewModel)ui.CatalogRow(title).DataContext!).UploadCommand.Execute(null);
        var transfers = ui.Host.MainViewModel.Transfers;
        await ui.WaitUntil(() => transfers.QueuedCount == 1, "one waits");
        transfers.IsQueueOpen = true;
        await ui.SettleAsync();
        var cancel = ui.Single<TransferCard>().GetVisualDescendants().OfType<Button>()
            .Single(b => b.IsEffectivelyVisible && b.DataContext is QueuedTransferViewModel);
        cancel.Focus(NavigationMethod.Tab);

        ui.PressKey(Key.Enter, PhysicalKey.Enter);

        await ui.WaitUntil(() => transfers.QueuedCount == 0, "taken out");
        await ui.WaitUntil(() => ui.Focused?.FindAncestorOfType<CatalogPanel>() is not null, "focus on the page");
    }

    [AvaloniaFact]
    public async Task WhenTheListStaysHidden_TheFocusGoesOn()
    {
        await using var ui = await UiSession.StartAsync(nameof(WhenTheListStaysHidden_TheFocusGoesOn));
        var pen = FirstPen(ui);
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, Doprava, "V tužce");
        ui.Show(AppPage.Sounds);
        await ui.WaitUntil(() => ui.Host.Sounds!.CanReadPen, "stickers shown");
        ui.FocusRow(ui.PageOf<SoundsPanel>().GetVisualDescendants().OfType<ListBoxItem>().First(i => i.IsEffectivelyVisible));

        await ui.DisconnectAsync(pen);

        await ui.WaitUntil(() => ui.Focused is { IsEffectivelyVisible: true } now && now.FindAncestorOfType<SoundsPanel>() is not null, "something else on the page has it");
    }

    [AvaloniaFact]
    public async Task ADialogOpenedFromTheMenuOfARow_ReturnsTheFocusToTheList()
    {
        await using var ui = await UiSession.StartAsync(nameof(ADialogOpenedFromTheMenuOfARow_ReturnsTheFocusToTheList));
        await ui.ConnectAsync(FirstPen(ui));
        await WaitForMatchedPen(ui, Doprava, "V tužce");
        var row = ui.PenRow("neznama.bnl");
        ui.FocusRow(row);
        ui.PressKey(Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
        var menu = row.GetVisualDescendants().OfType<Control>().Select(c => c.ContextMenu).First(m => m is not null)!;
        await ui.WaitUntil(() => menu.IsOpen, "menu open");
        for (var i = 0; i < 5 && menu.SelectedItem is not MenuItem { Header: "Smazat z tužky…" }; i++)
            menu.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Down, Source = menu });
        ((MenuItem)menu.SelectedItem!).RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, Source = menu.SelectedItem });
        await ui.WaitUntil(() => ui.Dialog is not null, "asks");

        ui.PressKey(Key.Escape, PhysicalKey.Escape);

        await ui.WaitUntil(() => ui.Dialog is null && ui.Focused == row, "back on the row");
    }

    [AvaloniaFact]
    public async Task ThePageSwitchedBehindAPanel_GetsTheFocus_WhenThePanelIsClosed()
    {
        await using var ui = await UiSession.StartAsync(nameof(ThePageSwitchedBehindAPanel_GetsTheFocus_WhenThePanelIsClosed));
        await ui.ConnectAsync(FirstPen(ui));
        await WaitForMatchedPen(ui, Doprava, "V tužce");
        ui.Show(AppPage.Library);
        ui.FocusRow(ui.CatalogRow(Doprava));
        ui.PressKey(Key.B, PhysicalKey.B, RawInputModifiers.Control);
        await ui.WaitUntil(() => ui.BackupsPanel is not null, "backups open");

        ui.PressKey(Key.D2, PhysicalKey.Digit2, RawInputModifiers.Control);
        ui.PressKey(Key.Escape, PhysicalKey.Escape);

        await ui.WaitUntil(() => ui.BackupsPanel is null && ui.Focused?.FindAncestorOfType<PenPanel>() is not null, "on the page that is shown");
    }

    [AvaloniaFact]
    public async Task AfterAButtonThatGoesAway_AnArrowKeyDoesNotSwitchTheCatalog()
    {
        await using var ui = await UiSession.StartAsync(nameof(AfterAButtonThatGoesAway_AnArrowKeyDoesNotSwitchTheCatalog), ejector: new FakeEjector());
        await ui.ConnectAsync(FirstPen(ui));
        await WaitForMatchedPen(ui, Doprava, "V tužce");
        ui.Show(AppPage.Library);
        var before = ui.Host.Catalog.SelectedSource;
        ui.Click(ui.ButtonWithText("Vysunout")); // disabled at once
        await ui.SettleAsync();
        await Task.Delay(1_200); // the time a button gets to come back
        await ui.SettleAsync();
        Assert.NotNull(ui.Focused);
        Assert.Null(ui.Host.Catalog.SelectedBook); // the mouse has not selected anything

        ui.PressKey(Key.Down, PhysicalKey.ArrowDown);
        Assert.Same(before, ui.Host.Catalog.SelectedSource);

        // Without any books on the page the search box is the best place.
        ui.Click(ui.SearchBox);
        ui.Type("nic takového");
        await ui.WaitUntil(() => ui.CatalogRows().Count == 0, "nothing found");
        ui.Host.MainViewModel.AboutCommand.Execute(null);
        await ui.WaitUntil(() => ui.Visible<AboutView>().Any(), "about open");
        ui.PressKey(Key.Escape, PhysicalKey.Escape);
        await ui.WaitUntil(() => ui.Focused == ui.SearchBox, "in the search box");
    }

    [AvaloniaFact]
    public async Task F5_ReloadsTheCatalog()
    {
        await using var ui = await UiSession.StartAsync(nameof(F5_ReloadsTheCatalog));
        var before = ui.Server.Requests.Count;

        ui.PressKey(Key.F5, PhysicalKey.F5);

        await ui.WaitUntil(() => ui.Server.Requests.Count > before, "catalog requested again");
    }

    [AvaloniaTheory]
    [InlineData(Key.F10, PhysicalKey.F10, RawInputModifiers.Shift)]
    [InlineData(Key.Apps, PhysicalKey.ContextMenu, RawInputModifiers.None)]
    public async Task ContextMenuKeys_OpenTheMenuOfTheFocusedRow(Key key, PhysicalKey physical, RawInputModifiers modifiers)
    {
        await using var ui = await UiSession.StartAsync(nameof(ContextMenuKeys_OpenTheMenuOfTheFocusedRow) + "-" + key);
        var row = ui.CatalogRow(Atlas);
        ui.FocusRow(row);

        ui.PressKey(key, physical, modifiers);

        var menu = row.GetVisualDescendants().OfType<Control>().Select(c => c.ContextMenu).First(m => m is not null)!;
        await ui.WaitUntil(() => menu.IsOpen, "context menu open");
    }

    [AvaloniaFact]
    public async Task FilterChip_ShowsAFocusRing_WhenTabbedTo()
    {
        await using var ui = await UiSession.StartAsync(nameof(FilterChip_ShowsAFocusRing_WhenTabbedTo));
        await ui.ConnectAsync(FirstPen(ui));
        await WaitForMatchedPen(ui, Doprava, "V tužce");

        var chip = ui.Single<CatalogPanel>().GetVisualDescendants().OfType<ToggleButton>()
            .First(b => b.Classes.Contains("chip") && b.IsEffectivelyVisible);
        // The ring is the chip's own border, around its fill (PART_Chip).
        Assert.Equal(Colors.Transparent, ((ISolidColorBrush)chip.BorderBrush!).Color);

        ui.Click(ui.SearchBox);
        for (var i = 0; i < 5 && !ReferenceEquals(chip, ui.Focused); i++) ui.PressKey(Key.Tab, PhysicalKey.Tab);

        Assert.Same(chip, ui.Focused);
        Assert.NotEqual(Colors.Transparent, ((ISolidColorBrush)chip.BorderBrush!).Color);
        ui.Screenshot("chip-focus");
    }
}
