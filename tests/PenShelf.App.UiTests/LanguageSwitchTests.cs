using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Platform;
using Avalonia.VisualTree;
using PenShelf.App.Localization;
using PenShelf.App.ViewModels;
using PenShelf.App.Views;
using PenShelf.Core.Settings;
using static PenShelf.App.UiTests.Fakes.TestCatalog;
using static PenShelf.App.UiTests.MainWindowTests;

namespace PenShelf.App.UiTests;

/// <summary>The language picker in the sidebar: switches the running app at once and remembers the choice.</summary>
public sealed class LanguageSwitchTests
{
    [AvaloniaFact]
    public async Task Picker_SwitchesTheWholeWindowAtOnce_AndRemembersTheChoice()
    {
        await using var ui = await UiSession.StartAsync(nameof(Picker_SwitchesTheWholeWindowAtOnce_AndRemembersTheChoice));
        await ui.ConnectAsync(FirstPen(ui));
        await WaitForMatchedPen(ui, Doprava, "V tužce");
        Assert.Same(Loc.Find("cs"), ui.LanguagePicker.SelectedItem);
        Assert.False(ui.Single<CatalogPanel>().GetVisualDescendants().OfType<HeaderPanel>().First().IsWrapped);
        ui.Screenshot("czech");

        await ui.SelectLanguageAsync("en-US");
        await ui.WaitUntil(() => ui.ShowsText("Library"), "English header");

        // Texts from XAML ...
        Assert.Equal("PenShelf – library for the Albi pen", ui.Window.Title);
        Assert.Contains(ui.Window.GetVisualDescendants().OfType<Button>(), b => b.Content as string == "Refresh");
        Assert.Equal("Search books", ui.SearchBox.PlaceholderText);
        // ... and the ones the view models compose: statuses, badges, labels and rows. The pen is not read again.
        var main = ui.Host.MainViewModel;
        Assert.StartsWith("Books: 4", main.Catalog.StatusText);
        Assert.StartsWith("Files: 3", main.Pen.StatusText);
        Assert.Contains(" free of ", main.Pen.CapacityText);
        Assert.Equal("On pen", ui.CatalogBadge(Doprava));
        Assert.Equal("Not on pen", ui.CatalogBadge(Atlas));
        Assert.Contains("On pen 1", ui.Chips<CatalogPanel>());
        Assert.Contains("Current 1", ui.Chips<PenPanel>());
        Assert.Equal("Current", ((PenFileViewModel)ui.PenRow("doprava_1001.bnl").DataContext!).StatusText);
        Assert.Contains("Upload to pen", ((BookItemViewModel)ui.CatalogRow(Atlas).DataContext!).UploadHeader);
        // At the usual size the header keeps one line in both languages; it wraps only when narrow or zoomed.
        Assert.False(ui.Single<CatalogPanel>().GetVisualDescendants().OfType<HeaderPanel>().First().IsWrapped);
        ui.Screenshot("english");

        Assert.Equal("en-US", new UserSettingsStore(ui.Paths).Load().Language);

        await ui.SelectLanguageAsync("cs-CZ");
        await ui.WaitUntil(() => ui.ShowsText("Knihovna"), "Czech header");
        Assert.Equal("V tužce", ui.CatalogBadge(Doprava));
        Assert.StartsWith("Knížek: 4", main.Catalog.StatusText);
        Assert.Equal("cs-CZ", new UserSettingsStore(ui.Paths).Load().Language);
    }

    [AvaloniaFact]
    public async Task Picker_SwitchesToPolish_AndRemembersTheChoice()
    {
        await using var ui = await UiSession.StartAsync(nameof(Picker_SwitchesToPolish_AndRemembersTheChoice));
        await ui.ConnectAsync(FirstPen(ui));
        await WaitForMatchedPen(ui, Doprava, "V tužce");

        await ui.SelectLanguageAsync("pl-PL");
        await ui.WaitUntil(() => ui.ShowsText("Biblioteka"), "Polish header");

        var main = ui.Host.MainViewModel;
        Assert.Equal("PenShelf – biblioteka dla pióra Albik", ui.Window.Title);
        Assert.StartsWith("Książki: 4", main.Catalog.StatusText);
        Assert.StartsWith("Pliki: 3", main.Pen.StatusText);
        Assert.Equal("W piórze", ui.CatalogBadge(Doprava));
        Assert.Equal("Brak w piórze", ui.CatalogBadge(Atlas));
        Assert.Contains("W piórze 1", ui.Chips<CatalogPanel>());
        Assert.Contains("Aktualny 1", ui.Chips<PenPanel>());
        Assert.False(ui.Single<CatalogPanel>().GetVisualDescendants().OfType<HeaderPanel>().First().IsWrapped);
        ui.Screenshot("polish");

        Assert.Equal("pl-PL", new UserSettingsStore(ui.Paths).Load().Language);
    }

    [AvaloniaFact]
    public async Task Switching_KeepsTheSearchAndTheTransferResult_WithItsUndo()
    {
        await using var ui = await UiSession.StartAsync(nameof(Switching_KeepsTheSearchAndTheTransferResult_WithItsUndo));
        await ui.ConnectAsync(FirstPen(ui));
        await WaitForMatchedPen(ui, Doprava, "V tužce");

        var file = (PenFileViewModel)ui.PenRow("neznama.bnl").DataContext!;
        file.DeleteCommand.Execute(null);
        await ui.WaitUntil(() => ui.Dialog is not null, "confirmation shown");
        ui.ConfirmDialog(confirm: true);
        var transfers = ui.Host.MainViewModel.Transfers;
        await ui.WaitUntil(() => transfers.HasMessage, "result shown");
        ui.Click(ui.SearchBox);
        ui.Type("zvero");
        await ui.WaitUntil(() => ui.CatalogRows().Count == 1, "search applied");

        await ui.SelectLanguageAsync("en-US");

        Assert.StartsWith("Deleted from the pen: ", transfers.Message);
        Assert.True(transfers.CanUndo);
        Assert.Equal("zvero", ui.SearchBox.Text);
        Assert.Single(ui.CatalogRows());
        Assert.StartsWith("Showing 1 of 4", ui.Host.MainViewModel.Catalog.StatusText);
    }

    /// <summary>The menu bar of a Mac can switch it while a panel is open.</summary>
    [AvaloniaFact]
    public async Task Switching_ReachesTheOpenPanel_AndTheNoticeOfTheLibrary()
    {
        await using var ui = await UiSession.StartAsync(nameof(Switching_ReachesTheOpenPanel_AndTheNoticeOfTheLibrary));
        await ui.ConnectAsync(FirstPen(ui));
        await WaitForMatchedPen(ui, Zverolekar, "Starší v tužce");
        Assert.True(ui.ShowsText("Novější verze knížek: 1"));
        var main = ui.Host.MainViewModel;
        async Task CheckAsync(Action open, string[] czech, string[] english)
        {
            main.Language.Selected = Loc.Find("cs")!;
            open();
            await ui.WaitUntil(() => czech.All(ui.ShowsTextStartingWith), $"shows {czech[0]}");
            main.Language.Selected = Loc.Find("en")!;
            await ui.WaitUntil(() => english.All(ui.ShowsTextStartingWith), $"shows {english[0]}");
            Assert.DoesNotContain(czech, ui.ShowsTextStartingWith);
            main.Overlay.ClosePanel();
            await ui.SettleAsync();
        }

        await CheckAsync(() => { }, ["Novější verze knížek: 1"], ["Books with a newer version: 1"]);
        await CheckAsync(() => main.AboutCommand.Execute(null), ["Verze "], ["Version "]);
        await CheckAsync(() =>
        {
            ui.Host.ShowProblemReport(ProblemReportKind.UserReport);
            ((ProblemReportViewModel)main.Overlay.Panel!).CopyCommand.Execute(null);
        }, ["Nahlásit problém", "Report je ve schránce."], ["Report a problem", "The report is on the clipboard."]);

        ui.Host.MainViewModel.Page = AppPage.Sounds;
        ui.Microphone.IsPluggedIn = false;
        await CheckAsync(() =>
        {
            ui.Host.Sounds!.AddCommand.Execute(null);
            ((SoundRecorderViewModel)main.Overlay.Panel!).ToggleCommand.Execute(null);
        }, ["Nový zvuk", "Nahrávání se nepodařilo spustit."], ["New sound", "Recording could not be started."]);
        await CheckAsync(() => ui.Host.Sounds!.Add(["/nowhere/a.m4a", "/nowhere/b.m4a"]), ["Nový zvuk 1 z 2", "Tenhle soubor neumím přečíst."], ["New sound 1 of 2", "This file cannot be read."]);
    }

    [AvaloniaFact]
    public async Task Picker_WorksFromTheKeyboard_AndHasAName()
    {
        await using var ui = await UiSession.StartAsync(nameof(Picker_WorksFromTheKeyboard_AndHasAName));
        var picker = ui.LanguagePicker;
        Assert.Equal("Jazyk aplikace", AutomationProperties.GetName(picker));

        // Shift+Tab from the search box: "?" and then the picker.
        ui.Click(ui.SearchBox);
        for (var i = 0; i < 5 && !ReferenceEquals(ui.Focused, picker); i++)
            ui.PressKey(Key.Tab, PhysicalKey.Tab, RawInputModifiers.Shift);
        Assert.Same(picker, ui.Focused);

        ui.PressKey(Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.Alt);
        await ui.WaitUntil(() => picker.IsDropDownOpen, "picker open");
        ui.PressKey(Key.Down, PhysicalKey.ArrowDown);
        ui.PressKey(Key.Enter, PhysicalKey.Enter);

        await ui.WaitUntil(() => Loc.Current.CultureName == "en-US", "English chosen");
        Assert.Equal("App language", AutomationProperties.GetName(picker));
        Assert.Same(picker, ui.Focused);
    }

    [AvaloniaFact]
    public async Task EveryLanguage_ShowsItsFlagAndItsOwnName()
    {
        await using var ui = await UiSession.StartAsync(nameof(EveryLanguage_ShowsItsFlagAndItsOwnName));
        var picker = ui.LanguagePicker;
        ui.Click(picker);
        await ui.WaitUntil(() => picker.IsDropDownOpen, "picker open");
        ui.Screenshot("open");

        var items = ui.Visible<ComboBoxItem>().Where(i => i.DataContext is UiLanguage).ToList();
        Assert.Equal(Loc.Languages.Count, items.Count);
        foreach (var item in items)
        {
            var language = (UiLanguage)item.DataContext!;
            Assert.True(AssetLoader.Exists(language.FlagUri), $"Missing flag {language.FlagUri}");
            Assert.NotNull(item.GetVisualDescendants().OfType<Image>().Single().Source);
            Assert.Contains(item.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == language.NativeName);
            // The narrator reads the language's name, not the decorative flag.
            Assert.Equal(language.NativeName, AutomationProperties.GetName(item));
        }
    }
}
