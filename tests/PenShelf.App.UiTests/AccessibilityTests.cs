using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using PenShelf.App.Localization;
using PenShelf.App.ViewModels;
using PenShelf.App.Views;
using static PenShelf.App.UiTests.Fakes.TestCatalog;
using static PenShelf.App.UiTests.MainWindowTests;

namespace PenShelf.App.UiTests;

/// <summary>
/// What screen readers get from the window: every interactive control and list row has a readable name
/// (WCAG 4.1.2 Name, Role, Value), in every UI language.
/// </summary>
public sealed class AccessibilityTests
{
    [AvaloniaTheory]
    [InlineData("cs")]
    [InlineData("en")]
    [InlineData("pl")]
    public async Task EveryInteractiveControl_HasAName(string language)
    {
        await using var ui = await UiSession.StartAsync(nameof(EveryInteractiveControl_HasAName) + "-" + language, language);
        // Two pens, so that the pen picker is shown too.
        await ui.ConnectAsync(FirstPen(ui));
        await ui.ConnectAsync(SecondPen(ui));
        await ui.WaitUntil(() => ui.PenRows().Count > 0 && ui.CatalogBadge(Doprava) is not null, "pen matched");
        AssertAllNamed(ui, "main window");

        // Delete a file: confirmation dialog, then the result with Undo and the dismiss button in the transfer bar.
        var row = ui.PenRow("doprava_1001.bnl");
        var file = (PenFileViewModel)row.DataContext!;
        var items = await ui.OpenContextMenuAsync(row);
        ui.Click(items.Single(i => i.Command == file.DeleteCommand));
        await ui.WaitUntil(() => ui.Dialog is not null, "confirmation shown");
        AssertAllNamed(ui, "confirmation dialog");

        ui.ConfirmDialog(confirm: true);
        await ui.WaitUntil(() => ui.Host.Backups.List().Count == 1 && ui.Host.MainViewModel.Transfers.HasMessage,
            "file deleted");
        AssertAllNamed(ui, "transfer result");
        // The "×" glyph alone would be read as "multiplication sign".
        var dismiss = ui.ButtonWithText("×", ui.Single<TransferBar>());
        var expected = language switch
        {
            "cs" => "Zavřít zprávu",
            "en" => "Dismiss message",
            _ => Loc.Get("A11yDismissMessage"),
        };
        Assert.Equal(expected, NameOf(dismiss));

        await ui.OpenBackupsAsync();
        await ui.WaitUntil(() => ui.BackupRows().Count == 1, "backup listed");
        AssertAllNamed(ui, "backups panel");
        ui.PressKey(Avalonia.Input.Key.Escape, Avalonia.Input.PhysicalKey.Escape);
        await ui.WaitUntil(() => ui.BackupsPanel is null, "backups panel closed");

        var about = await ui.OpenAboutAsync();
        AssertAllNamed(ui, "about panel");
        ui.Click(about.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ReportProblemButton"));
        await ui.WaitUntil(() => ui.Visible<ProblemReportView>().Any(), "problem report open");
        AssertAllNamed(ui, "problem report");
    }

    [AvaloniaFact]
    public async Task Rows_AreAnnouncedWithTitleDetailsAndState()
    {
        await using var ui = await UiSession.StartAsync(nameof(Rows_AreAnnouncedWithTitleDetailsAndState));
        await ui.ConnectAsync(FirstPen(ui));
        await WaitForMatchedPen(ui, Doprava, "V tužce");
        await ui.WaitUntil(() => ((PenFileViewModel)ui.PenRow("doprava_1001.bnl").DataContext!).Kind is not null,
            "pen file matched");

        var book = (BookItemViewModel)ui.CatalogRow(Doprava).DataContext!;
        Assert.Equal($"{Doprava}, {book.Details}, V tužce", NameOf(ui.CatalogRow(Doprava)));

        var file = (PenFileViewModel)ui.PenRow("doprava_1001.bnl").DataContext!;
        Assert.Equal($"{file.Title}, {file.Details}, {file.StatusText}", NameOf(ui.PenRow("doprava_1001.bnl")));
    }

    [AvaloniaFact]
    public async Task RowName_FollowsTheStateChange()
    {
        await using var ui = await UiSession.StartAsync(nameof(RowName_FollowsTheStateChange));
        var pen = FirstPen(ui);
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, Doprava, "V tužce");

        await ui.DisconnectAsync(pen);
        await ui.WaitUntil(() => ui.CatalogBadge(Doprava) is null, "badge gone without a pen");

        Assert.DoesNotContain("V tužce", NameOf(ui.CatalogRow(Doprava)));
    }

    [AvaloniaFact]
    public async Task SelectedChip_IsAnnouncedAsToggledWithoutTheCheckMark()
    {
        await using var ui = await UiSession.StartAsync(nameof(SelectedChip_IsAnnouncedAsToggledWithoutTheCheckMark));
        await ui.ConnectAsync(FirstPen(ui));
        await WaitForMatchedPen(ui, Doprava, "V tužce");

        ui.ClickChip<CatalogPanel>("Není v tužce");
        await ui.WaitUntil(() => ui.CatalogRows().Count == 2, "filtered");

        var chip = ui.Single<CatalogPanel>().GetVisualDescendants().OfType<ToggleButton>()
            .Single(b => b.IsChecked == true);
        var peer = ControlAutomationPeer.CreatePeerForElement(chip);
        Assert.Equal("Není v tužce 2", peer.GetName());
        Assert.Equal(AutomationControlType.Button, peer.GetAutomationControlType());
        Assert.Equal(Avalonia.Automation.Provider.ToggleState.On,
            Assert.IsAssignableFrom<Avalonia.Automation.Provider.IToggleProvider>(peer).ToggleState);
    }

    [AvaloniaFact]
    public async Task BackupButtons_SayWhichBackupTheyActOn()
    {
        await using var ui = await UiSession.StartAsync(nameof(BackupButtons_SayWhichBackupTheyActOn));
        var pen = FirstPen(ui);
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, Doprava, "V tužce");
        await ui.Host.Backups.CreateAsync(pen.Root, "neznama.bnl",
            new Core.Backups.BackupInfo("neznama.bnl", "ALBI", Core.Backups.BackupReason.Deleted), null,
            CancellationToken.None);

        var panel = await ui.OpenBackupsAsync();
        await ui.WaitUntil(() => ui.BackupRows().Count == 1, "backup listed");

        var names = panel.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible)
            .Select(NameOf).ToList();
        Assert.Contains("Obnovit do tužky: neznama.bnl", names);
        Assert.Contains("Smazat zálohu: neznama.bnl", names);
    }

    [AvaloniaFact]
    public async Task Covers_AreHiddenFromScreenReaders()
    {
        await using var ui = await UiSession.StartAsync(nameof(Covers_AreHiddenFromScreenReaders));

        var covers = ui.CatalogList.GetVisualDescendants().OfType<Image>().ToList();
        Assert.NotEmpty(covers);
        Assert.All(covers, c => Assert.Equal(Avalonia.Automation.AccessibilityView.Raw,
            Avalonia.Automation.AutomationProperties.GetAccessibilityView(c)));
    }

    private static string? NameOf(Control control) => ControlAutomationPeer.CreatePeerForElement(control).GetName();

    /// <summary>
    /// Every visible control a user can operate has a name that is not empty, not a bare glyph and not a type name.
    /// Template parts (scroll bar arrows and the like) are left out: their owner control carries the name.
    /// </summary>
    private static void AssertAllNamed(UiSession ui, string where)
    {
        var controls = ui.Window.GetVisualDescendants().OfType<Control>()
            .Where(c => c.IsEffectivelyVisible && c.TemplatedParent is null)
            .Where(c => c is Button or TextBox or ComboBox or ComboBoxItem or ProgressBar or ListBox or ListBoxItem
                or GridSplitter)
            .ToList();
        Assert.NotEmpty(controls);

        var unnamed = controls
            .Select(c => (Control: c, Name: NameOf(c)))
            .Where(x => string.IsNullOrWhiteSpace(x.Name) || x.Name.Length < 2 || x.Name.StartsWith("PenShelf.", StringComparison.Ordinal))
            .Select(x => $"{x.Control.GetType().Name} '{x.Name}' (DataContext {x.Control.DataContext?.GetType().Name})")
            .ToList();
        if (unnamed.Count > 0) ui.Screenshot("unnamed");
        Assert.True(unnamed.Count == 0, $"Controls without a usable name in {where}:\n" + string.Join("\n", unnamed));
    }
}
