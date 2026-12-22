using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PenShelf.App.Localization;
using PenShelf.Core.Transfers;

namespace PenShelf.App.ViewModels;

/// <summary>One waiting transfer in the spread out stack of the sidebar.</summary>
public sealed partial class QueuedTransferViewModel(TransferJob job, CanceledJobs canceled) : ObservableObject
{
    public TransferJob Job { get; } = job;
    public string Title => Job.Title;

    /// <summary>Name of the cancel button for screen readers.</summary>
    public string CancelName => Loc.Format("A11yCancelQueued", Title);

    [RelayCommand]
    private void Cancel() => canceled.Cancel(Job);

    public void RefreshTexts() => OnPropertyChanged(nameof(CancelName));
}
