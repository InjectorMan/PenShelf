using PenShelf.Core.Pen;
using PenShelf.Core.Transfers;

namespace PenShelf.App.ViewModels;

/// <summary>
/// Transfers that failed, and sounds whose transfer was canceled. They wait until the user tries them again or lets them
/// go: a cable that came loose may have stopped a whole queue, and a sound that was just recorded exists nowhere else.
/// Used on the UI thread only.
/// </summary>
/// <param name="findPen">The pen as it is connected now, see <see cref="PenWatcher.Find"/>.</param>
public sealed class FailedJobs(TransferQueue queue, Func<PenDrive, PenDrive?> findPen)
{
    private readonly List<TransferJob> _jobs = [];
    /// <summary>The user wanted them again, but their pen was not connected.</summary>
    private readonly HashSet<TransferJob> _withoutPen = [];

    /// <summary>In the order in which they ended.</summary>
    public IReadOnlyList<TransferJob> All => _jobs;

    /// <summary>The transfer is not going to be tried again, so nobody needs its local file any more.</summary>
    public event Action<TransferJob>? GivenUp;

    /// <summary>
    /// Remembers the job when it has to wait here. An earlier failure of the same thing is told only once: it is over when the
    /// thing is done, and a new failure takes its place. Never a sound: another one for the same place does not say that the
    /// first one is not wanted any more, and it may be the only copy.
    /// </summary>
    /// <returns>Whether it waits.</returns>
    public bool Finished(TransferJob job)
    {
        // A canceled update that has lost the old version of the book is not over either.
        var waits = job.State == TransferState.Failed || job.State == TransferState.Canceled && (job.Sound is not null || job.HasLostOld);
        if (waits || job.State == TransferState.Done)
            foreach (var earlier in _jobs.Where(j => j.Sound is null && j != job && j.IsSameAs(job) && IsOnTheSamePen(j, job)).ToList())
            {
                if (waits) job.TakeOver(earlier);
                Drop(earlier);
            }
        if (waits && !_jobs.Contains(job)) _jobs.Add(job);
        return waits;
    }

    private bool IsOnTheSamePen(TransferJob earlier, TransferJob job) =>
        earlier.Pen.Connection == job.Pen.Connection || findPen(earlier.Pen)?.Connection == job.Pen.Connection;

    /// <summary>
    /// Orders all of them again, as they were ordered the first time: the pen plays songs in the order in which they got to
    /// it. Those that cannot be ordered now stay.
    /// </summary>
    public void Retry()
    {
        foreach (var job in _jobs.OrderBy(j => j.Number).ToList())
        {
            if (findPen(job.Pen) is not { } pen) _withoutPen.Add(job);
            else if (queue.EnqueueAgain(job, pen) is not null) Forget(job);
        }
    }

    /// <summary>It was to be tried again, but its pen is still not connected.</summary>
    public bool WaitsForPen(TransferJob job) => _withoutPen.Contains(job) && findPen(job.Pen) is null;

    public void GiveUp(IReadOnlyList<TransferJob> jobs)
    {
        foreach (var job in jobs.Where(_jobs.Contains).ToList()) Drop(job);
    }

    private void Drop(TransferJob job)
    {
        Forget(job);
        GivenUp?.Invoke(job);
    }

    private void Forget(TransferJob job)
    {
        _jobs.Remove(job);
        _withoutPen.Remove(job);
    }
}
