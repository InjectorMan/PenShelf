using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using PenShelf.App.ViewModels;
using PenShelf.App.Views;
using static PenShelf.App.UiTests.Fakes.TestCatalog;
using static PenShelf.App.UiTests.MainWindowTests;

namespace PenShelf.App.UiTests;

/// <summary>
/// The whole main scenario with the keyboard alone (WCAG 2.1.1, 2.1.2): find a book, upload it, delete it from
/// the pen, restore it from the backups. Only key presses after the start; no clicks and no focus set by code.
/// </summary>
public sealed class KeyboardOnlyTests
{
    private const string Uploaded = "velka_kniha_her_3000.bnl";

    [AvaloniaFact]
    public async Task UploadDeleteAndRestore_WithTheKeyboardAlone()
    {
        await using var ui = await UiSession.StartAsync(nameof(UploadDeleteAndRestore_WithTheKeyboardAlone));
        var pen = FirstPen(ui);
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, VelkaKnihaHer, "Není v tužce");

        // Find the book: Tab to the catalog search, type, Tab on into the list.
        TabUntil(ui, () => ReferenceEquals(ui.Focused, ui.SearchBox), "catalog search");
        ui.Type("velká");
        await ui.WaitUntil(() => ui.CatalogRows().Count == 1, "search applied");
        TabUntil(ui, () => ui.Focused is ListBoxItem { DataContext: BookItemViewModel }, "catalog row");
        Assert.Same(ui.CatalogRow(VelkaKnihaHer), ui.Focused);

        // Upload it.
        ui.PressKey(Key.U, PhysicalKey.U, RawInputModifiers.Control);
        await WaitForMatchedPen(ui, VelkaKnihaHer, "V tužce");
        Assert.True(File.Exists(pen.PathOf(Uploaded)));

        // Delete it from the pen: the pen page in the sidebar, Tab to its list, arrows to the file, Delete, confirm.
        OpenPage(ui, "PenNav");
        TabUntil(ui, () => ui.Focused is ListBoxItem { DataContext: PenFileViewModel }, "pen row");
        ArrowUntil(ui, () => ui.Focused is ListBoxItem { DataContext: PenFileViewModel f } && f.File.Name == Uploaded,
            Uploaded);
        ui.PressKey(Key.Delete, PhysicalKey.Delete);
        await ui.WaitUntil(() => ui.Focused is Button { Name: "CancelButton" }, "confirmation with focus on Cancel");
        ui.PressKey(Key.Tab, PhysicalKey.Tab, RawInputModifiers.Shift);
        ui.PressKey(Key.Enter, PhysicalKey.Enter);
        await ui.WaitUntil(() => !File.Exists(pen.PathOf(Uploaded)), "file deleted");
        await ui.WaitUntil(() => ui.Focused?.FindAncestorOfType<PenPanel>() is not null, "focus back in the pen list");

        // Restore it from the backups.
        ui.PressKey(Key.B, PhysicalKey.B, RawInputModifiers.Control);
        await ui.WaitUntil(() => ui.BackupRows().Count == 1, "backup listed");
        TabUntil(ui, () => ui.Focused is ListBoxItem { DataContext: BackupItemViewModel }, "backup row");
        ui.PressKey(Key.R, PhysicalKey.R, RawInputModifiers.Control);
        await ui.WaitUntil(() => File.Exists(pen.PathOf(Uploaded)), "file restored");

        // Esc leaves the backups and the keyboard is back in the main window.
        ui.PressKey(Key.Escape, PhysicalKey.Escape);
        await ui.WaitUntil(() => ui.BackupsPanel is null, "backups closed");
        await ui.WaitUntil(() => ui.Focused?.FindAncestorOfType<PenPanel>() is not null, "focus back in the pen panel");
        await WaitForMatchedPen(ui, VelkaKnihaHer, "V tužce");
    }

    [AvaloniaFact]
    public async Task Tab_VisitsEveryPartOfTheWindow_AndComesBackAround()
    {
        await using var ui = await UiSession.StartAsync(nameof(Tab_VisitsEveryPartOfTheWindow_AndComesBackAround));
        await ui.ConnectAsync(FirstPen(ui));
        await WaitForMatchedPen(ui, Doprava, "V tužce");

        // No trap (2.1.2): Tab passes the sidebar and the page and returns to where it started.
        var library = TabAround(ui, ui.SearchBox);
        Assert.Contains(library, c => c is ListBoxItem { DataContext: BookItemViewModel });
        Assert.Contains(library, c => c is RadioButton { Name: "LibraryNav" });
        Assert.Contains(library, c => c is RadioButton { Name: "PenNav" });

        OpenPage(ui, "PenNav");
        var pen = TabAround(ui, ui.PenSearchBox);
        Assert.Contains(pen, c => c is Button { Name: "BackupsButton" });
        Assert.Contains(pen, c => c is ListBoxItem { DataContext: PenFileViewModel });
    }

    /// <summary>Presses Tab from the given control until it comes back; returns everything on the way.</summary>
    private static List<Control> TabAround(UiSession ui, Control start)
    {
        TabUntil(ui, () => ReferenceEquals(ui.Focused, start), "start");
        var visited = new List<Control>();
        do
        {
            ui.PressKey(Key.Tab, PhysicalKey.Tab);
            Assert.NotNull(ui.Focused);
            visited.Add(ui.Focused!);
            Assert.True(visited.Count < 60, "Tab came back to the start");
        }
        while (!ReferenceEquals(ui.Focused, start));
        return visited;
    }

    private static void OpenPage(UiSession ui, string navItem)
    {
        TabUntil(ui, () => ui.Focused?.Name == navItem, navItem);
        ui.PressKey(Key.Space, PhysicalKey.Space);
    }

    private static void TabUntil(UiSession ui, Func<bool> reached, string what) =>
        PressUntil(ui, Key.Tab, PhysicalKey.Tab, reached, what);

    private static void ArrowUntil(UiSession ui, Func<bool> reached, string what) =>
        PressUntil(ui, Key.Down, PhysicalKey.ArrowDown, reached, what);

    private static void PressUntil(UiSession ui, Key key, PhysicalKey physical, Func<bool> reached, string what)
    {
        for (var i = 0; i < 40 && !reached(); i++) ui.PressKey(key, physical);
        Assert.True(reached(), $"{key} did not reach the {what}; focus is on {ui.Focused}");
    }
}
