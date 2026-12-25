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
        Assert.True(ui.ShowsText("Nedokončené přenosy se zruší: 2. To, co už v tužce je, zůstane v pořádku."));
        ui.Screenshot("asks");
        ui.ConfirmDialog(confirm: false);
        await ui.WaitUntil(() => ui.Dialog is null, "stays");
        Assert.True(transfers.HasActive);

        Assert.False(ui.CloseWindow(WindowCloseReason.ApplicationShutdown)); // quitting from the menu of a Mac
        await ui.WaitUntil(() => ui.Dialog is not null, "asks again");
        ui.ConfirmDialog(confirm: true);
        await ui.WaitUntil(() => closed, "closed by itself");
        Assert.Equal(before, Directory.GetFiles(pen.Root).Order());
        Assert.False(transfers.HasQueue);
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
