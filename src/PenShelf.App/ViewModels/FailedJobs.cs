using PenShelf.Core.Pen;
using PenShelf.Core.Transfers;

namespace PenShelf.App.ViewModels;

/// <summary>
/// Transfers that failed, and sounds whose transfer was canceled. They wait until the user tries them again or lets them
/// go: a cable that came loose may have stopped a whole queue, and a sound that was just recorded exists nowhere else.
/// Used on the UI thread only.
/// </summary>
public sealed class FailedJobs(TransferQueue queue, Func<PenDrive?> selectedPen)
{
    private readonly List<TransferJob> _jobs = [];

    /// <summary>In the order in which they ended.</summary>
    public IReadOnlyList<TransferJob> All => _jobs;

    /// <summary>The transfer is not going to be tried again, so nobody needs its local file any more.</summary>
    public event Action<TransferJob>? GivenUp;

    /// <summary>
    /// Remembers the job when it has to wait here, and forgets an earlier failure of the same thing. Never a sound: another
    /// one for the same place does not say that the first one is not wanted any more, and it may be the only copy.
    /// </summary>
    /// <returns>Whether it waits.</returns>
    public bool Finished(TransferJob job)
    {
        foreach (var earlier in _jobs.Where(j => j.Sound is null && j != job && j.IsSameAs(job)).ToList()) Drop(earlier);
        var waits = job.State == TransferState.Failed || job is { State: TransferState.Canceled, Sound: not null };
        if (waits && !_jobs.Contains(job)) _jobs.Add(job);
        return waits;
    }

    /// <summary>Orders all of them again; those that cannot be ordered now stay.</summary>
    public void Retry()
    {
        foreach (var job in _jobs.ToList())
            if (queue.EnqueueAgain(job, PenFor(job)) is not null) _jobs.Remove(job);
    }

    /// <summary>A pen that was unplugged may come back in another place.</summary>
    private PenDrive PenFor(TransferJob job) => Directory.Exists(job.Pen.Root) ? job.Pen : selectedPen() ?? job.Pen;

    public void GiveUp(IReadOnlyList<TransferJob> jobs)
    {
        foreach (var job in jobs.Where(_jobs.Contains).ToList()) Drop(job);
    }

    private void Drop(TransferJob job)
    {
        _jobs.Remove(job);
        GivenUp?.Invoke(job);
    }
}
