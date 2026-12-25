using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PenShelf.App.Localization;
using PenShelf.App.Services;

namespace PenShelf.App.ViewModels;

public enum ProblemReportKind
{
    /// <summary>The user opened it to report something; the app keeps running.</summary>
    UserReport,
    /// <summary>An unexpected error just happened; the app quits when the window closes.</summary>
    Crash,
    /// <summary>The previous run ended with an error that could not be shown then.</summary>
    PreviousCrash,
}

/// <summary>
/// Shows the problem report and lets the user copy it or open a pre-filled GitHub issue. Nothing is sent without
/// the user doing it.
/// </summary>
public sealed partial class ProblemReportViewModel(
    ProblemReportKind kind, string report, string issueUrl, string? logsDirectory,
    IUrlLauncher launcher, IDesktopShell shell, Action close) : ObservableObject, ILocalizedPanel
{
    public ProblemReportKind Kind { get; } = kind;
    public string Report { get; } = report;
    public string IssueUrl { get; } = issueUrl;

    public string Title => Loc.Get(Kind switch
    {
        ProblemReportKind.Crash => "CrashTitle",
        ProblemReportKind.PreviousCrash => "PreviousCrashTitle",
        _ => "ReportTitle",
    });

    public string Message => Loc.Get(Kind switch
    {
        ProblemReportKind.Crash => "CrashText",
        ProblemReportKind.PreviousCrash => "PreviousCrashText",
        _ => "ReportText",
    });

    public string CloseText => Loc.Get(Kind == ProblemReportKind.Crash ? "QuitButton" : "CloseButton");

    public bool CanOpenLogs => logsDirectory is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Status))]
    private partial bool IsCopied { get; set; }

    /// <summary>Feedback after copying.</summary>
    public string? Status => IsCopied ? Loc.Get("ReportCopied") : null;

    public void RefreshTexts() => OnPropertyChanged(string.Empty);

    [RelayCommand]
    private async Task CopyAsync()
    {
        await shell.CopyAsync(Report);
        IsCopied = true;
    }

    [RelayCommand]
    private Task OpenIssueAsync() => launcher.OpenAsync(IssueUrl);

    /// <summary>Closes the panel, or after a crash the window, which quits the app.</summary>
    [RelayCommand]
    private void Close() => close();

    [RelayCommand]
    private Task OpenLogsAsync() => logsDirectory is null ? Task.CompletedTask : shell.OpenFolderAsync(logsDirectory);
}
