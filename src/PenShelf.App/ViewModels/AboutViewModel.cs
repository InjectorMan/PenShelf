using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PenShelf.App.Diagnostics;
using PenShelf.App.Localization;
using PenShelf.App.Services;

namespace PenShelf.App.ViewModels;

/// <summary>The About panel: the installed version, the check for a newer one, links and the problem report.</summary>
public sealed partial class AboutViewModel(
    UpdateViewModel update, string dataDirectory, IUrlLauncher launcher, IDesktopShell shell,
    Action reportProblem, Action close) : ObservableObject, ILocalizedPanel
{
    public UpdateViewModel Update { get; } = update;

    /// <summary>Built and given out by somebody else than the author, who must not be blamed for the changes.</summary>
    [ObservableProperty]
    public partial bool IsModified { get; set; } = AppLinks.IsModified;

    public string VersionText => Loc.Format("AboutVersion", SystemInfo.ReleaseVersion);

    public void RefreshTexts() => OnPropertyChanged(nameof(VersionText));

    [RelayCommand]
    private Task OpenReleasesAsync() => launcher.OpenAsync(AppLinks.Releases);

    [RelayCommand]
    private Task OpenProjectAsync() => launcher.OpenAsync(AppLinks.Project);

    [RelayCommand]
    private Task OpenAuthorAsync() => launcher.OpenAsync(AppLinks.Author);

    [RelayCommand]
    private Task OpenDataAsync() => shell.OpenFolderAsync(dataDirectory);

    /// <summary>Replaces this panel with the problem report.</summary>
    [RelayCommand]
    private void ReportProblem() => reportProblem();

    [RelayCommand]
    private void Close() => close();
}
