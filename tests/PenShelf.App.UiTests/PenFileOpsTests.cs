using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using PenShelf.Core.Backups;
using System.Security.Cryptography;
using static PenShelf.App.UiTests.Fakes.TestCatalog;
using static PenShelf.App.UiTests.MainWindowTests;

namespace PenShelf.App.UiTests;

/// <summary>Deleting and updating pen files: confirmation, local backups, Undo and the backup list.</summary>
public sealed class PenFileOpsTests
{
    private const string NotOnPen = "Není v tužce";
    private const string OnPen = "V tužce";
    private const string OlderOnPen = "Starší v tužce";

    private sealed class ManualTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    internal static async Task DeleteFromPenAsync(UiSession ui, string fileName)
    {
        var items = await ui.OpenContextMenuAsync(ui.PenRow(fileName));
        var delete = items.Single(i => (string?)i.Header == "Smazat z tužky…");
        Assert.True(delete.IsEffectivelyEnabled);
        ui.Click(delete);
        await ui.WaitUntil(() => ui.Dialog is not null, "confirmation shown");
    }

    [AvaloniaFact]
    public async Task Delete_Canceled_KeepsFile()
    {
        await using var ui = await UiSession.StartAsync(nameof(Delete_Canceled_KeepsFile));
        var pen = FirstPen(ui);
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, Doprava, OnPen);

        await DeleteFromPenAsync(ui, "doprava_1001.bnl");
        Assert.True(ui.ShowsTextStartingWith($"„{Doprava}“ (doprava_1001.bnl) se smaže z tužky."));
        ui.Screenshot("confirm");
        ui.ConfirmDialog(confirm: false);

        await ui.WaitUntil(() => ui.Dialog is null, "dialog closed");
        Assert.True(File.Exists(pen.PathOf("doprava_1001.bnl")));
        Assert.Empty(ui.Host.Backups.List());
    }

    [AvaloniaTheory]
    [InlineData("Vlaky", true)]
    [InlineData(Bundle, false)] // the same book, only sold with the pen
    public async Task Delete_NamesTheOtherBooksInTheSameFile(string twin, bool isNamed)
    {
        await using var ui = await UiSession.StartAsync(
            $"{nameof(Delete_NamesTheOtherBooksInTheSameFile)}-{isNamed}", catalog: new Fakes.TestCatalog(twin: twin));
        await ui.ConnectAsync(FirstPen(ui));
        await WaitForMatchedPen(ui, twin, OnPen);
        const string both = "Z tužky tím zmizí i: ";

        // From the card of either book, and from the file on the pen.
        foreach (var (title, other) in new[] { (Doprava, twin), (twin, Doprava) })
        {
            ((ViewModels.BookItemViewModel)ui.CatalogRow(title).DataContext!).RemoveCommand.Execute(null);
            await ui.WaitUntil(() => ui.Dialog is not null, "asks");
            Assert.StartsWith($"„{title}“ (doprava_1001.bnl) se smaže z tužky.", ui.Host.MainViewModel.Overlay.Dialog!.Text);
            Assert.Equal(isNamed, ui.Host.MainViewModel.Overlay.Dialog!.Text.EndsWith($"{both}{other}.", StringComparison.Ordinal));
            ui.ConfirmDialog(confirm: false);
            await ui.WaitUntil(() => ui.Dialog is null, "answered");
        }
        await DeleteFromPenAsync(ui, "doprava_1001.bnl");
        ui.Screenshot("shared");
        Assert.Equal(isNamed, ui.ShowsTextStartingWith("„Doprava a další (1)“") && ui.Host.MainViewModel.Overlay.Dialog!.Text.Contains(both + twin));
    }

    [AvaloniaFact]
    public async Task Backups_TheOldVersionComesBack_InsteadOfTheNewOneUnderTheSameName()
    {
        await using var ui = await UiSession.StartAsync(nameof(Backups_TheOldVersionComesBack_InsteadOfTheNewOneUnderTheSameName));
        var old = Bytes("old doprava", 5_500);
        var pen = ui.NewPen("pen").WithFile("doprava_1001.bnl", old);
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, Doprava, OlderOnPen);
        ui.Click(ui.ButtonWithText("Aktualizovat", ui.CatalogRow(Doprava)));
        await WaitForMatchedPen(ui, Doprava, OnPen);

        var panel = await ui.OpenBackupsAsync();
        await ui.WaitUntil(() => ui.BackupRows().Count == 1, "the old version is listed");
        ui.Click(ui.ButtonWithText("Obnovit", panel));

        await ui.WaitUntil(() => File.ReadAllBytes(pen.PathOf("doprava_1001.bnl")).SequenceEqual(old), "the old version is back");
        ui.Hover(ui.ButtonWithText("×", panel)); // it comes to the top of the list, so not under the mouse
        await ui.WaitUntil(() => ui.BackupRows().Count == 2, "the new one has a backup, too");
        Assert.Equal([Doprava, Doprava], ui.Host.Backups.List().Select(b => b.Title));
        Assert.False(ui.Host.MainViewModel.Transfers.HasFailure);
    }

    [AvaloniaFact]
    public async Task Delete_Confirmed_BacksUpRemovesAndUndoRestores()
    {
        await using var ui = await UiSession.StartAsync(nameof(Delete_Confirmed_BacksUpRemovesAndUndoRestores));
        var pen = FirstPen(ui);
        var original = File.ReadAllBytes(pen.PathOf("doprava_1001.bnl"));
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, Doprava, OnPen);

        await DeleteFromPenAsync(ui, "doprava_1001.bnl");
        ui.ConfirmDialog(confirm: true);

        await WaitForMatchedPen(ui, Doprava, NotOnPen);
        await ui.WaitUntil(() => ui.ShowsText($"Smazáno z tužky: {Doprava}"), "deleted message");
        Assert.False(File.Exists(pen.PathOf("doprava_1001.bnl")));
        await ui.WaitUntil(() => !ui.PenFileNames().Contains("doprava_1001.bnl"), "row removed");
        var backup = Assert.Single(ui.Host.Backups.List());
        Assert.Equal(original, File.ReadAllBytes(ui.Host.Backups.PathOf(backup)));
        ui.Screenshot("deleted-with-undo");

        ui.Click(ui.ButtonWithText("Vrátit zpět"));

        await WaitForMatchedPen(ui, Doprava, OnPen);
        await ui.WaitUntil(() => ui.ShowsText($"Obnoveno do tužky: {Doprava}"), "restored message");
        Assert.Equal(original, File.ReadAllBytes(pen.PathOf("doprava_1001.bnl")));
    }

    [AvaloniaFact]
    public async Task UpdateFromCatalog_ReplacesOlderVersion()
    {
        await using var ui = await UiSession.StartAsync(nameof(UpdateFromCatalog_ReplacesOlderVersion));
        var pen = FirstPen(ui);
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, Zverolekar, OlderOnPen);

        var items = await ui.OpenContextMenuAsync(ui.CatalogRow(Zverolekar));
        Assert.Equal($"Aktualizovat v tužce {pen.DisplayName}", items[0].Header);
        ui.Click(items[0]);

        await WaitForMatchedPen(ui, Zverolekar, OnPen);
        await ui.WaitUntil(() => ui.ShowsText($"Aktualizováno v tužce: {Zverolekar}"), "updated message");
        Assert.False(File.Exists(pen.PathOf("Zverolekar.bnl")));
        Assert.Equal(SHA256.HashData(ui.Catalog.Content(Zverolekar)),
            SHA256.HashData(File.ReadAllBytes(pen.PathOf("zverolekar_2600.bnl"))));
        var backup = Assert.Single(ui.Host.Backups.List());
        Assert.Equal(("Zverolekar.bnl", BackupReason.Replaced), (backup.FileName, backup.Reason));
        await ui.WaitUntil(() => ui.PenFileNames().Contains("zverolekar_2600.bnl") &&
                                 !ui.PenFileNames().Contains("Zverolekar.bnl"), "pen list updated");
        Assert.True(ui.HasButton("Vrátit zpět"));
        ui.Screenshot("updated");
    }

    [AvaloniaFact]
    public async Task UpdateFromPenRow_ReplacesOlderVersion_UnknownFileHasNoUpdate()
    {
        await using var ui = await UiSession.StartAsync(nameof(UpdateFromPenRow_ReplacesOlderVersion_UnknownFileHasNoUpdate));
        var pen = FirstPen(ui);
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, Zverolekar, OlderOnPen);
        await ui.WaitUntil(() => UiSession.Badge(ui.PenRow("Zverolekar.bnl")) == "Starší verze", "pen row matched");

        var unknownItems = await ui.OpenContextMenuAsync(ui.PenRow("neznama.bnl"));
        Assert.DoesNotContain(unknownItems, i => i.IsVisible && (string?)i.Header == "Aktualizovat na aktuální verzi");
        ui.PressKey(Avalonia.Input.Key.Escape, Avalonia.Input.PhysicalKey.Escape);

        var items = await ui.OpenContextMenuAsync(ui.PenRow("Zverolekar.bnl"));
        var update = items.Single(i => (string?)i.Header == "Aktualizovat na aktuální verzi");
        Assert.True(update.IsVisible && update.IsEffectivelyEnabled);
        ui.Screenshot("row-menu");
        ui.Click(update);

        await WaitForMatchedPen(ui, Zverolekar, OnPen);
        Assert.False(File.Exists(pen.PathOf("Zverolekar.bnl")));
        Assert.True(File.Exists(pen.PathOf("zverolekar_2600.bnl")));
    }

    [AvaloniaFact]
    public async Task BackupsPanel_RestoresToAnotherPen_AndDeletesBackup()
    {
        await using var ui = await UiSession.StartAsync(nameof(BackupsPanel_RestoresToAnotherPen_AndDeletesBackup));
        var first = FirstPen(ui);
        var second = SecondPen(ui);
        await ui.ConnectAsync(first);
        await ui.ConnectAsync(second);
        await WaitForMatchedPen(ui, Doprava, OnPen);

        await DeleteFromPenAsync(ui, "doprava_1001.bnl");
        ui.ConfirmDialog(confirm: true);
        await WaitForMatchedPen(ui, Doprava, NotOnPen);

        await ui.SelectPenAsync(second);
        await WaitForMatchedPen(ui, VelkaKnihaHer, OnPen);

        var panel = await ui.OpenBackupsAsync();
        await ui.WaitUntil(() => ui.BackupRows().Count == 1, "one backup listed");
        Assert.True(ui.ShowsTextStartingWith("Smazáno · dnes "));
        Assert.True(ui.ShowsText("Knížky a zvuky, které se v tužce smazaly nebo nahradily. Po 30 dnech se zálohy samy smažou."));
        ui.Screenshot("backups");

        ui.Click(ui.ButtonWithText("Obnovit", panel));
        await WaitForMatchedPen(ui, Doprava, OnPen);
        Assert.True(File.Exists(second.PathOf("doprava_1001.bnl")));

        ui.Click(panel.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible && b.Classes.Contains("icon")));
        await ui.WaitUntil(() => ui.Dialog is not null, "delete backup confirmation");
        ui.ConfirmDialog(confirm: true);
        await ui.WaitUntil(() => ui.BackupRows().Count == 0, "backup removed");
        Assert.Empty(ui.Host.Backups.List());
        Assert.True(ui.ShowsTextStartingWith("Zatím žádné zálohy."));

        ui.PressKey(Avalonia.Input.Key.Escape, Avalonia.Input.PhysicalKey.Escape);
        await ui.WaitUntil(() => ui.BackupsPanel is null, "panel closed with Esc");
    }

    [AvaloniaFact]
    public async Task BackupsOlderThan30Days_AreRemoved()
    {
        var time = new ManualTime(DateTimeOffset.UtcNow);
        await using var ui = await UiSession.StartAsync(nameof(BackupsOlderThan30Days_AreRemoved), time: time);
        var pen = FirstPen(ui);
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, Doprava, OnPen);
        await ui.Host.Backups.CreateAsync(pen.Root, "neznama.bnl",
            new BackupInfo("neznama.bnl", "ALBI", BackupReason.Deleted), null, CancellationToken.None);

        time.Now += TimeSpan.FromDays(31);
        await ui.OpenBackupsAsync();

        await ui.WaitUntil(() => ui.ShowsTextStartingWith("Zatím žádné zálohy."), "expired backup removed");
        Assert.Empty(ui.Host.Backups.List());
    }

    [AvaloniaFact]
    public async Task English_DeleteTexts()
    {
        await using var ui = await UiSession.StartAsync(nameof(English_DeleteTexts), language: "en");
        await ui.ConnectAsync(FirstPen(ui));
        await WaitForMatchedPen(ui, Doprava, "On pen");

        var items = await ui.OpenContextMenuAsync(ui.PenRow("doprava_1001.bnl"));
        ui.Click(items.Single(i => (string?)i.Header == "Delete from pen…"));
        await ui.WaitUntil(() => ui.Dialog is not null, "confirmation shown");

        Assert.True(ui.ShowsText("Delete from the pen?"));
        Assert.True(ui.ShowsText("Delete") && ui.ShowsText("Cancel"));
        Assert.True(ui.HasButton("Backups"));
        ui.Screenshot("confirm-en");
    }
}
