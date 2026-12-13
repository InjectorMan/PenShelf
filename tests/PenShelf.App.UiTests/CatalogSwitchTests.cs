using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Platform;
using Avalonia.VisualTree;
using PenShelf.App.Localization;
using PenShelf.App.ViewModels;
using PenShelf.App.Views;
using PenShelf.Core.Catalog;
using PenShelf.Core.Settings;
using static PenShelf.App.UiTests.Fakes.TestCatalog;
using static PenShelf.App.UiTests.MainWindowTests;

namespace PenShelf.App.UiTests;

/// <summary>The catalog picker next to the language: shows another catalog at once and remembers it.</summary>
public sealed class CatalogSwitchTests
{
    private static readonly string[] PolishTitles = [Gry, Zwierzeta, Zolw];

    [AvaloniaFact]
    public async Task Picker_ShowsTheOtherCatalog_AndLeavesTheLanguageAlone()
    {
        await using var ui = await UiSession.StartAsync(nameof(Picker_ShowsTheOtherCatalog_AndLeavesTheLanguageAlone));
        ui.Screenshot("czech");
        // The catalog is at the left edge, in line with the search box of its list; the language at the right one.
        Assert.Equal(Left(ui, ui.SearchBox), Left(ui, ui.CatalogPicker));
        Assert.Equal(ui.Window.ClientSize.Width - 16, Left(ui, ui.LanguagePicker) + ui.LanguagePicker.Bounds.Width, 1.0);

        await ui.SelectCatalogAsync("pl");
        await ui.WaitUntil(() => ui.CatalogRows().Count == 3, "Polish books");

        Assert.Equal(PolishTitles, ui.CatalogTitles());
        Assert.StartsWith("Knížek: 3", ui.Host.Catalog.StatusText);
        Assert.Equal("cs-CZ", Loc.Current.CultureName);
        Assert.Equal(new UserSettings(Language: null, Catalog: "pl"), new UserSettingsStore(ui.Paths).Load());
        ui.Screenshot("polish");

        // The other way round: the language changes, the catalog stays and only its name is translated.
        await ui.SelectLanguageAsync("en-US");
        await ui.WaitUntil(() => ui.ShowsText("Polish books"), "translated catalog name");
        Assert.Equal(PolishTitles, ui.CatalogTitles());
        Assert.Equal(new UserSettings("en-US", "pl"), new UserSettingsStore(ui.Paths).Load());
        ui.Screenshot("polish-in-english");
    }

    [AvaloniaFact]
    public async Task Choice_SurvivesARestart_AlsoOffline()
    {
        await using var first = await UiSession.StartAsync(nameof(Choice_SurvivesARestart_AlsoOffline));
        await first.SelectCatalogAsync("pl");
        await first.WaitUntil(() => first.CatalogRows().Count == 3 && !first.Host.Catalog.IsBusy, "Polish books");

        await using var ui = await first.RestartAsync(configure: s =>
        {
            s.Unreachable[Url] = true;
            s.Unreachable[PolishUrl] = true;
        });

        Assert.Equal(PolishTitles, ui.CatalogTitles());
        Assert.Equal("pl", ((CatalogOption)ui.CatalogPicker.SelectedItem!).Source.Id);
        Assert.Contains("offline", ui.Host.Catalog.StatusText);

        // Each catalog has its own saved copy.
        await ui.SelectCatalogAsync("cz");
        await ui.WaitUntil(() => ui.CatalogRows().Count == 4, "Czech books");
        Assert.Contains(Doprava, ui.CatalogTitles());
    }

    [AvaloniaFact]
    public async Task PenFiles_AreRecognizedWhicheverCatalogIsShown()
    {
        await using var ui = await UiSession.StartAsync(nameof(PenFiles_AreRecognizedWhicheverCatalogIsShown));
        var pen = ui.NewPen("pen")
            .WithFile("doprava_1001.bnl", ui.Catalog.Content(Doprava))
            .WithFile("zverolekar_2600.bnl", Bytes("old zverolekar", 6_500))
            .WithFile("velka_kniha_her_3000.bnl", ui.Catalog.Content(VelkaKnihaHer));
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, Doprava, "V tužce");

        await ui.SelectCatalogAsync("pl");
        await WaitForMatchedPen(ui, Gry, "V tužce"); // the same file as the Czech book
        ui.Screenshot("czech-pen-polish-catalog");

        // The same id as the Czech Doprava, but another book.
        Assert.Equal(NotOnPen, ui.CatalogBadge(Zolw));
        // The same number as the Czech Zvěrolékař, but the file name says it is the Czech one.
        Assert.Equal(NotOnPen, ui.CatalogBadge(Zwierzeta));
        Assert.Equal(Doprava, PenFile(ui, "doprava_1001.bnl").Title);
        var older = PenFile(ui, "zverolekar_2600.bnl");
        Assert.Equal("Starší verze", older.StatusText);
        Assert.Equal(Zverolekar, older.OlderBook!.Title);

        // Uploading from the shown catalog, and updating a book of the other one.
        ((BookItemViewModel)ui.CatalogRow(Zolw).DataContext!).UploadCommand.Execute(null);
        await WaitForMatchedPen(ui, Zolw, "V tužce");
        Assert.Equal(ui.PolishCatalog.Content(Zolw), File.ReadAllBytes(pen.PathOf("zolw_4001.bnl")));

        await ui.WaitUntil(() => PenFile(ui, "zverolekar_2600.bnl").UpdateCommand.CanExecute(null), "update offered");
        PenFile(ui, "zverolekar_2600.bnl").UpdateCommand.Execute(null);
        await ui.WaitUntil(() => PenFile(ui, "zverolekar_2600.bnl").StatusText == "Aktuální", "updated");
        Assert.Equal(ui.Catalog.Content(Zverolekar), File.ReadAllBytes(pen.PathOf("zverolekar_2600.bnl")));
    }

    [AvaloniaFact]
    public async Task LateAnswerOfTheCatalogShownBefore_DoesNotReplaceTheNewOne()
    {
        await using var ui = await UiSession.StartAsync(nameof(LateAnswerOfTheCatalogShownBefore_DoesNotReplaceTheNewOne));
        var answer = new TaskCompletionSource();
        ui.Server.Delayed[Url] = answer.Task;
        ui.Host.Catalog.RefreshCommand.Execute(null);
        Assert.True(ui.Host.Catalog.IsBusy);

        await ui.SelectCatalogAsync("pl");
        await ui.WaitUntil(() => ui.CatalogRows().Count == 3 && !ui.Host.Catalog.IsBusy, "Polish books");
        Assert.True(ui.Host.Catalog.RefreshCommand.CanExecute(null));

        answer.SetResult();
        await ui.Host.Catalog.RefreshCommand.ExecutionTask!;
        await ui.WaitUntil(() => !ui.Host.Catalog.IsBusy, "refresh finished");
        Assert.Equal(PolishTitles, ui.CatalogTitles());
    }

    [AvaloniaFact]
    public async Task CatalogThatCannotBeLoaded_ShowsTheError_AndRefreshLoadsItLater()
    {
        await using var first = await UiSession.StartAsync(nameof(CatalogThatCannotBeLoaded_ShowsTheError_AndRefreshLoadsItLater));
        await first.WaitUntil(() => File.Exists(first.Paths.CatalogFile("pl")) && first.Host.Catalog.LoadedCatalogs.Count == 2,
            "both catalogs saved");
        File.Delete(first.Paths.CatalogFile("pl"));
        await using var ui = await first.RestartAsync(configure: s => s.Unreachable[PolishUrl] = true);
        await ui.ConnectAsync(FirstPen(ui));
        await WaitForMatchedPen(ui, Doprava, "V tužce");

        await ui.SelectCatalogAsync("pl");
        await ui.WaitUntil(() => ui.ShowsText(Loc.Get("ErrorNoCatalog")), "error shown");
        Assert.Empty(ui.CatalogRows());
        Assert.Equal("", ui.Host.Catalog.StatusText);
        // The pen is still recognized by the catalog that is there.
        await ui.WaitUntil(() => PenFile(ui, "doprava_1001.bnl").StatusText == "Aktuální", "pen matched");
        ui.Screenshot("error");

        ui.Server.Unreachable.Clear();
        ui.PressKey(Key.F5, PhysicalKey.F5);
        await WaitForMatchedPen(ui, Zolw, NotOnPen);
        Assert.Null(ui.Host.Catalog.ErrorText);
    }

    [AvaloniaFact]
    public async Task Search_SurvivesTheSwitch_AndIgnoresPolishDiacritics()
    {
        await using var ui = await UiSession.StartAsync(nameof(Search_SurvivesTheSwitch_AndIgnoresPolishDiacritics));
        ui.Click(ui.SearchBox);
        ui.Type("zolw");
        await ui.WaitUntil(() => ui.CatalogRows().Count == 0, "nothing in the Czech catalog");

        await ui.SelectCatalogAsync("pl");
        await ui.WaitUntil(() => ui.CatalogRows().Count == 1, "found in the Polish catalog");
        Assert.Equal([Zolw], ui.CatalogTitles());
        Assert.Equal("zolw", ui.SearchBox.Text);
    }

    [AvaloniaFact]
    public async Task Picker_WorksFromTheKeyboard_AndHasANameAndFlags()
    {
        await using var ui = await UiSession.StartAsync(nameof(Picker_WorksFromTheKeyboard_AndHasANameAndFlags));
        var picker = ui.CatalogPicker;
        Assert.Equal("Katalog knížek k zobrazení", AutomationProperties.GetName(picker));

        // Shift+Tab from the search box: "?", the language and then the catalog.
        ui.Click(ui.SearchBox);
        for (var i = 0; i < 6 && !ReferenceEquals(ui.Focused, picker); i++)
            ui.PressKey(Key.Tab, PhysicalKey.Tab, RawInputModifiers.Shift);
        Assert.Same(picker, ui.Focused);

        ui.PressKey(Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.Alt);
        await ui.WaitUntil(() => picker.IsDropDownOpen, "picker open");
        ui.Screenshot("open");
        var items = ui.Visible<ComboBoxItem>().Where(i => i.DataContext is CatalogOption).ToList();
        Assert.Equal(["České knížky", "Polské knížky"], items.Select(AutomationProperties.GetName));
        Assert.All(items, i => Assert.NotNull(i.GetVisualDescendants().OfType<Image>().Single().Source));

        ui.PressKey(Key.Down, PhysicalKey.ArrowDown);
        ui.PressKey(Key.Enter, PhysicalKey.Enter);
        await ui.WaitUntil(() => ui.CatalogRows().Count == 3, "Polish books");
        Assert.Same(picker, ui.Focused);
    }

    [AvaloniaFact]
    public async Task EveryPublishedCatalog_HasANameAndAFlag()
    {
        await using var ui = await UiSession.StartAsync(nameof(EveryPublishedCatalog_HasANameAndAFlag));
        foreach (var option in CatalogSource.Published.Select(s => new CatalogOption(s)))
        {
            Assert.NotEqual(option.Source.Id, option.Name);
            Assert.DoesNotContain("[", option.Name);
            Assert.True(AssetLoader.Exists(option.FlagUri!), $"Missing flag {option.FlagUri}");
        }
    }

    private static double Left(UiSession ui, Control control) => control.TranslatePoint(default, ui.Window)!.Value.X;

    private static PenFileViewModel PenFile(UiSession ui, string name) =>
        (PenFileViewModel)ui.PenRow(name).DataContext!;
}
