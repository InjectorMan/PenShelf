using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using PenShelf.App.Localization;
using PenShelf.App.ViewModels;

namespace PenShelf.App.Views;

/// <summary>
/// The menu bar at the top of the Mac screen, with the usual ⌘ shortcuts. It holds what is rarely needed (language,
/// backups, about), so the window can do without it; elsewhere the window shows those controls itself.
/// </summary>
/// <remarks>
/// Avalonia keeps the menus it has got first, a menu set later never gets to the screen. So both of them are only changed
/// in place.
/// </remarks>
public static class MacMenu
{
    /// <summary>What Avalonia puts into the menu of the app, always in English.</summary>
    private static readonly Dictionary<string, string> KeysOfSystemItems = new()
    {
        ["Services"] = "MenuServices",
        ["Hide PenShelf"] = "MenuHide",
        ["Hide Others"] = "MenuHideOthers",
        ["Show All"] = "MenuShowAll",
        ["Quit"] = "MenuQuit",
    };

    public static void Install(Application app, MainWindow window, MainWindowViewModel vm)
    {
        var appItems = FillAppMenu(app, vm);
        var bar = new NativeMenu();
        NativeMenu.SetMenu(window, bar);
        Refresh();
        Loc.LanguageChanged += (_, _) => Refresh();

        void Refresh()
        {
            foreach (var (item, key) in appItems) item.Header = Loc.Get(key);
            // New groups instead of new names: the bar would keep showing the old ones.
            bar.Items.Clear();
            foreach (var group in Groups(window, vm)) bar.Add(group);
        }
    }

    /// <summary>
    /// The menu named after the app. It exists before any window does: "About Avalonia" in it gives way to our own item, and
    /// the others only get their names in the language of the app.
    /// </summary>
    private static List<(NativeMenuItem Item, string Key)> FillAppMenu(Application app, MainWindowViewModel vm)
    {
        var menu = NativeMenu.GetMenu(app);
        if (menu is null) NativeMenu.SetMenu(app, menu = new NativeMenu());

        var texts = menu.Items.OfType<NativeMenuItem>()
            .Where(i => KeysOfSystemItems.ContainsKey(i.Header ?? "")).Select(i => (i, KeysOfSystemItems[i.Header!])).ToList();
        foreach (var (item, key) in texts)
            if (key == "MenuHideOthers") item.Gesture = new KeyGesture(Key.H, KeyModifiers.Meta | KeyModifiers.Alt); // not ⌥⌘Q

        var about = Entry("AboutTitle", vm.AboutCommand);
        if (menu.Items is [NativeMenuItem { Header: "About Avalonia" }, ..]) menu.Items[0] = about;
        else menu.Items.Insert(0, about);
        return [(about, "AboutTitle"), .. texts];
    }

    private static NativeMenuItem[] Groups(MainWindow window, MainWindowViewModel vm) =>
    [
        Group("MenuFile",
            Entry("SoundNew", vm.NewSoundCommand, Key.N),
            Entry("MenuSoundFromFile", vm.SoundFromFileCommand, Key.O),
            new NativeMenuItemSeparator(),
            Entry("MenuPlay", vm.PlaySoundCommand),
            new NativeMenuItemSeparator(),
            Entry("MenuClose", window.CloseTopCommand, Key.W)),
        Group("MenuEdit",
            Entry("UndoButton", window.UndoCommand, Key.Z),
            new NativeMenuItemSeparator(),
            Entry("MenuFind", window.FindCommand, Key.F)),
        Group("MenuView",
            Entry("CatalogHeader", vm.ShowLibraryCommand, Key.D1),
            Entry("PenPanelTitle", vm.ShowPenCommand, Key.D2),
            Entry("SoundsTitle", vm.ShowSoundsCommand, Key.D3),
            new NativeMenuItemSeparator(),
            Entry("RefreshButton", vm.RefreshOrRestoreCommand, Key.R),
            new NativeMenuItemSeparator(),
            Entry("MenuZoomIn", vm.ZoomInCommand, Key.OemPlus),
            Entry("MenuZoomOut", vm.ZoomOutCommand, Key.OemMinus),
            Entry("MenuZoomReset", vm.ZoomResetCommand, Key.D0)),
        Group("MenuPen",
            Entry("UpdateAllButton", vm.Catalog.UpdateAllCommand, Key.U, KeyModifiers.Shift),
            Entry("MenuCancelTransfer", vm.Transfers.CancelCurrentCommand, Key.OemPeriod),
            new NativeMenuItemSeparator(),
            Entry("BackupsButton", vm.Pen.ShowBackupsCommand, Key.B),
            new NativeMenuItemSeparator(),
            Entry("EjectButton", vm.Pen.EjectCommand, Key.E)),
        Group("MenuLanguage", [.. vm.Language.Languages.Select(l => LanguageItem(l, vm.Language))]),
        Group("MenuWindow",
            Entry("MenuMinimize", window.MinimizeCommand, Key.M)),
    ];

    private static NativeMenuItem Group(string key, params NativeMenuItemBase[] items)
    {
        var menu = new NativeMenu();
        foreach (var item in items) menu.Add(item);
        return new NativeMenuItem(Loc.Get(key)) { Menu = menu };
    }

    // Every shortcut here has ⌘: a key alone, such as the space bar, would be taken away from the text boxes.
    private static NativeMenuItem Entry(string key, ICommand command, Key? shortcut = null, KeyModifiers also = KeyModifiers.None) =>
        new(Loc.Get(key)) { Command = command, Gesture = shortcut is { } k ? new KeyGesture(k, KeyModifiers.Meta | also) : null };

    private static NativeMenuItem LanguageItem(UiLanguage language, LanguageViewModel languages)
    {
        var item = new NativeMenuItem(language.NativeName) { ToggleType = MenuItemToggleType.Radio, IsChecked = language == Loc.Current };
        item.Click += (_, _) => languages.Selected = language;
        return item;
    }
}
