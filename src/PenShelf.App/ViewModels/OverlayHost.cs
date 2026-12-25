using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PenShelf.App.Localization;

namespace PenShelf.App.ViewModels;

/// <summary>A panel that may hold a recording which exists nowhere else.</summary>
public interface IRecordingPanel
{
    /// <summary>The recording would be lost with the panel.</summary>
    bool HasUnsavedRecording { get; }

    /// <summary>The panel that comes back when this one is closed.</summary>
    ObservableObject? Behind { get; }

    /// <summary>A recording in this panel, or in one behind it.</summary>
    static bool IsAnyUnsaved(ObservableObject? panel) =>
        panel is IRecordingPanel recording && (recording.HasUnsavedRecording || IsAnyUnsaved(recording.Behind));
}

/// <summary>A panel with texts it composes itself. On a Mac the language can be switched in the menu bar while it is open.</summary>
public interface ILocalizedPanel
{
    void RefreshTexts();
}

/// <summary>
/// Dialogs drawn inside the main window over its content (no extra OS windows): a panel such as the backup list,
/// and on top of it a confirmation. The transfer result stays visible and usable.
/// </summary>
public sealed partial class OverlayHost : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPanel), nameof(IsOpen))]
    public partial ObservableObject? Panel { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDialog), nameof(IsOpen))]
    public partial ConfirmDialogViewModel? Dialog { get; private set; }

    public bool HasPanel => Panel is not null;
    public bool HasDialog => Dialog is not null;
    public bool IsOpen => HasPanel || HasDialog;

    public void ShowPanel(ObservableObject panel) => Panel = panel;

    public void ClosePanel() => Panel = null;

    /// <summary>The user wants to close the panel; asks first when that would throw away a recording.</summary>
    public async Task LeavePanelAsync()
    {
        if (Panel is IRecordingPanel { HasUnsavedRecording: true }
            && !await ConfirmAsync(Loc.Get("RecordingLeaveTitle"),
                Loc.Get(Panel is IRecordingPanel { Behind: null } ? "RecordingLeaveText" : "RecordingLeaveTextBehind"),
                Loc.Get("RecordingLeaveConfirm"), destructive: true))
            return;
        // Not necessarily the panel from before the question: the recording may have ended by itself meanwhile, and then it is
        // in the panel that came after it.
        Panel = (Panel as IRecordingPanel)?.Behind;
    }

    /// <summary>Asks a yes/no question; completes with false when the user cancels or presses Esc.</summary>
    /// <param name="destructive">Something gets deleted: the confirming button is red.</param>
    public async Task<bool> ConfirmAsync(string title, string text, string confirmText, bool destructive = false)
    {
        Dialog?.Cancel();
        var dialog = new ConfirmDialogViewModel(title, text, confirmText, destructive);
        Dialog = dialog;
        var result = await dialog.Result;
        if (ReferenceEquals(Dialog, dialog)) Dialog = null;
        return result;
    }

    /// <summary>Ctrl+Enter, ⌘Enter: says yes to the question. Enter alone means the safe answer.</summary>
    [RelayCommand]
    private void ConfirmTop() => Dialog?.ConfirmCommand.Execute(null);

    /// <summary>Esc: closes the topmost layer.</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task CloseTopAsync()
    {
        if (Dialog is not { } dialog) return LeavePanelAsync();
        dialog.Cancel();
        return Task.CompletedTask;
    }
}

public sealed partial class ConfirmDialogViewModel(string title, string text, string confirmText, bool destructive)
    : ObservableObject
{
    private readonly TaskCompletionSource<bool> _result = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public string Title { get; } = title;
    public string Text { get; } = text;
    public string ConfirmText { get; } = confirmText;
    public bool IsDestructive { get; } = destructive;
    public Task<bool> Result => _result.Task;

    [RelayCommand]
    private void Confirm() => _result.TrySetResult(true);

    [RelayCommand]
    public void Cancel() => _result.TrySetResult(false);
}
