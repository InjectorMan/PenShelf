using PenShelf.Core.Transfers;

namespace PenShelf.App.ViewModels;

/// <summary>
/// Waiting transfers the user has canceled. The queue only drops them when their turn comes, which may be minutes
/// later; until then the app treats them as gone. Used on the UI thread only.
/// </summary>
public sealed class CanceledJobs
{
    private readonly HashSet<TransferJob> _jobs = [];

    /// <summary>A waiting transfer was canceled; whatever lists them should do so without it.</summary>
    public event EventHandler? Changed;

    public void Cancel(TransferJob job)
    {
        _jobs.Add(job);
        job.Cancel();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public bool Contains(TransferJob job) => _jobs.Contains(job);

    public void Forget(TransferJob finished) => _jobs.Remove(finished);
}
