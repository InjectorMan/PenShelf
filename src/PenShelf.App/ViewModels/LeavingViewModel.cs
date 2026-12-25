using CommunityToolkit.Mvvm.ComponentModel;
using PenShelf.App.Localization;
using PenShelf.Core.Transfers;

namespace PenShelf.App.ViewModels;

/// <summary>
/// The way out of the app: asks before something the user would miss is lost, and lets the running transfer leave the pen
/// in order while the window is still there to say what is happening.
/// </summary>
public sealed partial class LeavingViewModel(TransferQueue transfers, FailedJobs failed, OverlayHost overlay) : ObservableObject
{
    /// <summary>How long the pen may be silent while the running transfer leaves it in order. One that does not answer must not hold the app.</summary>
    public static TimeSpan Patience { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>The last transfer is ending; the window takes no orders any more.</summary>
    [ObservableProperty]
    public partial bool IsLeaving { get; private set; }

    /// <summary>A recording is not on the pen yet and exists nowhere else.</summary>
    public bool HasUnsavedRecording =>
        IRecordingPanel.IsAnyUnsaved(overlay.Panel)
        || failed.All.Concat(transfers.Pending).Concat(transfers.Ended.Where(j => j.State != TransferState.Done))
            .Any(j => j.Sound is { IsOnlyCopy: true });

    /// <summary>Nothing would be lost, so there is nothing to ask about.</summary>
    public bool IsFree => transfers.Pending.Count == 0 && !HasUnsavedRecording;

    /// <returns>True when the app can end now; false when the user wants to stay, or has to learn something first.</returns>
    public async Task<bool> LeaveAsync()
    {
        if (IsLeaving) return false; // on the way out already
        var losses = new List<string>();
        if (transfers.Pending.Count is > 0 and var count) losses.Add(Loc.Format("LeaveTransfers", count));
        if (HasUnsavedRecording) losses.Add(Loc.Get("LeaveRecording"));
        if (losses.Count > 0 && !await overlay.ConfirmAsync(Loc.Get("LeaveTitle"), string.Join(' ', losses), Loc.Get("LeaveConfirm"), destructive: true))
            return false;
        IsLeaving = true;
        overlay.ClosePanel(); // turns the microphone off
        var known = failed.All.ToList();
        if (await transfers.StopAsync(Patience))
        {
            // A cable may have come loose even now. Then the window stays to say what is missing, and can be closed again.
            if (!failed.All.Concat(transfers.Ended).Except(known).Any(j => j.HasLostOld)) return true;
            IsLeaving = false;
        }
        else
        {
            IsLeaving = false;
            if (!transfers.Pending.Any(j => j.IsBetweenVersions)
                || await overlay.ConfirmAsync(Loc.Get("LeaveTitle"), Loc.Get("LeaveSilentPen"), Loc.Get("LeaveConfirm"), destructive: true))
                return true;
        }
        transfers.Resume();
        return false;
    }
}
