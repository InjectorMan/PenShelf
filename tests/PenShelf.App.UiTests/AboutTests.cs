using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PenShelf.App.Diagnostics;
using PenShelf.App.Localization;
using PenShelf.App.UiTests.Fakes;
using PenShelf.App.ViewModels;
using PenShelf.App.Views;

namespace PenShelf.App.UiTests;

/// <summary>The About panel behind the "?" button: version, update check, links and the data folder.</summary>
public sealed class AboutTests
{
    private static readonly string[] AlwaysShown =
    [
        "CheckUpdatesButton", "ReleasesButton", "DataButton", "ProjectButton", "AuthorButton", "ReportProblemButton",
        "CloseButton",
    ];

    [AvaloniaTheory]
    [InlineData("cs", "Verze ")]
    [InlineData("en", "Version ")]
    [InlineData("pl", "Wersja ")]
    public async Task ShowsTheVersion_AndOpensLinksAndTheDataFolder(string language, string versionLabel)
    {
        await using var ui = await UiSession.StartAsync(
            $"{nameof(ShowsTheVersion_AndOpensLinksAndTheDataFolder)}-{language}", language);
        var about = await ui.OpenAboutAsync();
        ui.Screenshot("about");

        Assert.Equal(versionLabel + SystemInfo.ReleaseVersion, Named<TextBlock>(about, "VersionText").Text);
        foreach (var name in new[] { "ReleasesButton", "ProjectButton", "AuthorButton", "DataButton" })
            ui.Click(Named<Button>(about, name));
        Assert.Equal(
            [
                "https://github.com/TomOndrej/PenShelf/releases", "https://github.com/TomOndrej/PenShelf",
                "https://github.com/TomOndrej",
            ], ui.Launcher.Opened);
        Assert.Equal([ui.Paths.Root], ui.Shell.Folders);

        ui.Click(Named<Button>(about, "CloseButton"));
        await ui.WaitUntil(() => !ui.Visible<AboutView>().Any(), "about panel closed");
    }

    [AvaloniaFact]
    public async Task ABuildOfSomebodyElse_SaysThatItIsModified_NextToTheAuthor()
    {
        await using var ui = await UiSession.StartAsync(nameof(ABuildOfSomebodyElse_SaysThatItIsModified_NextToTheAuthor));
        var about = await ui.OpenAboutAsync();
        Assert.False(Named<TextBlock>(about, "ModifiedText").IsEffectivelyVisible);

        ((AboutViewModel)about.DataContext!).IsModified = true;
        await ui.SettleAsync();
        ui.Screenshot("modified");

        Assert.True(Named<TextBlock>(about, "ModifiedText").IsEffectivelyVisible);
        Assert.True(ui.ShowsText("Autor: Tomas Ondrej · licence MIT"));
    }

    [AvaloniaFact]
    public async Task Keyboard_OpensReachesEverything_AndEscReturnsTheFocus()
    {
        await using var ui = await UiSession.StartAsync(nameof(Keyboard_OpensReachesEverything_AndEscReturnsTheFocus));
        var opener = Named<Button>(ui.Window, "AboutButton");
        opener.Focus(NavigationMethod.Tab);
        ui.PressKey(Key.Enter, PhysicalKey.Enter);
        await ui.WaitUntil(() => ui.Focused?.FindAncestorOfType<AboutView>() is not null, "focus in the panel");

        // In the order they are on screen, then around again.
        foreach (var name in AlwaysShown.Append(AlwaysShown[0]))
        {
            Assert.Equal(name, ui.Focused?.Name);
            ui.PressKey(Key.Tab, PhysicalKey.Tab);
            Assert.NotNull(ui.Focused?.FindAncestorOfType<AboutView>());
        }

        ui.PressKey(Key.Escape, PhysicalKey.Escape);
        await ui.WaitUntil(() => ReferenceEquals(ui.Focused, opener), "focus back on the button");
    }

    [AvaloniaFact]
    public async Task CheckForUpdates_TellsEveryOutcome()
    {
        await using var ui = await UiSession.StartAsync(nameof(CheckForUpdates_TellsEveryOutcome));
        var about = await ui.OpenAboutAsync();
        var text = Named<TextBlock>(about, "CheckText");
        var check = Named<Button>(about, "CheckUpdatesButton");
        await ui.WaitUntil(() => text.Text == "Máte nejnovější verzi.", "result of the check at start");

        // A second click during a check is ignored and the button keeps the focus.
        var ready = new TaskCompletionSource();
        ui.Updater.CheckReady = ready.Task;
        ui.Updater.CheckError = new HttpRequestException("No network");
        var before = ui.Updater.Checks;
        ui.Click(check);
        Assert.Equal("Zjišťuji, jestli je k dispozici novější verze…", text.Text);
        ui.Click(check);
        Assert.Same(check, ui.Focused);
        ready.SetResult();
        await ui.WaitUntil(() => CheckFailed(text), "failure told");
        Assert.Equal(before + 1, ui.Updater.Checks);

        ui.Updater.CheckError = null;
        ui.Updater.IsInstalled = false;
        ui.Click(check);
        await ui.WaitUntil(() => text.Text == "Aktualizace fungují jen v aplikaci nainstalované instalátorem.", "not installed");

        ui.Updater.IsInstalled = true;
        ui.Updater.NewVersion = "9.8.7";
        ui.Click(check);
        await ui.WaitUntil(() => text.Text == "Je k dispozici verze 9.8.7.", "new version told");
        ui.Screenshot("available");
        Assert.True(Named<Button>(about, "AboutUpdateButton").IsEffectivelyVisible);

        // A failed check does not take back the version found before.
        ui.Updater.CheckError = new HttpRequestException("No network");
        ui.Click(check);
        await ui.WaitUntil(() => CheckFailed(text), "failure told");
        Assert.True(Named<Button>(about, "AboutUpdateButton").IsEffectivelyEnabled);
    }

    [AvaloniaFact]
    public async Task WithoutAnInstallerForTheSystem_NothingIsLookedFor()
    {
        var updater = new FakeUpdater { IsSupported = false, NewVersion = "9.8.7" };
        await using var ui = await UiSession.StartAsync(nameof(WithoutAnInstallerForTheSystem_NothingIsLookedFor), updater: updater);
        var about = await ui.OpenAboutAsync();
        ui.Screenshot("without-updates");

        Assert.False(Named<Button>(about, "CheckUpdatesButton").IsEffectivelyVisible);
        Assert.False(Named<TextBlock>(about, "CheckText").IsEffectivelyVisible);
        Assert.False(Named<Button>(about, "AboutUpdateButton").IsEffectivelyVisible);
        Assert.True(Named<Button>(about, "ReleasesButton").IsEffectivelyVisible);
        Assert.Equal(0, updater.Checks);
    }

    [AvaloniaFact]
    public async Task Update_StartsFromThePanel_AndBlocksTheCheckMeanwhile()
    {
        var download = new TaskCompletionSource();
        var updater = new FakeUpdater { NewVersion = "9.8.7", DownloadReady = download.Task };
        await using var ui = await UiSession.StartAsync(
            nameof(Update_StartsFromThePanel_AndBlocksTheCheckMeanwhile), updater: updater);
        var about = await ui.OpenAboutAsync();
        var update = Named<Button>(about, "AboutUpdateButton");
        await ui.WaitUntil(() => update.IsEffectivelyEnabled && update.IsEffectivelyVisible, "update offered");

        ui.Click(update);
        await ui.WaitUntil(() => ui.Dialog is not null, "confirmation shown");
        ui.ConfirmDialog(confirm: true);
        await ui.WaitUntil(() => updater.Downloads == 1, "download started");
        Assert.False(Named<Button>(about, "CheckUpdatesButton").IsEffectivelyEnabled);

        download.SetResult();
        await ui.WaitUntil(() => ui.ExitRequests == 1, "exit requested");
    }

    [AvaloniaFact]
    public async Task FailedUpdate_IsShownInThePanel_AndAnnouncedOnce()
    {
        var updater = new FakeUpdater { NewVersion = "9.8.7", DownloadError = new HttpRequestException("No network") };
        await using var ui = await UiSession.StartAsync(
            nameof(FailedUpdate_IsShownInThePanel_AndAnnouncedOnce), updater: updater);
        var about = await ui.OpenAboutAsync();
        var update = Named<Button>(about, "AboutUpdateButton");
        await ui.WaitUntil(() => update.IsEffectivelyEnabled && update.IsEffectivelyVisible, "update offered");
        ui.Click(update);
        await ui.WaitUntil(() => ui.Dialog is not null, "confirmation shown");
        ui.ConfirmDialog(confirm: true);

        var status = Named<TextBlock>(about, "AboutUpdateStatus");
        await ui.WaitUntil(() => status.IsEffectivelyVisible, "failure shown");
        ui.Screenshot("failed");
        Assert.StartsWith("Aktualizace se nepodařila.", status.Text);
        Assert.False(Named<TextBlock>(about, "CheckText").IsEffectivelyVisible);
        await ui.WaitUntil(() => ui.Announced.Any(a => a.Text.StartsWith(status.Text!, StringComparison.Ordinal) && a.IsUrgent), "read at once");
        await Task.Delay(700);
        await ui.SettleAsync();
        // The same text is in the main window.
        Assert.Equal(1, ui.Announced.Sum(a => a.Text.Split(status.Text!).Length - 1));
    }

    /// <summary>The user asks for it, so the answer is read also when the update has to wait for a transfer.</summary>
    [AvaloniaFact]
    public async Task ANewVersionFoundDuringATransfer_IsReadOut()
    {
        var updater = new FakeUpdater();
        await using var ui = await UiSession.StartAsync(nameof(ANewVersionFoundDuringATransfer_IsReadOut), updater: updater);
        await ui.ConnectAsync(MainWindowTests.FirstPen(ui));
        await MainWindowTests.WaitForMatchedPen(ui, TestCatalog.VelkaKnihaHer, "Není v tužce");
        ui.Server.HoldBooks = true;
        ui.Host.Pen.Upload(ui.Catalog.Book(TestCatalog.VelkaKnihaHer));
        await ui.WaitUntil(() => ui.Host.MainViewModel.Update.IsPenBusy, "a transfer runs");
        var about = await ui.OpenAboutAsync();
        await Task.Delay(700);
        await ui.SettleAsync();
        ui.Announced.Clear();

        updater.NewVersion = "9.9.9";
        ui.Click(Named<Button>(about, "CheckUpdatesButton"));

        await ui.WaitUntil(() => ui.Announced.Any(a => a.Text.Contains("9.9.9", StringComparison.Ordinal)), "read out");
    }

    [AvaloniaTheory]
    [InlineData("cs")]
    [InlineData("en")]
    [InlineData("pl")]
    public async Task At200Percent_EveryButtonCanBeReached(string language)
    {
        await using var ui = await UiSession.StartAsync($"{nameof(At200Percent_EveryButtonCanBeReached)}-{language}",
            language, updater: new FakeUpdater { NewVersion = "9.8.7" });
        ui.Host.MainViewModel.Zoom = 2.0;
        Dispatcher.UIThread.RunJobs(); // lays the window out again, so that the click hits the moved button
        var about = await ui.OpenAboutAsync();
        await ui.WaitUntil(() => Named<TextBlock>(about, "CheckText").Text == Loc.Format("AppCheckAvailable", "9.8.7"),
            "update offered");
        ui.Screenshot("zoom");

        // The content scrolls down; its width has to fit and the bottom buttons are always on screen.
        var window = new Rect(ui.Window.ClientSize);
        foreach (var name in AlwaysShown.Append("AboutUpdateButton"))
        {
            var button = Named<Button>(about, name);
            button.BringIntoView();
            await ui.WaitUntil(() => window.Contains(
                    new Rect(button.Bounds.Size).TransformToAABB(button.TransformToVisual(ui.Window)!.Value)),
                $"{name} inside the window");
        }
    }

    private static bool CheckFailed(TextBlock text) =>
        text.Text!.StartsWith("Nepodařilo se zjistit", StringComparison.Ordinal);

    private static T Named<T>(Visual root, string name) where T : Control =>
        root.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
}
