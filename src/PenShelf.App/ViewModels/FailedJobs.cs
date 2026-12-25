using PenShelf.Core.Pen;
using PenShelf.Core.Transfers;

namespace PenShelf.App.ViewModels;

/// <summary>
/// Transfers that failed, and sounds whose transfer was canceled. They wait until the user tries them again or lets them
/// go: a cable that came loose may have stopped a whole queue, and a sound that was just recorded exists nowhere else.
/// Used on the UI thread only.
/// </summary>
/// <param name="findPens">Connected pens that may be the one from before, the most likely first; see <see cref="PenWatcher.Find"/>.</param>
public sealed class FailedJobs(TransferQueue queue, Func<PenDrive, IReadOnlyList<PenDrive>> findPens)
{
    private readonly List<TransferJob> _jobs = [];
    /// <summary>The user wanted them again, but their pen was not connected.</summary>
    private readonly HashSet<TransferJob> _withoutPen = [];
    /// <summary>By the connections before and now.</summary>
    private readonly Dictionary<(long, long), Task<PenMatch>> _matches = [];
    /// <summary>The pen of that connection is this one now, or was later.</summary>
    private readonly Dictionary<long, PenDrive> _later = [];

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
            foreach (var earlier in _jobs.Where(j => j != job).ToList())
            {
                var match = MatchAsync(earlier.Pen, job.Pen) is { IsCompletedSuccessfully: true, Result: var known } ? known : PenMatch.Unreadable;
                if (match == PenMatch.Same && (waits ? earlier.IsSameAs(job) : earlier.IsDoneBy(job)) && earlier.Sound is null)
                {
                    if (waits) job.TakeOver(earlier);
                    Drop(earlier);
                }
                // Somebody has restored what is said to be missing. When there is nothing to recognize the pen by, that is enough to go by.
                else if (job is { State: TransferState.Done, Kind: TransferKind.Restore } && match is PenMatch.Same or PenMatch.Unknown && earlier.FindLost(job.Sources))
                    ForgetWhenNothingIsLost(earlier);
            }
        if (waits && !_jobs.Contains(job)) _jobs.Add(job);
        return waits;
    }

    /// <summary>
    /// The first answer counts: transfers may change the pen later. For the same reason it is compared with what it was like when it
    /// was connected the last time, as far as that is known, not with what it was like when the transfer failed.
    /// </summary>
    private async Task<PenMatch> MatchAsync(PenDrive before, PenDrive now)
    {
        before = Latest(before);
        if (before.IsSameAs(now)) return PenMatch.Same;
        var connections = (before.Connection, now.Connection);
        if (!_matches.TryGetValue(connections, out var answer))
        {
            if (!findPens(before).Any(now.IsSameAs)) return PenMatch.Another; // it was there at the same time
            answer = _matches[connections] = Task.Run(() => queue.Pens.Match(before, now));
        }
        var match = await answer;
        if (match == PenMatch.Unreadable) _matches.Remove(connections);
        if (match == PenMatch.Same) _later.TryAdd(before.Connection, now);
        return match;
    }

    /// <summary>The same pen as it was connected the last time.</summary>
    private PenDrive Latest(PenDrive pen)
    {
        while (_later.TryGetValue(pen.Connection, out var later)) pen = later;
        return pen;
    }

    private IReadOnlyList<PenDrive> Find(PenDrive pen) => findPens(Latest(pen));

    /// <summary>The connected pens have changed; looks whether any of those with a failure has come back.</summary>
    public void PensChanged()
    {
        foreach (var job in _jobs)
            foreach (var pen in Find(job.Pen)) _ = MatchAsync(job.Pen, pen);
        Changed?.Invoke();
    }

    /// <summary>
    /// Orders all of them again, as they were ordered the first time: the pen plays songs in the order in which they got to
    /// it. Those that cannot be ordered now stay.
    /// </summary>
    /// <param name="ask">Asks whether the transfer belongs to this pen, when nobody else can tell.</param>
    public async Task RetryAsync(Func<TransferJob, PenDrive, Task<bool>> ask)
    {
        var shown = _jobs.LastOrDefault();
        var pens = new Dictionary<long, PenDrive?>(); // by the connection on which it failed
        foreach (var job in _jobs.OrderBy(j => j.Number).ToList())
        {
            if (!pens.TryGetValue(job.Pen.Connection, out var pen)) pens[job.Pen.Connection] = pen = await FindPenAsync(job, ask);
            if (!_jobs.Contains(job)) continue; // closed meanwhile
            if (Find(job.Pen).Count == 0) _withoutPen.Add(job);
            // Only about the last one the user has read that the file is not the one from before.
            else if (pen is not null && queue.EnqueueAgain(job, pen, takesChanged: job == shown) is not null) Forget(job);
        }
    }

    /// <returns>Null when it is not connected, as far as the user knows.</returns>
    private async Task<PenDrive?> FindPenAsync(TransferJob job, Func<TransferJob, PenDrive, Task<bool>> ask)
    {
        if (await RecognizeAsync(job.Pen) is { } known) return known;
        foreach (var pen in Find(job.Pen))
        {
            bool IsThere() => Find(job.Pen).Any(pen.IsSameAs);
            if (!IsThere() || !await ask(job, pen)) continue;
            // The question says that it may be the wrong pen, so the user may have exchanged it before the answer.
            if (await RecognizeAsync(job.Pen) is { } right) return right;
            if (!IsThere()) return null;
            _later.TryAdd(Latest(job.Pen).Connection, pen);
            return pen;
        }
        return null;
    }

    /// <summary>The connected pen that certainly is the one from before.</summary>
    private async Task<PenDrive?> RecognizeAsync(PenDrive before)
    {
        foreach (var pen in Find(before))
            if (await MatchAsync(before, pen) == PenMatch.Same) return pen;
        return null;
    }

    /// <summary>It was to be tried again, but its pen is still not connected.</summary>
    public bool WaitsForPen(TransferJob job) => _withoutPen.Contains(job) && Find(job.Pen).Count == 0;

    /// <summary>
    /// The pen has been read. What was said to be missing may be there after all, because the cable came loose just before it
    /// was deleted, or somebody has restored it.
    /// </summary>
    public async Task LookForLostAsync(PenDrive pen, PenContent content)
    {
        var isFound = false;
        foreach (var job in _jobs.Where(j => j.HasLostOld).ToList())
        {
            if (await MatchAsync(job.Pen, pen) != PenMatch.Same || !_jobs.Contains(job) || !job.FindLost(content)) continue;
            isFound = true;
            ForgetWhenNothingIsLost(job);
        }
        if (isFound) Changed?.Invoke();
    }

    private void ForgetWhenNothingIsLost(TransferJob job)
    {
        if (job.State == TransferState.Canceled && job.Sound is null) Drop(job); // it waited only because of that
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
