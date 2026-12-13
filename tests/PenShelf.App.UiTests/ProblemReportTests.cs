using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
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

/// <summary>The problem report: a panel opened from the About panel, and its own window after a crash.</summary>
public sealed class ProblemReportTests
{
    [AvaloniaFact]
    public async Task AboutPanel_OpensTheReportPanel_WithALinkToGitHub()
    {
        await using var ui = await UiSession.StartAsync(nameof(AboutPanel_OpensTheReportPanel_WithALinkToGitHub));

        ui.Click(Named<Button>(await ui.OpenAboutAsync(), "ReportProblemButton"));
        await ui.WaitUntil(() => ui.Visible<ProblemReportView>().Any(), "report panel shown");
        Assert.Empty(ui.Visible<AboutView>());

        Assert.True(ui.ShowsText("Nahlásit problém"));
        var report = Named<TextBox>(ui.Window, "ReportBox").Text!;
        Assert.StartsWith("PenShelf problem report", report);
        Assert.Contains("OS: ", report);
        Assert.Equal("Zavřít", Named<Button>(ui.Window, "CloseButton").Content);
        ui.Screenshot("problem-report");

        ui.Click(Named<Button>(ui.Window, "CopyButton"));
        await ui.WaitUntil(() => Named<TextBlock>(ui.Window, "StatusText").IsEffectivelyVisible, "copied message");
        Assert.Equal("Report je ve schránce.", Named<TextBlock>(ui.Window, "StatusText").Text);

        ui.Click(Named<Button>(ui.Window, "IssueButton"));
        Assert.Equal([ProblemReport.NewIssueUrl], ui.Launcher.Opened.Select(u => u.Split('?')[0]));

        ui.Click(Named<Button>(ui.Window, "CloseButton"));
        await ui.WaitUntil(() => !ui.Visible<ProblemReportView>().Any(), "report panel closed");
    }

    [AvaloniaFact]
    public void CrashWindow_CopiesTheReport_OpensAnIssue_AndQuits()
    {
        Loc.ApplyCulture(["--lang", "cs"]);
        var launcher = new RecordingUrlLauncher();
        var shell = new RecordingShell();
        var window = new ProblemReportWindow();
        window.DataContext = new ProblemReportViewModel(ProblemReportKind.Crash, "the report",
            "https://github.com/TomOndrej/PenShelf/issues/new?title=x", logsDirectory: null, launcher, shell,
            window.Close);
        window.Show();
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("Něco se pokazilo", window.Title);
        Assert.Equal("Ukončit", Named<Button>(window, "CloseButton").Content);
        Assert.False(Named<Button>(window, "LogsButton").IsVisible); // no log folder without a running log
        Assert.False(Named<TextBlock>(window, "StatusText").IsVisible);

        ClickIn(window, Named<Button>(window, "CopyButton"));
        Assert.Equal(["the report"], shell.Copied);
        Assert.Equal("Report je ve schránce.", Named<TextBlock>(window, "StatusText").Text);
        Assert.True(Named<TextBlock>(window, "StatusText").IsVisible);

        ClickIn(window, Named<Button>(window, "IssueButton"));
        Assert.Equal(["https://github.com/TomOndrej/PenShelf/issues/new?title=x"], launcher.Opened);

        var closed = false;
        window.Closed += (_, _) => closed = true;
        ClickIn(window, Named<Button>(window, "CloseButton"));
        Assert.True(closed);
    }

    private static T Named<T>(Visual root, string name) where T : Control =>
        root.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private static void ClickIn(Window window, Control control)
    {
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)
                    ?? throw new InvalidOperationException($"{control.Name} is not in the window");
        window.MouseMove(point);
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }
}
