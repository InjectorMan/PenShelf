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

    /// <summary>How far the download is, when it has begun before the pen is free; null otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNote))]
    public partial string? Note { get; set; }

    public bool HasNote => Note is not null;

    /// <summary>Name of the cancel button for screen readers.</summary>
    public string CancelName => Loc.Format("A11yCancelQueued", Title);

    [RelayCommand]
    private void Cancel() => canceled.Cancel(Job);

    public void RefreshTexts() => OnPropertyChanged(nameof(CancelName));
}
