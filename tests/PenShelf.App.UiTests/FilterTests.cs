using Avalonia.Headless.XUnit;
using PenShelf.App.Views;
using static PenShelf.App.UiTests.Fakes.TestCatalog;
using static PenShelf.App.UiTests.MainWindowTests;

namespace PenShelf.App.UiTests;

/// <summary>Click tests of the label filters in both panels and of the search in the pen panel.</summary>
public sealed class FilterTests
{
    [AvaloniaFact]
    public async Task Catalog_WithoutPen_HasNoLabels()
    {
        await using var ui = await UiSession.StartAsync(nameof(Catalog_WithoutPen_HasNoLabels));

        Assert.Empty(ui.Chips<CatalogPanel>());
    }

    [AvaloniaFact]
    public async Task Catalog_LabelsShowCounts_AndFilterTogetherWithSearch()
    {
        await using var ui = await UiSession.StartAsync(nameof(Catalog_LabelsShowCounts_AndFilterTogetherWithSearch));
        await ui.ConnectAsync(FirstPen(ui));
        await WaitForMatchedPen(ui, Doprava, "V tužce");

        Assert.Equal(["Není v tužce 2", "Starší v tužce 1", "V tužce 1"], ui.Chips<CatalogPanel>());

        ui.ClickChip<CatalogPanel>("Není v tužce");
        await ui.WaitUntil(() => ui.CatalogRows().Count == 2, "only books missing from the pen");
        Assert.Equal([Atlas, VelkaKnihaHer], ui.CatalogTitles());
        Assert.Contains("✓ Není v tužce 2", ui.Chips<CatalogPanel>());
        ui.Screenshot("not-on-pen");

        ui.ClickChip<CatalogPanel>("V tužce");
        await ui.WaitUntil(() => ui.CatalogRows().Count == 3, "missing and current books");
        Assert.Equal([Atlas, Doprava, VelkaKnihaHer], ui.CatalogTitles());

        ui.ReplaceText(ui.SearchBox, "atlas");
        await ui.WaitUntil(() => ui.CatalogRows().Count == 1, "search applied on top of the labels");
        Assert.Equal([Atlas], ui.CatalogTitles());
        // Counts follow the search; the selected but now empty label stays visible so it can be turned off.
        Assert.Equal(["✓ Není v tužce 1", "✓ V tužce 0"], ui.Chips<CatalogPanel>());
    }

    [AvaloniaFact]
    public async Task Catalog_LabelFilter_IsSuspendedWhilePenIsDisconnected()
    {
        await using var ui = await UiSession.StartAsync(nameof(Catalog_LabelFilter_IsSuspendedWhilePenIsDisconnected));
        var pen = FirstPen(ui);
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, Doprava, "V tužce");
        ui.ClickChip<CatalogPanel>("Není v tužce");
        await ui.WaitUntil(() => ui.CatalogRows().Count == 2, "filtered");

        await ui.DisconnectAsync(pen);
        await ui.WaitUntil(() => ui.CatalogRows().Count == 4, "all books without a pen");
        Assert.Empty(ui.Chips<CatalogPanel>());

        await ui.ConnectAsync(pen);
        await ui.WaitUntil(() => ui.CatalogRows().Count == 2, "the remembered filter applies again");
        Assert.Equal([Atlas, VelkaKnihaHer], ui.CatalogTitles());
    }

    [AvaloniaFact]
    public async Task Catalog_LabelFilter_FollowsTheSelectedPen()
    {
        await using var ui = await UiSession.StartAsync(nameof(Catalog_LabelFilter_FollowsTheSelectedPen));
        var second = SecondPen(ui);
        await ui.ConnectAsync(FirstPen(ui));
        await ui.ConnectAsync(second);
        await WaitForMatchedPen(ui, Doprava, "V tužce");
        ui.ClickChip<CatalogPanel>("V tužce");
        await ui.WaitUntil(() => ui.CatalogRows().Count == 1, "books on the first pen");
        Assert.Equal([Doprava], ui.CatalogTitles());

        await ui.SelectPenAsync(second);

        await ui.WaitUntil(() => ui.CatalogTitles().SequenceEqual([VelkaKnihaHer]), "books on the second pen");
        ui.Screenshot("second-pen-on-pen");
    }

    [AvaloniaFact]
    public async Task Catalog_UploadedBook_LeavesTheNotOnPenFilter()
    {
        await using var ui = await UiSession.StartAsync(nameof(Catalog_UploadedBook_LeavesTheNotOnPenFilter));
        await ui.ConnectAsync(FirstPen(ui));
        await WaitForMatchedPen(ui, Doprava, "V tužce");
        ui.ClickChip<CatalogPanel>("Není v tužce");
        await ui.WaitUntil(() => ui.CatalogRows().Count == 2, "filtered");
        await ui.SettleAsync();

        var items = await ui.OpenContextMenuAsync(ui.CatalogRow(VelkaKnihaHer));
        ui.Click(items[0]);

        await ui.WaitUntil(() => ui.CatalogTitles().SequenceEqual([Atlas]), "uploaded book left the filter");
        await ui.WaitUntil(() => ui.Chips<CatalogPanel>().Contains("V tužce 2"), "counts updated");
    }

    [AvaloniaFact]
    public async Task Pen_SearchFindsFilesByNameAndTitle()
    {
        await using var ui = await UiSession.StartAsync(nameof(Pen_SearchFindsFilesByNameAndTitle));
        await ui.ConnectAsync(FirstPen(ui));
        await WaitForMatchedPen(ui, Doprava, "V tužce");
        await ui.WaitUntil(() => ui.PenRows().Count == 3, "pen files listed");

        ui.ReplaceText(ui.PenSearchBox, "zvěrolékař"); // title of the matched book, not the file name
        await ui.WaitUntil(() => ui.PenRows().Count == 1, "one file found");
        Assert.Equal(["Zverolekar.bnl"], ui.PenFileNames());
        Assert.StartsWith("Zobrazeno 1 z 3", ui.Host.Pen.StatusText);

        ui.ReplaceText(ui.PenSearchBox, "xyz");
        await ui.WaitUntil(() => ui.PenRows().Count == 0, "nothing found");
        Assert.True(ui.PanelShowsText<PenPanel>("Nic nenalezeno"));
        ui.Screenshot("pen-no-results");

        ui.ReplaceText(ui.PenSearchBox, "");
        await ui.WaitUntil(() => ui.PenRows().Count == 3, "search cleared");
    }

    [AvaloniaFact]
    public async Task Pen_LabelsFilterFiles()
    {
        await using var ui = await UiSession.StartAsync(nameof(Pen_LabelsFilterFiles));
        await ui.ConnectAsync(FirstPen(ui));
        await WaitForMatchedPen(ui, Doprava, "V tužce");
        await ui.WaitUntil(() => ui.Chips<PenPanel>().Count == 3, "pen labels shown");

        Assert.Equal(["Aktuální 1", "Starší verze 1", "Neznámý 1"], ui.Chips<PenPanel>());

        ui.ClickChip<PenPanel>("Neznámý");
        await ui.WaitUntil(() => ui.PenRows().Count == 1, "only the unknown file");
        Assert.Equal(["neznama.bnl"], ui.PenFileNames());
        ui.Screenshot("pen-unknown");
    }

    [AvaloniaFact]
    public async Task Pen_DuplicateLabel()
    {
        await using var ui = await UiSession.StartAsync(nameof(Pen_DuplicateLabel));
        var content = ui.Catalog.Content(Doprava);
        await ui.ConnectAsync(ui.NewPen("dup").WithFile("doprava_1001.bnl", content).WithFile("kopie.bnl", content));
        await ui.WaitUntil(() => ui.Chips<PenPanel>().Count == 2, "pen labels shown");

        Assert.Equal(["Aktuální 1", "Duplicita 1"], ui.Chips<PenPanel>());
        ui.ClickChip<PenPanel>("Duplicita");
        await ui.WaitUntil(() => ui.PenRows().Count == 1, "only the duplicate");
        Assert.Equal(["kopie.bnl"], ui.PenFileNames());
    }

    [AvaloniaFact]
    public async Task EnglishLabels()
    {
        await using var ui = await UiSession.StartAsync(nameof(EnglishLabels), language: "en");
        await ui.ConnectAsync(FirstPen(ui));
        await WaitForMatchedPen(ui, Doprava, "On pen");
        await ui.WaitUntil(() => ui.Chips<PenPanel>().Count == 3, "pen labels shown");

        Assert.Equal(["Not on pen 2", "Older on pen 1", "On pen 1"], ui.Chips<CatalogPanel>());
        Assert.Equal(["Current 1", "Older version 1", "Unknown 1"], ui.Chips<PenPanel>());
        ui.Screenshot("english");
    }
}
