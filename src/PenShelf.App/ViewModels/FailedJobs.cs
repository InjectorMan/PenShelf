using PenShelf.Core.Pen;
using PenShelf.Core.Transfers;

namespace PenShelf.App.ViewModels;

/// <summary>
/// Transfers that failed, and sounds whose transfer was canceled. They wait until the user tries them again or lets them
/// go: a cable that came loose may have stopped a whole queue, and a sound that was just recorded exists nowhere else.
/// Used on the UI thread only.
/// </summary>
/// <param name="findPens">Connected pens that may be the one from before, see <see cref="PenWatcher.Find"/>.</param>
public sealed class FailedJobs(TransferQueue queue, Func<PenDrive, IReadOnlyList<PenDrive>> findPens)
{
    private readonly List<TransferJob> _jobs = [];
    /// <summary>The user wanted them again, but their pen was not connected.</summary>
    private readonly HashSet<TransferJob> _withoutPen = [];
    /// <summary>By the connections before and now.</summary>
    private readonly Dictionary<(long, long), Task<bool>> _isSamePen = [];

    /// <summary>In the order in which they ended.</summary>
    public IReadOnlyList<TransferJob> All => _jobs;

    /// <summary>The transfer is not going to be tried again, so nobody needs its local file any more.</summary>
    public event Action<TransferJob>? GivenUp;

    /// <summary>Something else is known about them than before.</summary>
    public event Action? Changed;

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
            foreach (var earlier in _jobs.Where(j => j.Sound is null && j != job && j.IsSameAs(job)
                         && IsSamePenAsync(j.Pen, job.Pen) is { IsCompletedSuccessfully: true, Result: true }).ToList())
            {
                if (waits) job.TakeOver(earlier);
                Drop(earlier);
            }
        if (waits && !_jobs.Contains(job)) _jobs.Add(job);
        return waits;
    }

    /// <summary>The first answer counts: transfers may change the pen later.</summary>
    private Task<bool> IsSamePenAsync(PenDrive before, PenDrive now)
    {
        if (before.IsSameAs(now)) return Task.FromResult(true);
        var connections = (before.Connection, now.Connection);
        if (_isSamePen.TryGetValue(connections, out var answer)) return answer;
        if (!findPens(before).Any(now.IsSameAs)) return Task.FromResult(false); // it was there at the same time
        return _isSamePen[connections] = Task.Run(() => queue.Pens.IsSame(before, now));
    }

    /// <summary>The connected pens have changed; looks whether any of those with a failure has come back.</summary>
    public void PensChanged()
    {
        foreach (var job in _jobs)
            foreach (var pen in findPens(job.Pen)) _ = IsSamePenAsync(job.Pen, pen);
        Changed?.Invoke();
    }

    /// <summary>
    /// Orders all of them again, as they were ordered the first time: the pen plays songs in the order in which they got to
    /// it. Those that cannot be ordered now stay.
    /// </summary>
    /// <param name="ask">Asks whether the connected pen is the right one, when nobody else can tell.</param>
    public async Task RetryAsync(Func<Task<bool>> ask)
    {
        var shown = _jobs.LastOrDefault();
        var pens = new Dictionary<long, PenDrive?>(); // by the connection on which it failed
        foreach (var job in _jobs.OrderBy(j => j.Number).ToList())
        {
            if (!pens.TryGetValue(job.Pen.Connection, out var pen)) pens[job.Pen.Connection] = pen = await FindPenAsync(job.Pen, ask);
            if (!_jobs.Contains(job)) continue; // closed meanwhile
            if (findPens(job.Pen).Count == 0) _withoutPen.Add(job);
            // Only about the last one the user has read that the file is not the one from before.
            else if (pen is not null && queue.EnqueueAgain(job, pen, takesChanged: job == shown) is not null) Forget(job);
        }
    }

    /// <returns>Null when it is not connected, as far as the user knows.</returns>
    private async Task<PenDrive?> FindPenAsync(PenDrive pen, Func<Task<bool>> ask)
    {
        var found = findPens(pen);
        foreach (var one in found)
            if (await IsSamePenAsync(pen, one)) return one;
        // It may have been unplugged before the answer.
        return found.Count > 0 && await ask() ? findPens(pen).FirstOrDefault(found[0].IsSameAs) : null;
    }

    /// <summary>It was to be tried again, but its pen is still not connected.</summary>
    public bool WaitsForPen(TransferJob job) => _withoutPen.Contains(job) && findPens(job.Pen).Count == 0;

    /// <summary>
    /// The pen has been read. What was said to be missing may be there after all, because the cable came loose just before it
    /// was deleted, or somebody has restored it.
    /// </summary>
    public async Task LookForLostAsync(PenDrive pen, PenContent content)
    {
        var isFound = false;
        foreach (var job in _jobs.Where(j => j.HasLostOld).ToList())
        {
            if (!await IsSamePenAsync(job.Pen, pen) || !_jobs.Contains(job) || !job.FindLost(content)) continue;
            isFound = true;
            if (job.State == TransferState.Canceled && job.Sound is null) Drop(job); // it waited only because of that
        }
        if (isFound) Changed?.Invoke();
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
        _withoutPen.Remove(job);
    }
}
