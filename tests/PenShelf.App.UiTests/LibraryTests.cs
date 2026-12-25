using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PenShelf.App.Localization;
using PenShelf.App.UiTests.Fakes;
using PenShelf.App.ViewModels;
using PenShelf.App.Views;
using static PenShelf.App.UiTests.Fakes.TestCatalog;
using static PenShelf.App.UiTests.MainWindowTests;

namespace PenShelf.App.UiTests;

/// <summary>The library with its cards, the sidebar with the pen, and the menu bar of a Mac.</summary>
public sealed class LibraryTests
{
    [AvaloniaFact]
    public async Task UploadButtonOnACard_UploadsTheBook_AndTurnsIntoTheState()
    {
        await using var ui = await UiSession.StartAsync(nameof(UploadButtonOnACard_UploadsTheBook_AndTurnsIntoTheState));
        var pen = FirstPen(ui);
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, VelkaKnihaHer, NotOnPen);

        ui.Click(ui.ButtonWithText("Nahrát", ui.CatalogRow(VelkaKnihaHer)));

        await WaitForMatchedPen(ui, VelkaKnihaHer, "V tužce");
        Assert.Equal(ui.Catalog.Content(VelkaKnihaHer), File.ReadAllBytes(pen.PathOf("velka_kniha_her_3000.bnl")));
        Assert.False(ui.HasButton("Nahrát", ui.CatalogRow(VelkaKnihaHer)));
    }

    [AvaloniaFact]
    public async Task WithoutAPen_CardsHaveNoButtons()
    {
        await using var ui = await UiSession.StartAsync(nameof(WithoutAPen_CardsHaveNoButtons));

        Assert.All(ui.CatalogRows(), card =>
            Assert.DoesNotContain(card.GetVisualDescendants().OfType<Button>(), b => b.IsEffectivelyVisible));
        Assert.False(ui.HasButton("Aktualizovat vše"));
    }

    [AvaloniaFact]
    public async Task UpdateAll_ReplacesEveryOlderVersion_WithABackup()
    {
        await using var ui = await UiSession.StartAsync(nameof(UpdateAll_ReplacesEveryOlderVersion_WithABackup));
        var pen = ui.NewPen("pen")
            .WithFile("Doprava_1001.bnl", Bytes("old doprava", 5_000))
            .WithFile("Zverolekar.bnl", Bytes("old zverolekar", 6_500))
            .WithFile("velka_kniha_her_3000.bnl", ui.Catalog.Content(VelkaKnihaHer));
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, Doprava, "Starší v tužce");
        Assert.True(ui.ShowsText("Novější verze knížek: 2"));
        ui.Screenshot("notice");

        ui.Click(ui.ButtonWithText("Aktualizovat vše"));

        await WaitForMatchedPen(ui, Doprava, "V tužce");
        await WaitForMatchedPen(ui, Zverolekar, "V tužce");
        await ui.WaitUntil(() => !ui.HasButton("Aktualizovat vše"), "notice gone");
        await ui.WaitUntil(() => ui.Host.Backups.List().Count == 2, "both old files backed up");
        Assert.Equal(NotOnPen, ui.CatalogBadge(Atlas)); // updating does not add books
        Assert.Contains(Directory.GetFiles(pen.Root), f => File.ReadAllBytes(f).SequenceEqual(ui.Catalog.Content(Doprava)));
    }

    [AvaloniaFact]
    public async Task ArrowKeys_MoveBetweenTheCardsAsTheyAreSeen()
    {
        // Two columns next to the sidebar.
        await using var ui = await UiSession.StartAsync(nameof(ArrowKeys_MoveBetweenTheCardsAsTheyAreSeen), width: 640);
        Assert.Equal(2, ui.CatalogList.GetVisualDescendants().OfType<CardPanel>().Single().Columns);
        var titles = ui.CatalogTitles();
        ui.FocusRow(ui.CatalogRow(titles[0]));

        ui.PressKey(Key.Right, PhysicalKey.ArrowRight);
        Assert.Equal(titles[1], Selected(ui));
        ui.PressKey(Key.Down, PhysicalKey.ArrowDown);
        Assert.Equal(titles[3], Selected(ui));
        ui.PressKey(Key.Left, PhysicalKey.ArrowLeft);
        Assert.Equal(titles[2], Selected(ui));
        ui.PressKey(Key.Up, PhysicalKey.ArrowUp);
        Assert.Equal(titles[0], Selected(ui));
        ui.PressKey(Key.End, PhysicalKey.End);
        Assert.Equal(titles[3], Selected(ui));
    }

    [AvaloniaFact]
    public async Task Covers_AreLoadedForTheVisibleCards()
    {
        await using var ui = await UiSession.StartAsync(nameof(Covers_AreLoadedForTheVisibleCards));

        await ui.WaitUntil(() => ui.CatalogRows().Select(r => (BookItemViewModel)r.DataContext!)
            .Where(b => b.HasCover).All(b => b.Cover is not null), "covers loaded");
        Assert.Contains(ui.CatalogRows(), r => ((BookItemViewModel)r.DataContext!).HasCover);

        // A card far from the visible part lets its cover go.
        var book = (BookItemViewModel)ui.CatalogRows().First(r => ((BookItemViewModel)r.DataContext!).HasCover).DataContext!;
        book.ShowCover(near: false);
        Assert.Null(book.Cover);
    }

    [AvaloniaFact]
    public async Task CoversMissedWhileOffline_ComeWithTheNextRefresh()
    {
        await using var first = await UiSession.StartAsync(nameof(CoversMissedWhileOffline_ComeWithTheNextRefresh));
        await using var ui = await first.RestartAsync(configure: s =>
        {
            if (Directory.Exists(first.Paths.CoversDirectory)) Directory.Delete(first.Paths.CoversDirectory, recursive: true);
            foreach (var url in new[] { Url, PolishUrl }.Concat(first.Catalog.Resources.Keys)) s.Unreachable[url] = true;
        });
        await ui.WaitUntil(() => ui.Host.Catalog.StatusText.Contains("offline"), "offline");
        await ui.WaitUntil(() => first.Catalog.Books.All(b => ui.Server.Requests.Contains(b.CoverUrl!)), "covers asked for");
        await ui.SettleAsync();
        Assert.All(ui.CatalogRows(), r => Assert.Null(((BookItemViewModel)r.DataContext!).Cover));

        ui.Server.Unreachable.Clear();
        ui.PressKey(Key.F5, PhysicalKey.F5);

        await ui.WaitUntil(() => ui.CatalogRows().All(r => ((BookItemViewModel)r.DataContext!).Cover is not null), "covers loaded");
    }

    [AvaloniaFact]
    public async Task Sidebar_SwitchesThePages_AndKeepsWhatWasTyped()
    {
        await using var ui = await UiSession.StartAsync(nameof(Sidebar_SwitchesThePages_AndKeepsWhatWasTyped));
        await ui.ConnectAsync(FirstPen(ui));
        await WaitForMatchedPen(ui, Doprava, "V tužce");
        ui.ReplaceText(ui.SearchBox, "doprava");
        await ui.WaitUntil(() => ui.CatalogRows().Count == 1, "search applied");

        ui.Click(Named(ui, "PenNav"));
        Assert.False(ui.Single<CatalogPanel>().IsEffectivelyVisible);
        Assert.True(ui.Single<PenPanel>().IsEffectivelyVisible);
        Assert.Equal(3, ui.PenRows().Count);

        ui.Click(Named(ui, "LibraryNav"));
        Assert.False(ui.Single<PenPanel>().IsEffectivelyVisible);
        Assert.Equal([Doprava], ui.CatalogTitles());
        Assert.Equal("4", ui.Host.Catalog.CountText);
        Assert.Equal("3", ui.Host.Pen.CountText);
    }

    [AvaloniaFact]
    public async Task Eject_UnmountsThePen_AndSaysItCanBeUnplugged()
    {
        var ejector = new FakeEjector();
        await using var ui = await UiSession.StartAsync(
            nameof(Eject_UnmountsThePen_AndSaysItCanBeUnplugged), ejector: ejector);
        Assert.False(ui.HasButton("Vysunout"), "nothing to eject without a pen");
        var pen = FirstPen(ui);
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, Doprava, "V tužce");
        Assert.True(ui.ShowsText("Připojená"));
        ejector.OnEject = _ =>
        {
            ui.Drives.Disconnect(pen);
            return true;
        };

        ui.Click(ui.ButtonWithText("Vysunout"));

        await ui.WaitUntil(() => ui.ShowsText("Tužku můžete odpojit."), "ejected");
        Assert.Equal([pen.Root], ejector.Ejected);
        Assert.False(ui.HasButton("Vysunout"));

        // The next pen is a new start.
        await ui.ConnectAsync(pen);
        await ui.WaitUntil(() => ui.ShowsText("Připojená"), "connected again");
        await ui.DisconnectAsync(pen);
        await ui.WaitUntil(() => ui.ShowsText("Připojte Albi tužku k počítači"), "asks for a pen");
    }

    [AvaloniaFact]
    public async Task Eject_HasAKey_WrittenOnItsButton()
    {
        var ejector = new FakeEjector();
        await using var ui = await UiSession.StartAsync(nameof(Eject_HasAKey_WrittenOnItsButton), ejector: ejector);
        var pen = FirstPen(ui);
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, Doprava, "V tužce");
        Assert.Equal(OperatingSystem.IsMacOS() ? "⌘E" : "Ctrl+E", ToolTip.GetTip(ui.ButtonWithText("Vysunout")));

        ui.PressKey(Key.E, PhysicalKey.E, RawInputModifiers.Control);

        await ui.WaitUntil(() => ejector.Ejected.Count > 0, "ejected");
        Assert.Equal([pen.Root], ejector.Ejected);
    }

    [AvaloniaFact]
    public async Task Eject_OfABusyPen_SaysSo_AndThePenStaysUsable()
    {
        var ejector = new FakeEjector { OnEject = _ => false };
        await using var ui = await UiSession.StartAsync(
            nameof(Eject_OfABusyPen_SaysSo_AndThePenStaysUsable), ejector: ejector);
        await ui.ConnectAsync(FirstPen(ui));
        await WaitForMatchedPen(ui, Doprava, "V tužce");

        ui.Click(ui.ButtonWithText("Vysunout"));

        await ui.WaitUntil(() => ui.ShowsText("Tužku ještě něco používá. Zkuste to za chvíli."), "failure shown");
        await WaitForMatchedPen(ui, Doprava, "V tužce");
        Assert.True(ui.ButtonWithText("Vysunout").IsEffectivelyEnabled);
    }

    [AvaloniaFact]
    public async Task Eject_ThatThePenIgnored_IsForgotten_WhenItIsUnpluggedLater()
    {
        await using var ui = await UiSession.StartAsync(
            nameof(Eject_ThatThePenIgnored_IsForgotten_WhenItIsUnpluggedLater), ejector: new FakeEjector());
        var pen = FirstPen(ui);
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, Doprava, "V tužce");

        ui.Click(ui.ButtonWithText("Vysunout")); // the system says yes, but the disk is still there
        await ui.WaitUntil(() => !ui.Host.Pen.IsEjecting && ui.ShowsText("Připojená"), "still connected");
        await WaitForMatchedPen(ui, Doprava, "V tužce");

        await ui.DisconnectAsync(pen);
        await ui.WaitUntil(() => ui.ShowsText("Připojte Albi tužku k počítači"), "asks for a pen");
    }

    [AvaloniaFact]
    public async Task Eject_NoticedBeforeTheSystemAnswers_StillSaysThatThePenCanGo()
    {
        var answer = new TaskCompletionSource();
        await using var ui = await UiSession.StartAsync(
            nameof(Eject_NoticedBeforeTheSystemAnswers_StillSaysThatThePenCanGo), ejector: new FakeEjector { Delay = answer.Task });
        var pen = FirstPen(ui);
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, Doprava, "V tužce");

        ui.Click(ui.ButtonWithText("Vysunout"));
        await ui.DisconnectAsync(pen); // one of the regular looks at the drives
        await ui.WaitUntil(() => ui.Host.Pen.SelectedPen is null, "the pen is gone");
        answer.SetResult();

        await ui.WaitUntil(() => !ui.Host.Pen.IsEjecting, "answered");
        Assert.True(ui.ShowsText("Tužku můžete odpojit."));
    }

    [AvaloniaFact]
    public async Task Eject_IsNotOffered_WhereTheSystemDoesNotSupportIt()
    {
        await using var ui = await UiSession.StartAsync(nameof(Eject_IsNotOffered_WhereTheSystemDoesNotSupportIt));
        await ui.ConnectAsync(FirstPen(ui));
        await WaitForMatchedPen(ui, Doprava, "V tužce");

        Assert.False(ui.HasButton("Vysunout"));
    }

    [AvaloniaFact]
    public async Task Eject_WaitsForTheRunningTransfer()
    {
        await using var ui = await UiSession.StartAsync(
            nameof(Eject_WaitsForTheRunningTransfer), ejector: new FakeEjector());
        await ui.ConnectAsync(FirstPen(ui));
        await WaitForMatchedPen(ui, VelkaKnihaHer, NotOnPen);
        ui.Server.HoldBooks = true; // the download never finishes

        ui.Click(ui.ButtonWithText("Nahrát", ui.CatalogRow(VelkaKnihaHer)));
        await ui.WaitUntil(() => ((BookItemViewModel)ui.CatalogRow(VelkaKnihaHer).DataContext!).IsTransferring, "progress on the card");
        ui.Screenshot("progress");
        Assert.False(ui.ButtonWithText("Vysunout").IsEffectivelyEnabled);

        Assert.True(ui.Single<TransferCard>().IsEffectivelyVisible);

        ui.Click(CancelOn(ui.CatalogRow(VelkaKnihaHer)));
        await WaitForMatchedPen(ui, VelkaKnihaHer, NotOnPen);
        await ui.WaitUntil(() => !ui.Single<TransferCard>().IsEffectivelyVisible, "sidebar is quiet again");
        await ui.WaitUntil(() => ui.ButtonWithText("Vysunout").IsEffectivelyEnabled, "eject offered again");
    }

    [AvaloniaFact]
    public async Task MacMenu_FollowsTheLanguage_AndItsItemsWork()
    {
        await using var ui = await UiSession.StartAsync(nameof(MacMenu_FollowsTheLanguage_AndItsItemsWork));
        // What Avalonia has put there on a Mac by then; it would not notice another menu.
        var appMenu = new NativeMenu
        {
            new NativeMenuItem("About Avalonia"), new NativeMenuItemSeparator(), new NativeMenuItem("Services") { Menu = [] },
            new NativeMenuItemSeparator(), new NativeMenuItem("Hide PenShelf"), new NativeMenuItem("Hide Others"),
            new NativeMenuItem("Show All"), new NativeMenuItemSeparator(), new NativeMenuItem("Quit"),
        };
        NativeMenu.SetMenu(Application.Current!, appMenu);
        MacMenu.Install(Application.Current!, ui.Window, ui.Host.MainViewModel);
        Assert.Same(appMenu, NativeMenu.GetMenu(Application.Current!));
        IEnumerable<string?> AppItems() => appMenu.Items.OfType<NativeMenuItem>().Where(i => i is not NativeMenuItemSeparator).Select(i => i.Header);
        Assert.Equal(["O aplikaci PenShelf", "Služby", "Skrýt PenShelf", "Skrýt ostatní", "Zobrazit vše", "Ukončit PenShelf"], AppItems());
        ((NativeMenuItem)appMenu.Items[0]).Command!.Execute(null);
        await ui.WaitUntil(() => ui.Visible<AboutView>().Any(), "about panel open");
        ui.PressKey(Key.Escape, PhysicalKey.Escape);

        var menuOfTheWindow = NativeMenu.GetMenu(ui.Window)!;
        var bar = menuOfTheWindow.Items.OfType<NativeMenuItem>().ToList();
        Assert.Equal(["Soubor", "Úpravy", "Zobrazení", "Tužka", "Jazyk", "Okno"], bar.Select(i => i.Header));

        Item(bar[2], "V tužce").Command!.Execute(null);
        Assert.Equal(AppPage.Pen, ui.Host.MainViewModel.Page);
        Item(bar[3], "Zálohy").Command!.Execute(null);
        await ui.WaitUntil(() => ui.BackupsPanel is not null, "backups open");
        ui.PressKey(Key.Escape, PhysicalKey.Escape);

        // ⌘R: refreshes, but in the backups it restores, as the hint there says.
        var pen = ui.NewPen("pen").WithFile("neznama.bnl", Bytes("unknown", 1_234));
        await ui.ConnectAsync(pen);
        await ui.WaitUntil(() => ui.PenFileNames().Count == 1, "pen read");
        await ui.Host.Backups.CreateAsync(pen.Root, "neznama.bnl", new Core.Backups.BackupInfo("Neznámá", "ALBI", Core.Backups.BackupReason.Deleted),
            null, CancellationToken.None);
        File.Delete(pen.PathOf("neznama.bnl"));
        Item(bar[2], "Obnovit").Command!.Execute(null);
        await ui.WaitUntil(() => ui.PenFileNames().Count == 0, "read again");
        Item(bar[3], "Zálohy").Command!.Execute(null);
        await ui.WaitUntil(() => ui.BackupRows().Count == 1, "backup listed");
        ui.Click(ui.BackupRows()[0]);
        Item(bar[2], "Obnovit").Command!.Execute(null);
        await ui.WaitUntil(() => File.Exists(pen.PathOf("neznama.bnl")), "restored");
        ui.PressKey(Key.Escape, PhysicalKey.Escape);

        ui.Host.MainViewModel.Language.Selected = Loc.Languages.Single(l => l.CultureName == "en-US");
        // The same menu, but with new groups in it: macOS shows the name a group had when it was made.
        Assert.Same(menuOfTheWindow, NativeMenu.GetMenu(ui.Window));
        Assert.Empty(menuOfTheWindow.Items.Intersect(bar));
        bar = menuOfTheWindow.Items.OfType<NativeMenuItem>().ToList();
        Assert.Equal(["File", "Edit", "View", "Pen", "Language", "Window"], bar.Select(i => i.Header));
        Assert.True(Item(bar[4], "English").IsChecked);
        Assert.Equal(["About PenShelf", "Services", "Hide PenShelf", "Hide Others", "Show All", "Quit PenShelf"], AppItems());
        NativeMenu.SetMenu(Application.Current!, null!);
    }

    [AvaloniaFact]
    public async Task UpdatingAFilteredBook_KeepsItsCard_UntilItIsDone_ThenItLeaves()
    {
        await using var ui = await UiSession.StartAsync(nameof(UpdatingAFilteredBook_KeepsItsCard_UntilItIsDone_ThenItLeaves));
        await ui.ConnectAsync(ui.NewPen("pen")
            .WithFile("Doprava_1001.bnl", Bytes("old doprava", 5_000))
            .WithFile("Zverolekar.bnl", Bytes("old zverolekar", 6_500)));
        await WaitForMatchedPen(ui, Doprava, "Starší v tužce");
        ui.ClickChip<CatalogPanel>("Starší v tužce");
        await ui.WaitUntil(() => ui.CatalogRows().Count == 2, "only the older ones");
        await ui.SettleAsync();
        var other = ui.CatalogRow(Zverolekar);
        ui.Server.HoldBooks = true;

        ui.Click(ui.ButtonWithText("Aktualizovat", ui.CatalogRow(Doprava)));

        // The card stays under the filter and shows the transfer itself.
        await ui.WaitUntil(() => Book(ui, Doprava).IsTransferring, "progress on the card");
        Assert.Equal([Doprava, Zverolekar], ui.CatalogTitles());
        Assert.Contains(ui.CatalogRow(Doprava).GetVisualDescendants().OfType<ProgressBar>(), b => b.IsEffectivelyVisible);
        Assert.False(ui.HasButton("Aktualizovat", ui.CatalogRow(Doprava)));

        // Canceled: the button is back, the card has not moved.
        ui.Click(CancelOn(ui.CatalogRow(Doprava)));
        await ui.WaitUntil(() => ui.HasButton("Aktualizovat", ui.CatalogRow(Doprava)), "button back");
        Assert.Equal([Doprava, Zverolekar], ui.CatalogTitles());

        // Done: it says so first, then it fades out and leaves; the other card is the same control, not a new one.
        ui.Server.HoldBooks = false;
        ui.Click(ui.ButtonWithText("Aktualizovat", ui.CatalogRow(Doprava)));
        await ui.WaitUntil(() => Book(ui, Doprava).IsDone, "says it is done");
        Assert.Equal("Aktualizováno", UiSession.Badge(ui.CatalogRow(Doprava)));
        ui.Screenshot("done");
        await ui.WaitUntil(() => ui.CatalogTitles().SequenceEqual([Zverolekar]), "the card left");
        Assert.Same(other, ui.CatalogRow(Zverolekar));
    }

    [AvaloniaFact]
    public async Task WithoutAFilter_TheUpdatedCardStays()
    {
        await using var ui = await UiSession.StartAsync(nameof(WithoutAFilter_TheUpdatedCardStays));
        await ui.ConnectAsync(FirstPen(ui));
        await WaitForMatchedPen(ui, Zverolekar, "Starší v tužce");
        var card = ui.CatalogRow(Zverolekar);

        ui.Click(ui.ButtonWithText("Aktualizovat", card));

        await WaitForMatchedPen(ui, Zverolekar, "V tužce");
        Assert.Same(card, ui.CatalogRow(Zverolekar));
        Assert.False(Book(ui, Zverolekar).IsLeaving);
        Assert.Null(Book(ui, Zverolekar).HeldBadge);
    }

    [AvaloniaFact]
    public async Task CancelingAWaitingBook_TakesItOutAtOnce_AndItCanBeOrderedAgain()
    {
        await using var ui = await UiSession.StartAsync(nameof(CancelingAWaitingBook_TakesItOutAtOnce_AndItCanBeOrderedAgain));
        var pen = ui.NewPen("pen").WithFile("doprava_1001.bnl", ui.Catalog.Content(Doprava));
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, VelkaKnihaHer, NotOnPen);
        ui.Server.HoldBooks = true; // the first one blocks the queue
        ui.Click(ui.ButtonWithText("Nahrát", ui.CatalogRow(VelkaKnihaHer)));
        ui.Click(ui.ButtonWithText("Nahrát", ui.CatalogRow(Zverolekar)));
        await ui.WaitUntil(() => UiSession.Badge(ui.CatalogRow(Zverolekar)) == "Ve frontě", "waiting");
        await ui.WaitUntil(() => ui.Host.MainViewModel.Transfers.QueuedCount == 1, "one waits");

        ui.Click(CancelOn(ui.CatalogRow(Zverolekar)));
        Assert.Equal(NotOnPen, ui.CatalogBadge(Zverolekar));

        // Ordered again while the canceled job is still in the queue.
        ui.Click(ui.ButtonWithText("Nahrát", ui.CatalogRow(Zverolekar)));
        Assert.Equal("Ve frontě", ui.CatalogBadge(Zverolekar));
        ui.Server.HoldBooks = false;
        ui.Click(CancelOn(ui.CatalogRow(VelkaKnihaHer)));

        await WaitForMatchedPen(ui, Zverolekar, "V tužce");
        Assert.Equal(NotOnPen, ui.CatalogBadge(VelkaKnihaHer));
    }

    [AvaloniaFact]
    public async Task TheSelectedPen_StaysSelected_WhenAnotherOneComesAndGoes()
    {
        await using var ui = await UiSession.StartAsync(nameof(TheSelectedPen_StaysSelected_WhenAnotherOneComesAndGoes));
        await ui.ConnectAsync(ui.NewPen("pen 1").WithFile("neznama.bnl", Bytes("unknown", 1_234)));
        var second = ui.NewPen("pen 2").WithFile("doprava_1001.bnl", ui.Catalog.Content(Doprava));
        await ui.ConnectAsync(second);
        await ui.SelectPenAsync(second);
        await WaitForMatchedPen(ui, Doprava, "V tužce");
        var changes = 0;
        ui.Host.Pen.ContentChanged += (_, _) => changes++;

        ui.Drives.FreeBytes -= 5_000; // a book was written meanwhile
        var other = ui.NewPen("pen 0");
        await ui.ConnectAsync(other);
        await ui.WaitUntil(() => ui.Host.Pen.Pens.Count == 3, "three pens");
        Assert.Equal((second.Root, 0), (ui.Host.Pen.SelectedPen!.Root, changes));
        Assert.Equal(second.Root, Assert.IsType<Core.Pen.PenDrive>(((ComboBox)Named(ui, "PenPicker")).SelectedItem).Root);
        Assert.Equal("V tužce", ui.CatalogBadge(Doprava));

        await ui.DisconnectAsync(other); // now with the same free space
        await ui.WaitUntil(() => ui.Host.Pen.Pens.Count == 2, "two pens");
        Assert.Equal((second.Root, 0), (ui.Host.Pen.SelectedPen!.Root, changes));
        Assert.Equal(second.Root, Assert.IsType<Core.Pen.PenDrive>(((ComboBox)Named(ui, "PenPicker")).SelectedItem).Root);
    }

    [AvaloniaFact]
    public async Task AnOlderFileThatMayBeAnotherBook_StaysOnThePen_SoTheCardOnlyOffersToUpload()
    {
        await using var ui = await UiSession.StartAsync(nameof(AnOlderFileThatMayBeAnotherBook_StaysOnThePen_SoTheCardOnlyOffersToUpload));
        var pen = ui.NewPen("pen").WithFile("stara_2600.bnl", Bytes("old zverolekar", 6_500)); // the Polish 2600 is another book
        await ui.ConnectAsync(pen);
        await ui.WaitUntil(() => Book(ui, Zverolekar).Badge == BadgeKind.OlderOnPen, "found");
        var card = ui.CatalogRow(Zverolekar);
        Assert.False(ui.HasButton("Aktualizovat vše"));
        Assert.Equal("Nahrát do tužky: " + Zverolekar, AutomationProperties.GetName(ui.ButtonWithText("Nahrát", card)));
        Assert.EndsWith(", Možná starší v tužce", Book(ui, Zverolekar).AccessibleName);
        ui.Screenshot("card");

        ui.Click(ui.ButtonWithText("Nahrát", card));

        await ui.WaitUntil(() => ui.CatalogBadge(Zverolekar) == "Nahráno", "says what happened");
        await WaitForMatchedPen(ui, Zverolekar, "V tužce");
        Assert.Equal(["stara_2600.bnl", "zverolekar_2600.bnl"], Directory.GetFiles(pen.Root).Select(Path.GetFileName).Order());
        Assert.Empty(ui.Host.Backups.List());
    }

    [AvaloniaFact]
    public async Task ABookAndItsBundle_AreUpdatedTogether()
    {
        await using var ui = await UiSession.StartAsync(nameof(ABookAndItsBundle_AreUpdatedTogether), catalog: new TestCatalog(withBundle: true));
        var pen = ui.NewPen("pen").WithFile("doprava_1001.bnl", Bytes("old doprava", 5_000));
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, Doprava, "Starší v tužce");
        await WaitForMatchedPen(ui, Bundle, "Starší v tužce");
        Assert.True(ui.ShowsText("Novější verze knížek: 1"));
        ui.Server.HoldBooks = true;

        ui.Click(ui.ButtonWithText("Aktualizovat vše"));

        await ui.WaitUntil(() => Book(ui, Doprava).IsTransferring && Book(ui, Bundle).IsTransferring, "both cards show it");
        Assert.False(ui.HasButton("Aktualizovat vše"));
        Assert.True(ui.ShowsText("Aktualizuji knížky, zbývá: 1"));

        // Either of the cards can stop it.
        ui.Click(CancelOn(ui.CatalogRow(Bundle)));
        await WaitForMatchedPen(ui, Doprava, "Starší v tužce");
        ui.Server.HoldBooks = false;
        ui.Click(ui.ButtonWithText("Aktualizovat", ui.CatalogRow(Bundle)));

        await WaitForMatchedPen(ui, Bundle, "V tužce");
        await WaitForMatchedPen(ui, Doprava, "V tužce");
        Assert.Single(Directory.GetFiles(pen.Root, "*.bnl"));
        Assert.False(ui.Host.MainViewModel.Transfers.HasFailure);
    }

    [AvaloniaFact]
    public async Task CancelingEverything_TakesTheWaitingBooksOutAtOnce_AlsoThoseOrderedAgain()
    {
        await using var ui = await UiSession.StartAsync(nameof(CancelingEverything_TakesTheWaitingBooksOutAtOnce_AlsoThoseOrderedAgain));
        await ui.ConnectAsync(ui.NewPen("pen").WithFile("neznama.bnl", Bytes("unknown", 1_234)));
        await WaitForMatchedPen(ui, Doprava, NotOnPen);
        ui.Server.HoldBooks = true;
        foreach (var title in new[] { Doprava, VelkaKnihaHer, Zverolekar }) ui.Click(ui.ButtonWithText("Nahrát", ui.CatalogRow(title)));
        await ui.WaitUntil(() => ui.Host.MainViewModel.Transfers.QueuedCount == 2, "two wait");
        ui.Click(CancelOn(ui.CatalogRow(VelkaKnihaHer)));
        ui.Click(ui.ButtonWithText("Nahrát", ui.CatalogRow(VelkaKnihaHer)));

        ui.Click(ui.ButtonWithText("Zrušit vše"));

        Assert.Equal((NotOnPen, NotOnPen), (ui.CatalogBadge(VelkaKnihaHer), ui.CatalogBadge(Zverolekar)));
        await ui.WaitUntil(() => !ui.Host.MainViewModel.Transfers.HasActive, "nothing left");
        await WaitForMatchedPen(ui, Doprava, NotOnPen);
        ui.Server.HoldBooks = false;
        await ui.SettleAsync();
        Assert.Single(Directory.GetFiles(ui.Host.Pen.SelectedPen!.Root));
    }

    [AvaloniaFact]
    public async Task UnpluggingThePen_KeepsItsWholeQueueForTheNextTime()
    {
        await using var ui = await UiSession.StartAsync(nameof(UnpluggingThePen_KeepsItsWholeQueueForTheNextTime));
        var pen = ui.NewPen("pen").WithFile("neznama.bnl", Bytes("unknown", 1_234));
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, Doprava, NotOnPen);
        ui.Server.HoldBooks = true;
        foreach (var title in new[] { Doprava, VelkaKnihaHer }) ui.Click(ui.ButtonWithText("Nahrát", ui.CatalogRow(title)));
        await ui.WaitUntil(() => ui.Host.MainViewModel.Transfers.QueuedCount == 1, "one waits");

        Directory.Delete(pen.Root, recursive: true);
        await ui.DisconnectAsync(pen);

        var transfers = ui.Host.MainViewModel.Transfers;
        await ui.WaitUntil(() => transfers is { HasActive: false, HasQueue: false, HasFailure: true }, "all of it ended");
        Assert.EndsWith("tužka se odpojila (celkem nedokončených: 2)", transfers.Failure);

        // It comes back as another drive.
        ui.Server.HoldBooks = false;
        await ui.ConnectAsync(ui.NewPen("pen 1").WithFile("neznama.bnl", Bytes("unknown", 1_234)));
        await WaitForMatchedPen(ui, Doprava, NotOnPen);
        ui.Click(ui.ButtonWithText("Zkusit znovu"));
        await WaitForMatchedPen(ui, Doprava, "V tužce");
        await WaitForMatchedPen(ui, VelkaKnihaHer, "V tužce");
        Assert.False(transfers.HasFailure);
    }

    [AvaloniaFact]
    public async Task UnpluggingOneOfTwoPens_DoesNotMoveItsWorkToTheOther()
    {
        await using var ui = await UiSession.StartAsync(nameof(UnpluggingOneOfTwoPens_DoesNotMoveItsWorkToTheOther));
        var (first, other) = (FirstPen(ui), ui.NewPen("pen2").WithFile("doprava_1001.bnl", ui.Catalog.Content(Doprava)));
        await ui.ConnectAsync(first);
        await ui.ConnectAsync(other);
        await WaitForMatchedPen(ui, Doprava, "V tužce");
        var before = Directory.GetFiles(other.Root).Order().ToList();
        ui.Server.HoldBooks = true;
        ui.Click(ui.ButtonWithText("Nahrát", ui.CatalogRow(VelkaKnihaHer)));
        var row = (PenFileViewModel)ui.PenRow("doprava_1001.bnl").DataContext!;
        row.DeleteCommand.Execute(null);
        await ui.WaitUntil(() => ui.Dialog is not null, "asks");
        ui.ConfirmDialog(confirm: true);
        var transfers = ui.Host.MainViewModel.Transfers;
        await ui.WaitUntil(() => transfers.QueuedCount == 1, "the deletion waits");

        var books = Directory.GetFiles(first.Root).ToDictionary(f => Path.GetFileName(f), File.ReadAllBytes);
        Directory.Delete(first.Root, recursive: true);
        await ui.DisconnectAsync(first);
        await ui.WaitUntil(() => transfers is { HasActive: false, HasFailure: true } && ui.Host.Pen.SelectedPen?.Root == other.Root, "the other one is shown");
        ui.Server.HoldBooks = false;
        ui.Click(ui.ButtonWithText("Zkusit znovu"));
        await ui.WaitUntil(() => transfers is { HasActive: false, HasFailure: true }, "still waits for its pen");
        await ui.SettleAsync();
        Assert.Equal(before, Directory.GetFiles(other.Root).Order());

        // It comes back as another drive, while the other pen is still shown.
        var back = ui.NewPen("pen3");
        foreach (var (name, content) in books) back.WithFile(name, content);
        await ui.ConnectAsync(back);
        await ui.WaitUntil(() => ui.Host.Pen.Pens.Count == 2, "it is back");
        ui.Click(ui.ButtonWithText("Zkusit znovu"));
        await ui.WaitUntil(() => transfers is { HasActive: false, HasQueue: false, HasFailure: false }, "all done");
        Assert.Null(ui.Dialog); // it is known by its books
        Assert.Equal(books.Keys.Except(["doprava_1001.bnl"]).Append("velka_kniha_her_3000.bnl").Order(), Directory.GetFiles(back.Root).Select(Path.GetFileName).Order());
        Assert.Equal(before, Directory.GetFiles(other.Root).Order());
    }

    [AvaloniaFact]
    public async Task Undo_DoesNotBeginToMeanSomethingElse_UnderTheFinger_AndEndsWithItsPen()
    {
        await using var ui = await UiSession.StartAsync(nameof(Undo_DoesNotBeginToMeanSomethingElse_UnderTheFinger_AndEndsWithItsPen));
        var pen = ui.NewPen("pen").WithFile("Doprava_1001.bnl", Bytes("old doprava", 5_000)).WithFile("Zverolekar.bnl", Bytes("old zverolekar", 6_500));
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, Doprava, "Starší v tužce");
        var transfers = ui.Host.MainViewModel.Transfers;
        var second = new TaskCompletionSource();
        ui.Writer.Delayed["zverolekar_2600.bnl"] = second.Task;
        ui.Click(ui.ButtonWithText("Aktualizovat vše"));
        await ui.WaitUntil(() => transfers.Message == "Aktualizováno v tužce: " + Doprava && transfers.CanUndo, "the first one is done");

        ui.Hover(ui.ButtonWithText("Vrátit zpět"));
        second.SetResult();
        await ui.WaitUntil(() => !transfers.HasActive, "the second one is done as well");
        await ui.SettleAsync();
        Assert.Equal("Aktualizováno v tužce: " + Doprava, transfers.Message);
        ui.Hover(ui.SearchBox);
        transfers.HideMessage(); // its time is up
        Assert.Equal(("Aktualizováno v tužce: " + Zverolekar, true), (transfers.Message, transfers.CanUndo));

        await ui.DisconnectAsync(pen);
        await ui.WaitUntil(() => ui.Host.Pen.SelectedPen is null && !transfers.CanUndo, "nothing to undo without the pen");
    }

    [AvaloniaFact]
    public async Task Eject_OfAPenThatIsNotShownAnyMore_SaysNothingAboutTheOther()
    {
        var answer = new TaskCompletionSource();
        await using var ui = await UiSession.StartAsync(
            nameof(Eject_OfAPenThatIsNotShownAnyMore_SaysNothingAboutTheOther), ejector: new FakeEjector { Delay = answer.Task });
        var (first, other) = (FirstPen(ui), SecondPen(ui));
        await ui.ConnectAsync(first);
        await ui.ConnectAsync(other);
        await WaitForMatchedPen(ui, Doprava, "V tužce");
        ui.Click(ui.ButtonWithText("Vysunout"));
        Assert.Equal("Vysouvám…", ui.Host.Pen.CardText);

        await ui.DisconnectAsync(first); // the system is still busy with it
        await ui.WaitUntil(() => ui.Host.Pen.SelectedPen?.Root == other.Root, "the other one is shown");
        Assert.NotEqual("Vysouvám…", ui.Host.Pen.CardText);
        answer.SetResult();
        await ui.WaitUntil(() => !ui.Host.Pen.IsEjecting, "answered");
        await ui.DisconnectAsync(other); // just pulled out

        await ui.WaitUntil(() => ui.Host.Pen.SelectedPen is null, "no pen");
        Assert.False(ui.ShowsText("Tužku můžete odpojit."));
    }

    [AvaloniaFact]
    public async Task WaitingBooks_AreAStack_ThatOpensIntoAList()
    {
        await using var ui = await UiSession.StartAsync(nameof(WaitingBooks_AreAStack_ThatOpensIntoAList));
        await ui.ConnectAsync(ui.NewPen("pen").WithFile("neznama.bnl", Bytes("unknown", 1_234)));
        await WaitForMatchedPen(ui, Doprava, NotOnPen);
        ui.Server.HoldBooks = true;
        var stack = ui.Single<TransferCard>();
        foreach (var title in new[] { Doprava, VelkaKnihaHer }) ui.Click(ui.ButtonWithText("Nahrát", ui.CatalogRow(title)));
        await ui.WaitUntil(() => ui.ShowsText("+1 ve frontě"), "one waits");
        Assert.Equal(1, Edges(stack));

        ui.Click(ui.ButtonWithText("Nahrát", ui.CatalogRow(Zverolekar)));
        await ui.WaitUntil(() => ui.ShowsText("+2 ve frontě"), "two wait");
        Assert.Equal(2, Edges(stack));
        Assert.Empty(Waiting(stack));
        ui.Screenshot("stack");

        ui.Click(Named(ui, "QueueToggle"));
        await ui.WaitUntil(() => Waiting(stack).Count == 2, "list open");
        Assert.Equal([VelkaKnihaHer, Zverolekar], Waiting(stack));
        Assert.Equal(0, Edges(stack));
        ui.Screenshot("list");

        // Taking one out of the list frees its card in the library too.
        ui.Click(stack.GetVisualDescendants().OfType<Button>()
            .First(b => b.IsEffectivelyVisible && b.DataContext is QueuedTransferViewModel));
        await ui.WaitUntil(() => Waiting(stack).SequenceEqual([Zverolekar]), "one left");
        Assert.True(ui.ShowsText("+1 ve frontě"));
        Assert.Equal(NotOnPen, ui.CatalogBadge(VelkaKnihaHer));
        Assert.Equal("Ve frontě", ui.CatalogBadge(Zverolekar));

        // The last one out closes the list, so the next queue starts as a stack again.
        ui.Click(stack.GetVisualDescendants().OfType<Button>()
            .First(b => b.IsEffectivelyVisible && b.DataContext is QueuedTransferViewModel));
        await ui.WaitUntil(() => !ui.Host.MainViewModel.Transfers.HasQueue, "nothing waits");
        Assert.False(ui.Host.MainViewModel.Transfers.IsQueueOpen);
        Assert.True(stack.IsEffectivelyVisible, "the running one is still there");
    }

    [AvaloniaFact]
    public async Task DeletingFromTheLibrary_AsksFirst_ThenTheCardLeaves_AndUndoBringsItBack()
    {
        await using var ui = await UiSession.StartAsync(nameof(DeletingFromTheLibrary_AsksFirst_ThenTheCardLeaves_AndUndoBringsItBack));
        var pen = FirstPen(ui);
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, Doprava, "V tužce");
        Assert.DoesNotContain(ui.CatalogRow(Atlas).GetVisualDescendants().OfType<Button>(), IsVisibleDelete);
        ui.ClickChip<CatalogPanel>("V tužce");
        await ui.WaitUntil(() => ui.CatalogRows().Count == 1, "only what is on the pen");
        await ui.SettleAsync();

        // Refused: nothing happens.
        ui.Click(DeleteOn(ui.CatalogRow(Doprava)));
        await ui.WaitUntil(() => ui.Dialog is not null, "asks first");
        ui.Screenshot("asks");
        ui.ConfirmDialog(confirm: false);
        await ui.WaitUntil(() => ui.Dialog is null, "dialog closed");
        Assert.Equal("V tužce", ui.CatalogBadge(Doprava));

        ui.Click(DeleteOn(ui.CatalogRow(Doprava)));
        await ui.WaitUntil(() => ui.Dialog is not null, "asks again");
        ui.ConfirmDialog(confirm: true);
        await ui.WaitUntil(() => ui.CatalogRows().Count == 1 && ui.CatalogBadge(Doprava) == "Smazáno", "says it is done");
        Assert.False(File.Exists(pen.PathOf("doprava_1001.bnl")));
        await ui.WaitUntil(() => ui.CatalogRows().Count == 0, "the card left the filter");

        ui.Click(ui.ButtonWithText("Vrátit zpět"));
        await ui.WaitUntil(() => File.Exists(pen.PathOf("doprava_1001.bnl")), "file is back");
        await ui.WaitUntil(() => ui.CatalogTitles().SequenceEqual([Doprava]), "card is back");
    }

    [AvaloniaFact]
    public async Task ATransferFasterThanTheWindow_StillSaysOnTheCardThatItIsDone()
    {
        await using var ui = await UiSession.StartAsync(nameof(ATransferFasterThanTheWindow_StillSaysOnTheCardThatItIsDone));
        var pen = FirstPen(ui);
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, Doprava, "V tužce");
        ui.Click(DeleteOn(ui.CatalogRow(Doprava)));
        await ui.WaitUntil(() => ui.Dialog is not null, "asks first");

        // The window orders the deletion and is then busy until the file is gone.
        ((ConfirmDialogViewModel)ui.Dialog!.DataContext!).ConfirmCommand.Execute(null);
        Thread.Sleep(200); // the answer waits for the window now
        var deleted = false;
        Dispatcher.UIThread.Post(() =>
        {
            deleted = SpinWait.SpinUntil(() => !File.Exists(pen.PathOf("doprava_1001.bnl")), TimeSpan.FromSeconds(10));
            Thread.Sleep(200);
        });
        Dispatcher.UIThread.RunJobs();
        Assert.True(deleted);

        await ui.WaitUntil(() => ui.CatalogBadge(Doprava) == "Smazáno", "says it is done", TimeSpan.FromSeconds(3));
        await ui.WaitUntil(() => ui.CatalogBadge(Doprava) == NotOnPen, "plain state");
    }

    [AvaloniaFact]
    public async Task DeletingOnThePenPage_WithTheButton_KeepsTheOtherRowsInPlace()
    {
        await using var ui = await UiSession.StartAsync(nameof(DeletingOnThePenPage_WithTheButton_KeepsTheOtherRowsInPlace));
        var pen = FirstPen(ui);
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, Doprava, "V tužce");
        var kept = (PenFileViewModel)ui.PenRow("Zverolekar.bnl").DataContext!;

        ui.Click(DeleteOn(ui.PenRow("neznama.bnl"))); // also a file the catalog does not know
        await ui.WaitUntil(() => ui.Dialog is not null, "asks first");
        ui.ConfirmDialog(confirm: true);

        await ui.WaitUntil(() => ui.PenRows().Count == 2, "row gone");
        Assert.False(File.Exists(pen.PathOf("neznama.bnl")));
        Assert.Single(ui.Host.Backups.List());
        // The same row with its title, not a new one waiting to be recognized again.
        Assert.Same(kept, ui.PenRow("Zverolekar.bnl").DataContext);
        Assert.Equal(Zverolekar, kept.Title);
    }

    [AvaloniaFact]
    public async Task AWaitingDeletion_ShowsOnTheCard_AndCanBeCanceled()
    {
        await using var ui = await UiSession.StartAsync(nameof(AWaitingDeletion_ShowsOnTheCard_AndCanBeCanceled));
        var pen = FirstPen(ui);
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, Doprava, "V tužce");
        ui.Server.HoldBooks = true; // an upload blocks the queue
        ui.Click(ui.ButtonWithText("Nahrát", ui.CatalogRow(VelkaKnihaHer)));

        ui.Click(DeleteOn(ui.CatalogRow(Doprava)));
        await ui.WaitUntil(() => ui.Dialog is not null, "asks first");
        ui.ConfirmDialog(confirm: true);
        await ui.WaitUntil(() => ui.CatalogBadge(Doprava) == "Ve frontě", "waits");

        ui.Click(CancelOn(ui.CatalogRow(Doprava)));
        Assert.Equal("V tužce", ui.CatalogBadge(Doprava));
        ui.Click(CancelOn(ui.CatalogRow(VelkaKnihaHer)));
        await ui.WaitUntil(() => !ui.Host.MainViewModel.Transfers.HasActive, "queue empty");
        Assert.True(File.Exists(pen.PathOf("doprava_1001.bnl")));
    }

    [AvaloniaFact]
    public async Task ADeletionCanceledAndOrderedAgain_StillHappens()
    {
        await using var ui = await UiSession.StartAsync(nameof(ADeletionCanceledAndOrderedAgain_StillHappens));
        var pen = FirstPen(ui);
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, Doprava, "V tužce");
        ui.Server.HoldBooks = true;
        ui.Click(ui.ButtonWithText("Nahrát", ui.CatalogRow(VelkaKnihaHer)));
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            ui.Click(DeleteOn(ui.CatalogRow(Doprava)));
            await ui.WaitUntil(() => ui.Dialog is not null, "asks first");
            ui.ConfirmDialog(confirm: true);
            await ui.WaitUntil(() => ui.CatalogBadge(Doprava) == "Ve frontě", "waits");
            if (attempt == 1) ui.Click(CancelOn(ui.CatalogRow(Doprava)));
        }

        ui.Click(CancelOn(ui.CatalogRow(VelkaKnihaHer)));

        await WaitForMatchedPen(ui, Doprava, NotOnPen);
        Assert.False(File.Exists(pen.PathOf("doprava_1001.bnl")));
    }

    [AvaloniaFact]
    public async Task Backups_ShowTheCover_AndWhenItHappened_InPlainWords()
    {
        await using var ui = await UiSession.StartAsync(nameof(Backups_ShowTheCover_AndWhenItHappened_InPlainWords));
        var pen = FirstPen(ui);
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, Doprava, "V tužce");
        foreach (var (file, title) in new[] { ("doprava_1001.bnl", Doprava), ("neznama.bnl", "neznama.bnl") })
            await ui.Host.Backups.CreateAsync(pen.Root, file,
                new Core.Backups.BackupInfo(title, "ALBI", Core.Backups.BackupReason.Deleted), null, CancellationToken.None);

        await ui.OpenBackupsAsync();

        await ui.WaitUntil(() => ui.BackupRows().Count == 2, "backups listed");
        BackupItemViewModel Row(string title) =>
            ui.BackupRows().Select(r => (BackupItemViewModel)r.DataContext!).Single(b => b.Title == title);
        await ui.WaitUntil(() => Row(Doprava).Cover is not null, "cover from the catalog");
        Assert.Null(Row("neznama.bnl").Cover);
        Assert.True(ui.ShowsTextStartingWith("Zálohy: 2 · v počítači zabírají "));
        ui.Screenshot("backups");

        var now = new DateTime(2026, 12, 22, 21, 45, 0);
        Assert.Equal("dnes 9:05", BackupItemViewModel.When(new DateTime(2026, 12, 22, 9, 5, 0), now));
        Assert.Equal("včera 23:59", BackupItemViewModel.When(new DateTime(2026, 12, 21, 23, 59, 0), now));
        Assert.Equal("20.12.2026", BackupItemViewModel.When(new DateTime(2026, 12, 20, 1, 0, 0), now));
    }

    private static bool IsVisibleDelete(Button button) => button.IsEffectivelyVisible && button.Classes.Contains("icon");

    private static Button DeleteOn(Control row) => row.GetVisualDescendants().OfType<Button>().Single(IsVisibleDelete);

    [AvaloniaFact]
    public async Task TheNextBook_TakesTheFrontOfTheStack()
    {
        await using var ui = await UiSession.StartAsync(nameof(TheNextBook_TakesTheFrontOfTheStack));
        var pen = ui.NewPen("pen").WithFile("neznama.bnl", Bytes("unknown", 1_234));
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, Doprava, NotOnPen);
        ui.Server.HoldBooks = true;
        ui.Click(ui.ButtonWithText("Nahrát", ui.CatalogRow(Doprava)));
        ui.Click(ui.ButtonWithText("Nahrát", ui.CatalogRow(VelkaKnihaHer)));
        await ui.WaitUntil(() => ui.Host.MainViewModel.Transfers is { ActiveTitle: Doprava, QueuedCount: 1 }, "first runs");

        ui.Click(CancelOn(ui.CatalogRow(Doprava)));

        await ui.WaitUntil(() => ui.Host.MainViewModel.Transfers is { ActiveTitle: VelkaKnihaHer, QueuedCount: 0 }, "second runs");
        Assert.True(ui.Single<TransferCard>().IsEffectivelyVisible);
        Assert.StartsWith("Stahuji", ui.Host.MainViewModel.Transfers.PhaseText);
    }

    [AvaloniaFact]
    public async Task TheNextBook_IsDownloadedWhileThePenIsBusy_AndItsCardSaysSo()
    {
        await using var ui = await UiSession.StartAsync(nameof(TheNextBook_IsDownloadedWhileThePenIsBusy_AndItsCardSaysSo));
        var pen = ui.NewPen("pen").WithFile("Zverolekar.bnl", Bytes("old zverolekar", 6_500));
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, Doprava, NotOnPen);
        var (written, downloaded) = (new TaskCompletionSource(), new TaskCompletionSource());
        ui.Writer.Delayed["doprava_1001.bnl"] = written.Task;
        var url = ui.Catalog.Book(Zverolekar).Files[0].Url;
        ui.Server.Delayed[url] = downloaded.Task;

        ui.Click(ui.ButtonWithText("Nahrát", ui.CatalogRow(Doprava)));
        ui.Click(ui.ButtonWithText("Aktualizovat", ui.CatalogRow(Zverolekar)));
        ui.Click(ui.ButtonWithText("Nahrát", ui.CatalogRow(VelkaKnihaHer)));

        await ui.WaitUntil(() => Book(ui, Doprava).ProgressText.StartsWith("Nahrávám", StringComparison.Ordinal)
            && Book(ui, Zverolekar) is { IsTransferring: true, ProgressText: "Stahuji 0 %" }, "one is written, the next downloaded");
        Assert.Equal("Ve frontě", ui.CatalogBadge(VelkaKnihaHer)); // only one ahead
        ui.Click(Named(ui, "QueueToggle"));
        await ui.WaitUntil(() => ui.ShowsText("+2 ve frontě") && Notes(ui).SequenceEqual(["Stahuji 0 %"]), "told in the queue too");
        ui.Screenshot("downloading");

        downloaded.SetResult();
        await ui.WaitUntil(() => Book(ui, Zverolekar) is { ProgressText: "Staženo", Progress: 100 }, "it is here");
        Assert.Equal(["Staženo"], Notes(ui));
        Assert.Equal("Staženo", ((PenFileViewModel)ui.PenRow("Zverolekar.bnl").DataContext!).ProgressText);
        ui.Show(AppPage.Library);
        ui.Screenshot("downloaded");
        Assert.Equal("Ve frontě", ui.CatalogBadge(VelkaKnihaHer));

        // The last one goes ahead instead when the next one is canceled, and the card of that is free again.
        ui.Click(CancelOn(ui.CatalogRow(Zverolekar)));
        await ui.WaitUntil(() => Book(ui, VelkaKnihaHer).ProgressText == "Staženo", "another one is here");
        Assert.Equal("Starší v tužce", ui.CatalogBadge(Zverolekar));

        written.SetResult();
        await WaitForMatchedPen(ui, VelkaKnihaHer, "V tužce");
        await WaitForMatchedPen(ui, Doprava, "V tužce");
        Assert.Equal(1, ui.Server.Requests.Count(r => r == ui.Catalog.Book(VelkaKnihaHer).Files[0].Url));
    }

    [AvaloniaFact]
    public async Task WhatFailed_StaysOnScreen_UntilItIsTriedAgain()
    {
        await using var ui = await UiSession.StartAsync(nameof(WhatFailed_StaysOnScreen_UntilItIsTriedAgain));
        await ui.ConnectAsync(ui.NewPen("pen").WithFile("neznama.bnl", Bytes("unknown", 1_234)));
        await WaitForMatchedPen(ui, Doprava, NotOnPen);
        var transfers = ui.Host.MainViewModel.Transfers;
        foreach (var file in new[] { "doprava_1001.bnl", "velka_kniha_her_3000.bnl" })
            ui.Writer.Failing[file] = new Core.Pen.PenUnavailableException("unplugged");

        foreach (var title in new[] { Doprava, VelkaKnihaHer, Zverolekar }) ui.Click(ui.ButtonWithText("Nahrát", ui.CatalogRow(title)));

        await ui.WaitUntil(() => transfers.Message == "Nahráno: " + Zverolekar, "the last one went well");
        Assert.Equal($"Nepodařilo se nahrát {VelkaKnihaHer}: tužka se odpojila (celkem nedokončených: 2)", transfers.Failure);
        ui.Screenshot("failed");
        await ui.WaitUntil(() => !transfers.HasMessage, "the good news leaves by itself");
        Assert.True(transfers.HasFailure);

        // One of them ordered again from its card, and the rest with one click.
        ui.Writer.Failing.TryRemove("velka_kniha_her_3000.bnl", out _);
        ui.Click(ui.ButtonWithText("Nahrát", ui.CatalogRow(VelkaKnihaHer)));
        await ui.WaitUntil(() => transfers.Failure == $"Nepodařilo se nahrát {Doprava}: tužka se odpojila", "one left");
        ui.Click(ui.ButtonWithText("Zkusit znovu"));
        await ui.WaitUntil(() => transfers is { HasFailure: true, HasActive: false }, "failed once more");
        ui.Writer.Failing.Clear();
        ui.Click(ui.ButtonWithText("Zkusit znovu"));
        Assert.False(transfers.HasFailure);

        await WaitForMatchedPen(ui, Doprava, "V tužce");
        Assert.False(transfers.HasFailure);

        // Or it is let go.
        ui.Writer.Failing["atlas_sveta.bnl"] = new IOException("The device is not ready.");
        ui.Click(ui.ButtonWithText("Nahrát", ui.CatalogRow(Atlas)));
        await ui.WaitUntil(() => transfers.HasFailure, "failed");
        ui.Click(Named(ui, "DismissFailureButton"));
        Assert.False(transfers.HasFailure);
        Assert.Equal(NotOnPen, ui.CatalogBadge(Atlas));
    }

    [AvaloniaFact]
    public async Task AnUpdateThatLosesTheOldVersion_SaysWhereItIs()
    {
        await using var ui = await UiSession.StartAsync(nameof(AnUpdateThatLosesTheOldVersion_SaysWhereItIs));
        await ui.ConnectAsync(ui.NewPen("pen").WithFile("Doprava_1001.bnl", Bytes("old doprava", 5_000)));
        await WaitForMatchedPen(ui, Doprava, "Starší v tužce");
        var transfers = ui.Host.MainViewModel.Transfers;
        ui.Writer.LosesOld = true;

        ui.Click(ui.ButtonWithText("Aktualizovat", ui.CatalogRow(Doprava)));

        await ui.WaitUntil(() => transfers.HasFailure, "failed");
        Assert.Equal($"Nepodařilo se nahrát {Doprava}: tužka se odpojila. Původní soubor v tužce chybí, najdete ho v okně Zálohy.",
            transfers.Failure);
        ui.Screenshot("lost");
        await WaitForMatchedPen(ui, Doprava, NotOnPen);
        Assert.Single(ui.Host.Backups.List());

        ui.Writer.LosesOld = false;
        ui.Click(ui.ButtonWithText("Zkusit znovu"));
        await WaitForMatchedPen(ui, Doprava, "V tužce");
        Assert.False(transfers.HasFailure);
    }

    private static List<string> Notes(UiSession ui) =>
        ui.Visible<TextBlock>().Where(t => t.Name == "NoteText").Select(t => t.Text!).ToList();

    private static int Edges(TransferCard stack) =>
        stack.GetVisualDescendants().OfType<Border>().Count(b => b.Classes.Contains("stacked") && b.IsEffectivelyVisible);

    private static List<string> Waiting(TransferCard stack) =>
        stack.GetVisualDescendants().OfType<TextBlock>()
            .Where(t => t.IsEffectivelyVisible && t.DataContext is QueuedTransferViewModel q && t.Text == q.Title)
            .Select(t => t.Text!).ToList();

    [AvaloniaFact]
    public async Task UpdatingAll_KeepsTheNoticeUntilTheLastOneIsDone()
    {
        await using var ui = await UiSession.StartAsync(nameof(UpdatingAll_KeepsTheNoticeUntilTheLastOneIsDone));
        await ui.ConnectAsync(FirstPen(ui));
        await WaitForMatchedPen(ui, Zverolekar, "Starší v tužce");
        ui.Server.HoldBooks = true;

        ui.Click(ui.ButtonWithText("Aktualizovat vše"));

        await ui.WaitUntil(() => ui.ShowsText("Aktualizuji knížky, zbývá: 1"), "notice tells what runs");
        Assert.False(ui.HasButton("Aktualizovat vše"));
        ui.Click(CancelOn(ui.CatalogRow(Zverolekar)));
        await ui.WaitUntil(() => ui.HasButton("Aktualizovat vše"), "offered again");
    }

    [AvaloniaFact]
    public async Task UpdateOnThePenPage_ShowsItsProgressOnTheRow()
    {
        await using var ui = await UiSession.StartAsync(nameof(UpdateOnThePenPage_ShowsItsProgressOnTheRow));
        await ui.ConnectAsync(FirstPen(ui));
        await WaitForMatchedPen(ui, Zverolekar, "Starší v tužce");
        ui.Server.HoldBooks = true;

        ui.Click(ui.ButtonWithText("Aktualizovat", ui.PenRow("Zverolekar.bnl")));

        await ui.WaitUntil(() => ((PenFileViewModel)ui.PenRow("Zverolekar.bnl").DataContext!).IsTransferring, "progress on the row");
        Assert.False(ui.HasButton("Aktualizovat", ui.PenRow("Zverolekar.bnl")));
        ui.Screenshot("row-progress");
        ui.Click(ui.ButtonWithText("Zrušit", ui.Single<TransferCard>()));
        await ui.WaitUntil(() => ui.HasButton("Aktualizovat", ui.PenRow("Zverolekar.bnl")), "button back");
    }

    [AvaloniaFact]
    public async Task ABookThatCameWithItsBundle_AlsoSaysSoBeforeItLeaves()
    {
        await using var ui = await UiSession.StartAsync(nameof(ABookThatCameWithItsBundle_AlsoSaysSoBeforeItLeaves));
        var target = new FixedTarget { State = UploadAvailability.OlderOnPen };
        var card = new BookItemViewModel(ui.Catalog.Book(Doprava), null!, ui.Launcher, target);
        Assert.False(card.RefreshUploadState());

        target.State = UploadAvailability.AlreadyOnPen; // never queued itself
        Assert.True(card.RefreshUploadState());
        Assert.Equal(BadgeKind.OlderOnPen, card.HeldBadge);
        Assert.Equal(BadgeKind.OnPen, card.Badge);
        Assert.False(card.RefreshUploadState());

        // A pen that already has the book when it is connected is nothing to announce.
        target.State = UploadAvailability.Checking;
        card.RefreshUploadState();
        target.State = UploadAvailability.AlreadyOnPen;
        Assert.False(card.RefreshUploadState());
        Assert.Null(card.HeldBadge);
    }

    [AvaloniaFact]
    public void AFileThatCannotBeRead_SaysSo()
    {
        Loc.ApplyCulture(["--lang", "cs"]);
        var file = new Core.Pen.PenFile("doprava_1001.bnl", 5_000, DateTimeOffset.UnixEpoch);
        var row = new PenFileViewModel(file, null!);

        row.Apply(new Core.Matching.PenFileMatch(file, Core.Matching.MatchKind.Unknown, []) { IsUnreadable = true });

        Assert.Equal(("Nejde přečíst", BadgeKind.Unknown), (row.StatusText, row.Badge));
    }

    [AvaloniaTheory]
    [InlineData(true, "možná: Doprava")]
    [InlineData(false, "Doprava")]
    public void ADoubtfulMatch_IsOnlySuggested(bool isDoubtful, string title)
    {
        Loc.ApplyCulture(["--lang", "cs"]);
        var file = new Core.Pen.PenFile("vlaky_1001.bnl", 4_000, DateTimeOffset.UnixEpoch);
        var row = new PenFileViewModel(file, null!);

        row.Apply(new Core.Matching.PenFileMatch(file, Core.Matching.MatchKind.Older, [new TestCatalog().Book(Doprava)]) { IsDoubtful = isDoubtful });

        Assert.Equal((title, !isDoubtful), (row.Title, row.HasUpdate));
    }

    private sealed class FixedTarget : IUploadTarget
    {
        public UploadAvailability State { get; set; }
        public event EventHandler? Changed { add { } remove { } }
        public string? TargetName => "ALBI";
        public UploadAvailability Check(Core.Catalog.Book book) => State;
        public bool ReplacesOlder(Core.Catalog.Book book) => State == UploadAvailability.OlderOnPen;
        public void Upload(Core.Catalog.Book book) { }
        public void Cancel(Core.Catalog.Book book) { }
        public Task DeleteAsync(Core.Catalog.Book book) => Task.CompletedTask;
    }

    private static BookItemViewModel Book(UiSession ui, string title) => (BookItemViewModel)ui.CatalogRow(title).DataContext!;

    private static Button CancelOn(Control card) =>
        card.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible && b.Classes.Contains("cancel"));

    private static NativeMenuItem Item(NativeMenuItem group, string header) =>
        group.Menu!.Items.OfType<NativeMenuItem>().Single(i => i.Header == header);

    private static Control Named(UiSession ui, string name) => ui.Visible<Control>().Single(c => c.Name == name);

    private static string? Selected(UiSession ui) => (ui.CatalogList.SelectedItem as BookItemViewModel)?.Title;
}
