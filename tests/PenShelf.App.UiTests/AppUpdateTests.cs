using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using PenShelf.App.Localization;
using PenShelf.App.UiTests.Fakes;
using PenShelf.App.ViewModels;
using PenShelf.App.Views;
using static PenShelf.App.UiTests.Fakes.TestCatalog;
using static PenShelf.App.UiTests.MainWindowTests;

namespace PenShelf.App.UiTests;

/// <summary>Updating the app itself: offered only when there is a new version, and never while the pen is in use.</summary>
public sealed class AppUpdateTests
{
    private const string PenBusy = "Je k dispozici verze 9.8.7. Aktualizovat půjde, až skončí práce s tužkou.";

    [AvaloniaFact]
    public async Task WithoutANewVersion_NothingIsShown()
    {
        await using var ui = await UiSession.StartAsync(nameof(WithoutANewVersion_NothingIsShown));
        Assert.False(UpdateButton(ui).IsEffectivelyVisible);
        Assert.False(Status(ui).IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public async Task FailedCheck_IsSilent()
    {
        var updater = new FakeUpdater { CheckError = new HttpRequestException("No network") };
        await using var ui = await UiSession.StartAsync(nameof(FailedCheck_IsSilent), updater: updater);
        await ui.Host.MainViewModel.Update.CheckAsync();
        Assert.False(UpdateButton(ui).IsEffectivelyVisible);
        Assert.False(Status(ui).IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public async Task Confirming_DownloadsInstallsAndCloses()
    {
        var download = new TaskCompletionSource();
        await using var ui = await StartAsync(nameof(Confirming_DownloadsInstallsAndCloses));
        ui.Updater.DownloadReady = download.Task;
        Assert.Equal("Aktualizovat na 9.8.7", UpdateButton(ui).Content);
        ui.Screenshot("offer");

        await ConfirmUpdateAsync(ui);
        await ui.WaitUntil(() => UpdateButton(ui).Content as string == "Stahuji aktualizaci 40 %", "progress shown");
        Assert.False(UpdateButton(ui).IsEffectivelyEnabled);
        Assert.Equal(0, ui.ExitRequests);

        download.SetResult();
        await ui.WaitUntil(() => ui.ExitRequests == 1, "exit requested");
        Assert.Equal(1, ui.Updater.Installs);
    }

    [AvaloniaFact]
    public async Task Canceling_DownloadsNothing()
    {
        await using var ui = await StartAsync(nameof(Canceling_DownloadsNothing));
        ui.Click(UpdateButton(ui));
        await ui.WaitUntil(() => ui.Dialog is not null, "confirmation shown");
        ui.ConfirmDialog(confirm: false);
        await ui.WaitUntil(() => ui.Dialog is null && UpdateButton(ui).IsEffectivelyEnabled, "confirmation closed");
        Assert.Equal(0, ui.Updater.Downloads);
    }

    [AvaloniaFact]
    public async Task WhileTheBookIsUploading_TheUpdateIsBlocked_AndSaysWhy()
    {
        await using var ui = await StartAsync(nameof(WhileTheBookIsUploading_TheUpdateIsBlocked_AndSaysWhy));
        await StartHeldUploadAsync(ui);

        await ui.WaitUntil(() => !UpdateButton(ui).IsEffectivelyEnabled, "button disabled");
        Assert.Equal(PenBusy, Status(ui).Text);
        Assert.True(Status(ui).IsEffectivelyVisible);
        ui.Screenshot("busy");

        ui.Host.MainViewModel.Transfers.CancelCurrentCommand.Execute(null);
        await ui.WaitUntil(() => UpdateButton(ui).IsEffectivelyEnabled, "button enabled again");
        Assert.False(Status(ui).IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public async Task UploadStartedDuringTheDownload_PostponesTheInstall()
    {
        var download = new TaskCompletionSource();
        await using var ui = await StartAsync(nameof(UploadStartedDuringTheDownload_PostponesTheInstall));
        ui.Updater.DownloadReady = download.Task;
        await ConfirmUpdateAsync(ui);
        await ui.WaitUntil(() => ui.Updater.Downloads == 1, "download started");
        await StartHeldUploadAsync(ui);

        download.SetResult();
        await ui.WaitUntil(() => Status(ui).IsEffectivelyVisible, "explanation shown");
        Assert.Equal(PenBusy, Status(ui).Text);
        Assert.Equal(0, ui.Updater.Installs);
        Assert.Equal(0, ui.ExitRequests);
    }

    [AvaloniaFact]
    public async Task ARecordingMadeDuringTheDownload_PostponesTheInstall()
    {
        var download = new TaskCompletionSource();
        await using var ui = await StartAsync(nameof(ARecordingMadeDuringTheDownload_PostponesTheInstall));
        ui.Updater.DownloadReady = download.Task;
        await ConfirmUpdateAsync(ui);
        await ui.WaitUntil(() => ui.Updater.Downloads == 1, "download started");
        await ui.ConnectAsync(ui.NewPen("pen"));
        await ui.WaitUntil(() => ui.Host.Sounds!.HasPen, "pen read");
        ui.Host.MainViewModel.NewSoundCommand.Execute(null);
        await ui.WaitUntil(() => ui.Visible<SoundRecorderView>().Any(), "recorder open");
        ui.Visible<Button>().Single(b => b.Name == "RecordButton").Command!.Execute(null);
        await ui.WaitUntil(() => ui.Microphone.IsOn, "records");

        download.SetResult();
        await ui.WaitUntil(() => Status(ui).IsEffectivelyVisible, "explanation shown");
        Assert.StartsWith("Nejdřív dokončete novou nahrávku", Status(ui).Text);
        Assert.Equal((0, 0), (ui.Updater.Installs, ui.ExitRequests));
        Assert.True(ui.Microphone.IsOn);
    }

    [AvaloniaFact]
    public async Task AnotherRunningCopy_StopsTheInstall()
    {
        await using var ui = await StartAsync(nameof(AnotherRunningCopy_StopsTheInstall));
        ui.Updater.IsOtherInstanceRunning = true;
        await ConfirmUpdateAsync(ui);
        await ui.WaitUntil(() => Status(ui).IsEffectivelyVisible, "explanation shown");
        Assert.StartsWith("PenShelf běží ještě v jiném okně", Status(ui).Text);
        Assert.Equal(0, ui.Updater.Installs);
        Assert.Equal(0, ui.ExitRequests);
    }

    [AvaloniaFact]
    public async Task FailedDownload_IsAnnounced_FollowsTheLanguage_AndCanBeRetried()
    {
        await using var ui = await StartAsync(nameof(FailedDownload_IsAnnounced_FollowsTheLanguage_AndCanBeRetried));
        ui.Updater.DownloadError = new HttpRequestException("No network");
        await ConfirmUpdateAsync(ui);
        await ui.WaitUntil(() => Status(ui).IsEffectivelyVisible, "error shown");
        Assert.StartsWith("Aktualizace se nepodařila.", Status(ui).Text);
        await ui.WaitUntil(() => ui.Announced.Any(a => a.Text.StartsWith("Aktualizace se nepodařila.", StringComparison.Ordinal) && a.IsUrgent), "read at once");
        Assert.Equal(0, ui.ExitRequests);
        ui.Screenshot("error");

        await ui.SelectLanguageAsync("en-US");
        Assert.StartsWith("The update failed.", Status(ui).Text);
        Assert.Equal("Update to 9.8.7", UpdateButton(ui).Content);

        ui.Updater.DownloadError = null;
        await ConfirmUpdateAsync(ui);
        await ui.WaitUntil(() => ui.ExitRequests == 1, "exit requested");
        Assert.False(Status(ui).IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public async Task Update_WithTheKeyboardAlone()
    {
        await using var ui = await StartAsync(nameof(Update_WithTheKeyboardAlone));
        for (var i = 0; i < 40 && !ReferenceEquals(ui.Focused, UpdateButton(ui)); i++) ui.PressKey(Key.Tab, PhysicalKey.Tab);
        Assert.Same(UpdateButton(ui), ui.Focused);
        ui.PressKey(Key.Enter, PhysicalKey.Enter);
        await ui.WaitUntil(() => ui.Focused is Button { Name: "CancelButton" }, "confirmation with focus on Cancel");
        ui.PressKey(Key.Tab, PhysicalKey.Tab, RawInputModifiers.Shift);
        ui.PressKey(Key.Enter, PhysicalKey.Enter);
        await ui.WaitUntil(() => ui.ExitRequests == 1, "exit requested");
    }

    [AvaloniaTheory]
    [InlineData("cs")]
    [InlineData("en")]
    [InlineData("pl")]
    public async Task At200Percent_TheOfferAndTheExplanationFit(string language)
    {
        await using var ui = await StartAsync($"{nameof(At200Percent_TheOfferAndTheExplanationFit)}-{language}", language);
        ui.Host.MainViewModel.Zoom = 2.0;
        await StartHeldUploadAsync(ui);
        await ui.WaitUntil(() => Status(ui).IsEffectivelyVisible, "explanation shown");
        ui.Screenshot("zoom");

        var window = new Rect(ui.Window.ClientSize);
        foreach (var control in new Control[] { UpdateButton(ui), Status(ui), ui.LanguagePicker, ui.CatalogPicker })
        {
            control.BringIntoView(); // the bottom of the sidebar scrolls when there is too much in it
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.True(window.Contains(new Rect(control.Bounds.Size).TransformToAABB(control.TransformToVisual(ui.Window)!.Value)),
                $"{control.Name} is outside the window");
        }
        Assert.True(Status(ui).TextLayout.WidthIncludingTrailingWhitespace <= Status(ui).Bounds.Width + 1);
    }

    // ---- helpers ----

    private static async Task<UiSession> StartAsync(string testName, string language = "cs")
    {
        var ui = await UiSession.StartAsync(testName, language, updater: new FakeUpdater { NewVersion = "9.8.7" });
        await ui.WaitUntil(() => UpdateButton(ui).IsEffectivelyVisible, "update offered");
        return ui;
    }

    private static async Task ConfirmUpdateAsync(UiSession ui)
    {
        ui.Click(UpdateButton(ui));
        await ui.WaitUntil(() => ui.Dialog is not null, "confirmation shown");
        ui.ConfirmDialog(confirm: true);
    }

    /// <summary>An upload that stays in the queue until it is canceled.</summary>
    private static async Task StartHeldUploadAsync(UiSession ui)
    {
        ui.Server.HoldBooks = true;
        await ui.ConnectAsync(FirstPen(ui));
        await WaitForMatchedPen(ui, VelkaKnihaHer, Loc.Get("BadgeNotOnPen"));
        ((BookItemViewModel)ui.CatalogRow(VelkaKnihaHer).DataContext!).UploadCommand.Execute(null);
        await ui.WaitUntil(() => ui.Host.MainViewModel.Transfers.HasActive, "upload running");
    }

    private static Button UpdateButton(UiSession ui) =>
        ui.Window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "UpdateButton");

    private static TextBlock Status(UiSession ui) =>
        ui.Window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "UpdateStatus");
}
