using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using PenShelf.App.Localization;
using PenShelf.App.Services;
using PenShelf.Core.Transfers;

namespace PenShelf.App.ViewModels;

/// <summary>
/// Offers a newer version of the app and installs it when the user agrees. Installing restarts the app, so it never
/// starts while the pen is being written to.
/// </summary>
public sealed partial class UpdateViewModel : ObservableObject, IDisposable
{
    private enum Problem { None, Failed, OtherInstance }

    private readonly IAppUpdater _updater;
    private readonly TransferQueue _transfers;
    private readonly OverlayHost _overlay;
    private readonly Action _exit;
    private readonly ILogger _log;
    private readonly CancellationTokenSource _closing = new();
    private int _refreshScheduled;
    private Problem _problem;
    private int _percent;

    /// <param name="exit">Closes the app the usual way; the new version is installed after that.</param>
    public UpdateViewModel(IAppUpdater updater, TransferQueue transfers, OverlayHost overlay, Action exit, ILogger log)
    {
        _updater = updater;
        _transfers = transfers;
        _overlay = overlay;
        _exit = exit;
        _log = log;
        _transfers.JobChanged += OnJobChanged;
    }

    /// <summary>The version on offer; null hides the button.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAvailable), nameof(ButtonText), nameof(StatusText), nameof(HasStatus))]
    [NotifyCanExecuteChangedFor(nameof(UpdateCommand))]
    public partial string? Version { get; private set; }

    /// <summary>From the confirmation until the app exits or the update fails.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ButtonText), nameof(StatusText), nameof(HasStatus))]
    [NotifyCanExecuteChangedFor(nameof(UpdateCommand))]
    public partial bool IsUpdating { get; private set; }

    /// <summary>The pen is being written to, or something waits for that.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(HasStatus))]
    [NotifyCanExecuteChangedFor(nameof(UpdateCommand))]
    public partial bool IsPenBusy { get; private set; }

    public bool IsAvailable => Version is not null;
    public bool IsError => _problem != Problem.None;

    public string ButtonText => IsUpdating
        ? Loc.Format("AppUpdateDownloading", _percent)
        : Loc.Format("AppUpdateButton", Version);

    /// <summary>Why the update cannot start or what went wrong; null when there is nothing to say.</summary>
    public string? StatusText => this switch
    {
        { IsAvailable: false } => null,
        { _problem: Problem.OtherInstance } => Loc.Get("AppUpdateOtherInstance"),
        { _problem: Problem.Failed } => Loc.Get("AppUpdateFailed"),
        { IsPenBusy: true, IsUpdating: false } => Loc.Format("AppUpdatePenBusy", Version),
        _ => null,
    };

    public bool HasStatus => StatusText is not null;

    /// <summary>Asks for a newer version; without the internet it only writes to the log.</summary>
    public async Task CheckAsync()
    {
        try
        {
            var ct = _closing.Token;
            Version = await Task.Run(() => _updater.CheckAsync(ct), ct);
        }
        catch (OperationCanceledException) when (_closing.IsCancellationRequested)
        {
            // The app is closing.
        }
        catch (Exception ex)
        {
            // Whatever is wrong with updating must not get in the way of working with the pen.
            _log.LogWarning(ex, "Looking for a newer version failed");
        }
    }

    private bool CanUpdate() => IsAvailable && !IsUpdating && !IsPenBusy;

    [RelayCommand(CanExecute = nameof(CanUpdate))]
    private async Task UpdateAsync()
    {
        SetProblem(Problem.None);
        if (!await _overlay.ConfirmAsync(Loc.Get("AppUpdateConfirmTitle"), Loc.Format("AppUpdateConfirmText", Version),
                Loc.Get("AppUpdateConfirmButton")))
            return;

        SetPercent(0);
        IsUpdating = true;
        try
        {
            var ct = _closing.Token;
            var progress = new Progress<int>(SetPercent);
            await Task.Run(() => _updater.DownloadAsync(progress, ct), ct);

            // The user may have started something meanwhile. From here to the exit nothing else runs on the UI
            // thread, so no new job can slip in.
            IsPenBusy = _transfers.Pending.Count > 0;
            if (IsPenBusy)
            {
                IsUpdating = false;
                return;
            }
            if (_updater.IsOtherInstanceRunning)
            {
                IsUpdating = false;
                SetProblem(Problem.OtherInstance);
                return;
            }
            _log.LogInformation("Closing to install version {Version}", Version);
            _updater.InstallAfterExit();
            _exit();
        }
        catch (OperationCanceledException) when (_closing.IsCancellationRequested)
        {
            // The app is closing.
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Updating to version {Version} failed", Version);
            IsUpdating = false;
            SetProblem(Problem.Failed);
        }
    }

    public void RefreshTexts()
    {
        OnPropertyChanged(nameof(ButtonText));
        OnPropertyChanged(nameof(StatusText));
    }

    private void SetPercent(int percent)
    {
        _percent = percent;
        OnPropertyChanged(nameof(ButtonText));
    }

    private void SetProblem(Problem problem)
    {
        _problem = problem;
        // Before the text, so that the narrator already treats it as an error.
        OnPropertyChanged(nameof(IsError));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(HasStatus));
    }

    private void OnJobChanged(object? sender, TransferJob job)
    {
        // Progress arrives every few KB; coalesce into one UI refresh at a time.
        if (Interlocked.Exchange(ref _refreshScheduled, 1) == 0)
            Dispatcher.UIThread.Post(() =>
            {
                Interlocked.Exchange(ref _refreshScheduled, 0);
                IsPenBusy = _transfers.Pending.Count > 0;
            }, DispatcherPriority.Background);
    }

    public void Dispose()
    {
        _transfers.JobChanged -= OnJobChanged;
        _closing.Cancel();
    }
}
