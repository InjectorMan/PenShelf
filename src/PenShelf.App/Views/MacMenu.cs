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
public static class MacMenu
{
    public static void Install(Application app, MainWindow window, MainWindowViewModel vm)
    {
        // Headers are set again after a language change; the items themselves stay.
        var texts = new List<(NativeMenuItem Item, Func<string> Text)>();

        NativeMenuItem Item(Func<string> text, ICommand? command = null, KeyGesture? gesture = null, NativeMenu? menu = null)
        {
            var item = new NativeMenuItem(text()) { Command = command, Gesture = gesture, Menu = menu };
            texts.Add((item, text));
            return item;
        }

        // Every shortcut here has ⌘: a key alone, such as the space bar, would be taken away from the text boxes.
        NativeMenuItem Entry(string key, ICommand command, Key? shortcut = null, KeyModifiers also = KeyModifiers.None) =>
            Item(() => Loc.Get(key), command, shortcut is { } k ? new KeyGesture(k, KeyModifiers.Meta | also) : null);

        NativeMenuItem Group(string key, params NativeMenuItemBase[] items)
        {
            var menu = new NativeMenu();
            foreach (var item in items) menu.Add(item);
            return Item(() => Loc.Get(key), menu: menu);
        }

        var languages = vm.Language.Languages.Select(language =>
        {
            var item = new NativeMenuItem(language.NativeName)
            {
                ToggleType = MenuItemToggleType.Radio,
                IsChecked = language == vm.Language.Selected,
            };
            item.Click += (_, _) => vm.Language.Selected = language;
            return (Language: language, Item: item);
        }).ToList();

        NativeMenu.SetMenu(app, new NativeMenu { Entry("AboutTitle", vm.AboutCommand) });
        NativeMenu.SetMenu(window, new NativeMenu
        {
            Group("MenuFile",
                Entry("SoundNew", vm.NewSoundCommand, Key.N),
                Entry("MenuSoundFromFile", vm.SoundFromFileCommand, Key.O),
                new NativeMenuItemSeparator(),
                Entry("MenuPlay", vm.PlaySoundCommand)),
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
            Group("MenuLanguage", [.. languages.Select(l => l.Item)]),
        });

        Loc.LanguageChanged += (_, _) =>
        {
            foreach (var (item, text) in texts) item.Header = text();
            foreach (var (language, item) in languages) item.IsChecked = language == Loc.Current;
        };
    }
}
