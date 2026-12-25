using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using PenShelf.App.ViewModels;
using static PenShelf.App.UiTests.Fakes.TestCatalog;
using static PenShelf.App.UiTests.MainWindowTests;

namespace PenShelf.App.UiTests;

/// <summary>
/// Closing the window must end the process. The exit handler blocks the UI thread until the host has stopped,
/// so stopping may not need that thread; it once did, and every closed app stayed running without a window.
/// </summary>
public sealed class ShutdownTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [AvaloniaFact]
    public async Task Shutdown_FromTheUiThread_FinishesWithAPenConnected()
    {
        await using var ui = await UiSession.StartAsync(nameof(Shutdown_FromTheUiThread_FinishesWithAPenConnected));
        await ui.ConnectAsync(FirstPen(ui));

        Assert.True(ui.Host.Shutdown(Timeout));
    }

    [AvaloniaFact]
    public async Task Shutdown_DuringAnUpload_CancelsItAndLeavesNoPartialFile()
    {
        await using var ui = await UiSession.StartAsync(nameof(Shutdown_DuringAnUpload_CancelsItAndLeavesNoPartialFile));
        var pen = FirstPen(ui);
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, VelkaKnihaHer, NotOnPen);
        ui.Server.HoldBooks = true;

        ((BookItemViewModel)ui.CatalogRow(VelkaKnihaHer).DataContext!).UploadCommand.Execute(null);
        await ui.WaitUntil(() => ui.Server.Requests.Any(u => u.EndsWith("velka_kniha_her_3000.bnl", StringComparison.Ordinal)),
            "download started");

        Assert.True(ui.Host.Shutdown(Timeout));
        Assert.Empty(Directory.GetFiles(pen.Root, "velka_kniha_her_3000.*"));
    }

    [AvaloniaFact]
    public async Task ClosingTheWindow_DuringATransfer_AsksFirst_AndThenLeavesThePenInOrder()
    {
        await using var ui = await UiSession.StartAsync(nameof(ClosingTheWindow_DuringATransfer_AsksFirst_AndThenLeavesThePenInOrder));
        var pen = FirstPen(ui);
        await ui.ConnectAsync(pen);
        await WaitForMatchedPen(ui, VelkaKnihaHer, NotOnPen);
        var before = Directory.GetFiles(pen.Root).Order().ToList();
        ui.Server.HoldBooks = true;
        foreach (var title in new[] { VelkaKnihaHer, Zverolekar })
            ((BookItemViewModel)ui.CatalogRow(title).DataContext!).UploadCommand.Execute(null);
        var transfers = ui.Host.MainViewModel.Transfers;
        await ui.WaitUntil(() => transfers.HasActive, "runs");
        var closed = false;
        ui.Window.Closed += (_, _) => closed = true;

        Assert.False(ui.CloseWindow());
        await ui.WaitUntil(() => ui.Dialog is not null, "asks");
        Assert.True(ui.ShowsText("Nedokončené přenosy se přeruší: 2. To, co už v tužce je, zůstane v pořádku."));
        ui.Screenshot("asks");
        ui.ConfirmDialog(confirm: false);
        await ui.WaitUntil(() => ui.Dialog is null, "stays");
        Assert.True(transfers.HasActive);

        // Quitting from the menu of a Mac. In Windows it is somebody signing out, and that does not wait for an answer.
        if (OperatingSystem.IsWindows())
        {
            Assert.True(ui.CloseWindow(WindowCloseReason.ApplicationShutdown));
            return;
        }
        Assert.False(ui.CloseWindow(WindowCloseReason.ApplicationShutdown));
        await ui.WaitUntil(() => ui.Dialog is not null, "asks again");
        ui.ConfirmDialog(confirm: true);
        await ui.WaitUntil(() => closed, "closed by itself");
        Assert.Equal(before, Directory.GetFiles(pen.Root).Order());
        Assert.False(transfers.HasQueue);
    }

    [AvaloniaFact]
    public async Task ClosingAMinimizedWindow_ShowsItWithTheQuestion()
    {
        await using var ui = await UiSession.StartAsync(nameof(ClosingAMinimizedWindow_ShowsItWithTheQuestion));
        await ui.ConnectAsync(FirstPen(ui));
        await WaitForMatchedPen(ui, VelkaKnihaHer, NotOnPen);
        ui.Server.HoldBooks = true;
        ((BookItemViewModel)ui.CatalogRow(VelkaKnihaHer).DataContext!).UploadCommand.Execute(null);
        await ui.WaitUntil(() => ui.Host.MainViewModel.Transfers.HasActive, "runs");
        ui.Window.WindowState = Avalonia.Controls.WindowState.Minimized;

        Assert.False(ui.CloseWindow());

        await ui.WaitUntil(() => ui.Dialog is not null, "asks");
        Assert.Equal(Avalonia.Controls.WindowState.Normal, ui.Window.WindowState);
    }

    [AvaloniaFact]
    public async Task APenThatDoesNotAnswer_DoesNotHoldTheWindowForever()
    {
        await using var ui = await UiSession.StartAsync(nameof(APenThatDoesNotAnswer_DoesNotHoldTheWindowForever));
        await ui.ConnectAsync(FirstPen(ui));
        await WaitForMatchedPen(ui, VelkaKnihaHer, NotOnPen);
        var answer = new TaskCompletionSource();
        ui.Writer.Stuck = answer.Task;
        ((BookItemViewModel)ui.CatalogRow(VelkaKnihaHer).DataContext!).UploadCommand.Execute(null);
        await ui.WaitUntil(() => ui.Writer.IsStuck, "writes");
        var closed = false;
        ui.Window.Closed += (_, _) => closed = true;
        LeavingViewModel.Patience = TimeSpan.FromMilliseconds(300);
        try
        {
            Assert.False(ui.CloseWindow());
            await ui.WaitUntil(() => ui.Dialog is not null, "asks");
            ui.ConfirmDialog(confirm: true);
            await ui.WaitUntil(() => ui.Host.MainViewModel.Leaving.IsLeaving, "ends the transfer");
            // The shortcuts of the window still work, but nothing new may begin.
            ((BookItemViewModel)ui.CatalogRow(Atlas).DataContext!).UploadCommand.Execute(null);
            Assert.Equal(0, ui.Host.MainViewModel.Transfers.QueuedCount);
            await ui.WaitUntil(() => closed, "closed all the same");
        }
        finally
        {
            LeavingViewModel.Patience = TimeSpan.FromSeconds(30);
            answer.SetResult();
        }
    }

    /// <summary>The user quits, confirms it, and pulls the cable while the old version of the book is going back.</summary>
    [AvaloniaFact]
    public async Task UnpluggedWhileTheAppIsEnding_TheWindowStays_ToSayWhatIsMissing()
    {
        await using var ui = await UiSession.StartAsync(nameof(UnpluggedWhileTheAppIsEnding_TheWindowStays_ToSayWhatIsMissing));
        var (goesBack, unplugged) = await LoseDopravaAsync(ui);
        var closed = false;
        ui.Window.Closed += (_, _) => closed = true;
        Assert.False(ui.CloseWindow());
        await ui.WaitUntil(() => ui.Dialog is not null, "asks");
        ui.ConfirmDialog(confirm: true);
        await ui.WaitUntil(() => ui.Host.MainViewModel.Leaving.IsLeaving && goesBack.IsCompleted, "ends the transfer");

        unplugged.SetResult();
        await ui.WaitUntil(() => !ui.Host.MainViewModel.Leaving.IsLeaving && ui.Host.MainViewModel.Transfers.HasFailure, "says it");
        await ui.SettleAsync();

        Assert.False(closed);
        Assert.EndsWith("Původní soubor v tužce chybí, najdete ho v okně Zálohy.", ui.Host.MainViewModel.Transfers.Failure);
        // It is possible to go on.
        (ui.Writer.LosesOld, ui.Writer.Hold) = (false, null);
        ui.Click(ui.ButtonWithText("Zkusit znovu"));
        await WaitForMatchedPen(ui, Doprava, "V tužce");
        Assert.True(ui.CloseWindow());
    }

    /// <summary>The same, but the pen only stops answering. Nobody knows what is on it.</summary>
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task APenThatStopsAnswering_BetweenTwoVersions_IsToldBeforeTheEnd(bool leaves)
    {
        await using var ui = await UiSession.StartAsync(nameof(APenThatStopsAnswering_BetweenTwoVersions_IsToldBeforeTheEnd) + leaves);
        var (goesBack, answer) = await LoseDopravaAsync(ui);
        var closed = false;
        ui.Window.Closed += (_, _) => closed = true;
        LeavingViewModel.Patience = TimeSpan.FromMilliseconds(300);
        try
        {
            Assert.False(ui.CloseWindow());
            await ui.WaitUntil(() => ui.Dialog is not null, "asks");
            ui.ConfirmDialog(confirm: true);
            await ui.WaitUntil(() => ui.ShowsText("Tužka přestala odpovídat. Původní soubor v ní možná chybí, najdete ho v okně Zálohy."), "tells");
            Assert.True(goesBack.IsCompleted);
            ui.ConfirmDialog(confirm: leaves);
            if (leaves)
            {
                await ui.WaitUntil(() => closed, "closed");
                return;
            }
            await ui.WaitUntil(() => ui.Dialog is null, "stays");
            answer.SetResult();
            await ui.WaitUntil(() => ui.Host.MainViewModel.Transfers.HasFailure, "says how it ended");
            Assert.False(closed);
        }
        finally
        {
            LeavingViewModel.Patience = TimeSpan.FromSeconds(30);
            answer.TrySetResult();
        }
    }

    /// <summary>An update that fails when the old version is gone already. It is going back until the test lets it end, and does not get there.</summary>
    private static async Task<(Task GoesBack, TaskCompletionSource End)> LoseDopravaAsync(UiSession ui)
    {
        await ui.ConnectAsync(ui.NewPen("pen").WithFile("Doprava_1001.bnl", Bytes("old doprava", 5_000)));
        await WaitForMatchedPen(ui, Doprava, "Starší v tužce");
        var (goesBack, end) = (new TaskCompletionSource(), new TaskCompletionSource());
        ui.Writer.LosesOld = true;
        ui.Writer.Hold = file =>
        {
            if (file != "Doprava_1001.bnl") return Task.CompletedTask;
            goesBack.TrySetResult();
            return end.Task;
        };
        ui.Click(ui.ButtonWithText("Aktualizovat", ui.CatalogRow(Doprava)));
        await ui.WaitUntil(() => goesBack.Task.IsCompleted, "the old version is going back");
        return (goesBack.Task, end);
    }

    [AvaloniaTheory]
    [InlineData(WindowCloseReason.WindowClosing, false)]
    [InlineData(WindowCloseReason.OSShutdown, true)]
    public async Task ClosingTheWindow_DoesNotAsk_WithoutAReason_OrWhenTheSystemEnds(WindowCloseReason reason, bool isBusy)
    {
        await using var ui = await UiSession.StartAsync(nameof(ClosingTheWindow_DoesNotAsk_WithoutAReason_OrWhenTheSystemEnds) + reason);
        await ui.ConnectAsync(FirstPen(ui));
        await WaitForMatchedPen(ui, VelkaKnihaHer, NotOnPen);
        ui.Server.HoldBooks = true;
        if (isBusy) ((BookItemViewModel)ui.CatalogRow(VelkaKnihaHer).DataContext!).UploadCommand.Execute(null);

        Assert.True(ui.CloseWindow(reason));
        Assert.Null(ui.Host.MainViewModel.Overlay.Dialog);
    }

    [AvaloniaFact]
    public async Task Shutdown_Twice_IsHarmless()
    {
        await using var ui = await UiSession.StartAsync(nameof(Shutdown_Twice_IsHarmless));

        Assert.True(ui.Host.Shutdown(Timeout));
        Assert.True(ui.Host.Shutdown(Timeout));
        // UiSession disposes the host once more at the end.
    }
}
