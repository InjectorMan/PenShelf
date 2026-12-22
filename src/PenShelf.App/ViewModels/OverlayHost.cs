using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace PenShelf.App.ViewModels;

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

    [RelayCommand]
    public void ClosePanel() => Panel = null;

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
    [RelayCommand]
    private void CloseTop()
    {
        if (Dialog is { } dialog) dialog.Cancel();
        else Panel = null;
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
