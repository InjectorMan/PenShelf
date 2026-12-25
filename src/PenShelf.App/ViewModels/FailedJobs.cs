using PenShelf.Core.Pen;
using PenShelf.Core.Transfers;

namespace PenShelf.App.ViewModels;

/// <summary>
/// Transfers that failed, and sounds whose transfer was canceled. They wait until the user tries them again or lets them
/// go: a cable that came loose may have stopped a whole queue, and a sound that was just recorded exists nowhere else.
/// Used on the UI thread only.
/// </summary>
public sealed class FailedJobs(TransferQueue queue, Func<IReadOnlyList<PenDrive>> pens)
{
    private readonly List<TransferJob> _jobs = [];
    /// <summary>Where the other pens were when the job ended.</summary>
    private readonly Dictionary<TransferJob, IReadOnlyList<string>> _others = [];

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
        if (!waits || _jobs.Contains(job)) return waits;
        _jobs.Add(job);
        _others[job] = pens().Select(p => p.Root).Where(r => r != job.Pen.Root).ToList();
        return true;
    }

    /// <summary>
    /// Orders all of them again, as they were ordered the first time: the pen plays songs in the order in which they got to
    /// it. Those that cannot be ordered now stay.
    /// </summary>
    public void Retry()
    {
        foreach (var job in _jobs.OrderBy(j => j.Number).ToList())
            if (PenFor(job) is { } pen && queue.EnqueueAgain(job, pen) is not null) Forget(job);
    }

    /// <summary>
    /// A pen that was unplugged may come back in another place. One that was connected all the time is another pen, and so is
    /// one of another size.
    /// </summary>
    /// <returns>Null when there is another pen in its place.</returns>
    private PenDrive? PenFor(TransferJob job)
    {
        var same = pens().Where(p => p.TotalBytes == job.Pen.TotalBytes).ToList();
        return same.Find(p => p.Root == job.Pen.Root) ?? same.Find(p => !_others[job].Contains(p.Root))
            ?? (pens().Any(p => p.Root == job.Pen.Root) ? null : job.Pen);
    }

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
        _others.Remove(job);
    }
}
