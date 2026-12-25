using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PenShelf.Core.Backups;
using PenShelf.Core.Catalog;
using PenShelf.Core.Library;
using PenShelf.Core.Pen;
using PenShelf.Core.Sounds;

namespace PenShelf.Core.Transfers;

public enum TransferKind
{
    /// <summary>Writes a catalog book to the pen; with <see cref="TransferJob.Replaces"/> it is an update.</summary>
    Upload,
    /// <summary>Backs up a pen file locally, then removes it from the pen.</summary>
    Delete,
    /// <summary>Writes a backup back to the pen.</summary>
    Restore,
    /// <summary>Writes a sound of the user's own; the one it replaces is backed up.</summary>
    Sound,
    /// <summary>Writes a name into a recording that is on the pen.</summary>
    Name,
}

public enum TransferState
{
    Queued,
    Downloading,
    Copying,
    Verifying,
    BackingUp,
    Deleting,
    /// <summary>The old version goes back to the pen after an update that failed or was canceled.</summary>
    PuttingBack,
    Done,
    Failed,
    Canceled,
}

public enum TransferError
{
    None,
    NoSpaceOnPen,
    NoSpaceLocal,
    /// <summary>The name belongs to a file nobody wanted to replace.</summary>
    NameConflict,
    /// <summary>There is another file than the one that should have been deleted, replaced or named.</summary>
    FileChanged,
    /// <summary>A download is not what the catalog says.</summary>
    Checksum,
    /// <summary>What was read back from the pen is not what was written.</summary>
    PenWrite,
    /// <summary>A backup is damaged or missing.</summary>
    BackupDamaged,
    /// <summary>A new backup is not the same as the file on the pen.</summary>
    BackupFailed,
    Download,
    PenGone,
    Other,
}

/// <summary>A file on the pen together with the name it is shown under (the matched book title or the file name).</summary>
/// <param name="Size">
/// What it had when the user decided about it. A file of another size is a different one, perhaps on another pen in the same
/// place, and is left alone. Null when it is not known.
/// </param>
public sealed record PenFileRef(string FileName, string Title, long? Size = null);

/// <summary>A prepared sound on this computer and where it belongs on the pen (see <c>PenSounds</c>).</summary>
public sealed record SoundFile(string LocalPath, string PenPath)
{
    /// <summary>It was recorded with the microphone and exists nowhere else.</summary>
    public bool IsOnlyCopy { get; init; }
}

/// <summary>One request for the pen: upload or update a book or a sound, delete a file, or restore a backup.</summary>
public sealed class TransferJob
{
    private readonly CancellationTokenSource _cts = new();
    private readonly List<BackupEntry> _backups = [];

    internal TransferJob(TransferKind kind, PenDrive pen, string title, long totalBytes)
    {
        Kind = kind;
        Pen = pen;
        Title = title;
        TotalBytes = totalBytes;
    }

    public TransferKind Kind { get; }
    public PenDrive Pen { get; }
    /// <summary>Grows with every job, so that they can be ordered again in the same order.</summary>
    public long Number { get; internal set; }
    /// <summary>What the bottom bar shows: the book title, or the title of the file being deleted or restored.</summary>
    public string Title { get; }

    /// <summary>The book being uploaded (<see cref="TransferKind.Upload"/> only).</summary>
    public Book? Book { get; private init; }
    /// <summary>Older files that are removed once the new version of the book, the sound or the backup is on the pen.</summary>
    public IReadOnlyList<PenFileRef> Replaces { get; private init; } = [];
    /// <summary>The file to delete, or the recording to name.</summary>
    public PenFileRef? Target { get; private init; }
    /// <summary>The backup to write back (<see cref="TransferKind.Restore"/> only).</summary>
    public BackupEntry? Source { get; private init; }
    /// <summary>The sound to write (<see cref="TransferKind.Sound"/> only).</summary>
    public SoundFile? Sound { get; private init; }
    /// <summary>The new name (<see cref="TransferKind.Name"/> only); empty to remove the old one.</summary>
    public string? NewName { get; private init; }

    /// <summary>
    /// What an earlier attempt had removed from the pen and could not put back. Once this job gets to the pen, it is among its
    /// own <see cref="Backups"/>.
    /// </summary>
    internal IReadOnlyList<BackupEntry> Lost { get; private set; } = [];
    /// <summary>The backup is written under this name, when it is not the original one.</summary>
    public string? NewFileName { get; private init; }
    /// <summary>Files that this job has already written, not those that were there before.</summary>
    internal List<string> Written { get; } = [];

    /// <summary>Backups taken by this job, in order; restoring them undoes the job.</summary>
    public IReadOnlyList<BackupEntry> Backups
    {
        get { lock (_backups) return _backups.ToList(); }
    }

    public TransferState State { get; internal set; } = TransferState.Queued;
    /// <summary>
    /// The job still waits, but its book is being downloaded or is here already: <see cref="PhaseBytes"/> of
    /// <see cref="TotalBytes"/> say how much of it.
    /// </summary>
    public bool IsAhead { get => field && State == TransferState.Queued; internal set; }
    /// <summary>Bytes done in the current phase out of <see cref="TotalBytes"/>.</summary>
    public long PhaseBytes { get; internal set; }
    /// <summary>Size of the current phase.</summary>
    public long TotalBytes { get; internal set; }
    /// <summary>True when every file was already on the pen and nothing had to be written.</summary>
    public bool AlreadyPresent { get; internal set; }
    public TransferError Error { get; internal set; }
    public Exception? Exception { get; internal set; }

    public bool IsFinished => State is TransferState.Done or TransferState.Failed or TransferState.Canceled;
    public bool IsRunning => !IsFinished && State != TransferState.Queued;
    /// <summary>Its turn has come; one that ends before that has done nothing at all.</summary>
    public bool HasStarted { get; internal set; }
    /// <summary>Its turn is still to come, and nobody has canceled it.</summary>
    internal bool IsWaiting => State == TransferState.Queued && !_cts.IsCancellationRequested;

    /// <summary>A finished delete or update that removed files from the pen; restoring the backups reverts it.</summary>
    public bool CanUndo => State == TransferState.Done && Kind != TransferKind.Restore && Backups.Count > 0;

    /// <summary>The same thing to be done with the same book or file, only ordered another time, perhaps on another pen.</summary>
    public bool IsSameAs(TransferJob other) =>
        (Kind, Book?.Key, Source?.Id) == (other.Kind, other.Book?.Key, other.Source?.Id)
        && string.Equals(Target?.FileName ?? Sound?.PenPath, other.Target?.FileName ?? other.Sound?.PenPath,
            StringComparison.OrdinalIgnoreCase);

    internal CancellationToken Token => _cts.Token;

    /// <summary>One that waits leaves the queue at once, the running one ends in a moment.</summary>
    public void Cancel() => _cts.Cancel();

    /// <summary>Why the job had to stop, when it was not the user who wanted it.</summary>
    internal Exception? Interruption { get; private set; }

    internal void Interrupt(Exception reason)
    {
        Interruption = reason;
        _cts.Cancel();
    }

    /// <summary>The job began to write to the pen or to remove something from it.</summary>
    internal bool HasTouchedPen { get; set; }
    /// <summary>The pen has to be read again: something is different there, perhaps also after a failure.</summary>
    public bool HasChangedPen => HasTouchedPen && (!AlreadyPresent || Backups.Count > 0)
        || Error is TransferError.FileChanged or TransferError.NameConflict;

    /// <summary>
    /// What had to go away for the new version could not be put back when this job failed, or an earlier attempt whose work it
    /// goes on with. Until somebody restores it, it is only among the backups.
    /// </summary>
    public bool HasLostOld { get; internal set; }

    /// <summary>It has taken something away from the pen, and what is to come instead is not there yet.</summary>
    public bool IsBetweenVersions => !IsFinished && Replaces.Count > 0 && Backups.Count > 0;

    /// <summary>What was lost, for the next attempt.</summary>
    internal IReadOnlyList<BackupEntry> AllLost => HasLostOld ? Latest(Backups.Concat(Lost)) : [];

    /// <summary>Several attempts may have a copy of the same file each; the one that was made last is what was there.</summary>
    private static IReadOnlyList<BackupEntry> Latest(IEnumerable<BackupEntry> backups) =>
        backups.DistinctBy(b => b.FileName, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>This failure is told instead of an earlier one of the same thing, so it has to tell also what that one lost.</summary>
    public void TakeOver(TransferJob earlier)
    {
        if (!earlier.HasLostOld) return;
        Lost = Latest(Lost.Concat(earlier.AllLost));
        HasLostOld = true;
    }

    /// <summary>The pen has been read, and everything that was said to be missing is there.</summary>
    /// <returns>Whether it is so.</returns>
    public bool FindLost(PenContent content)
    {
        var files = content.Files.Select(f => (f.Name, f.Size)).Concat(content.Sounds.Select(s => (Name: s.Path, s.Size))).ToList();
        bool IsThere(BackupEntry lost) => files.Any(f => f.Size == lost.Size && string.Equals(f.Name, lost.FileName, StringComparison.OrdinalIgnoreCase));
        if (!HasLostOld || !AllLost.All(IsThere)) return false;
        (HasLostOld, Lost) = (false, []);
        return true;
    }

    internal void AddBackup(BackupEntry entry)
    {
        lock (_backups) _backups.Add(entry);
    }

    /// <summary>The file is still on the pen, so nothing needs the copy any more.</summary>
    internal void ForgetBackup(BackupEntry entry)
    {
        lock (_backups) _backups.Remove(entry);
    }

    internal static TransferJob ForUpload(Book book, PenDrive pen, IReadOnlyList<PenFileRef> replaces, IReadOnlyList<BackupEntry> lost) =>
        new(TransferKind.Upload, pen, book.Title, book.TotalSize) { Book = book, Replaces = replaces, Lost = lost, HasLostOld = lost.Count > 0 };

    internal static TransferJob ForDelete(PenDrive pen, PenFileRef file, long size) =>
        new(TransferKind.Delete, pen, file.Title, size) { Target = file };

    internal static TransferJob ForSound(PenDrive pen, SoundFile sound, string title, IReadOnlyList<PenFileRef> replaces, IReadOnlyList<BackupEntry> lost) =>
        new(TransferKind.Sound, pen, title, SizeOf(sound.LocalPath)) { Sound = sound, Replaces = replaces, Lost = lost, HasLostOld = lost.Count > 0 };

    internal static TransferJob ForName(PenDrive pen, PenFileRef file, string name, string title, long size) =>
        new(TransferKind.Name, pen, title, size) { Target = file, NewName = name };

    private static long SizeOf(string path) => new FileInfo(path) is { Exists: true } file ? file.Length : 0;

    internal static TransferJob ForRestore(PenDrive pen, BackupEntry backup, string? newFileName, IReadOnlyList<PenFileRef> replaces, IReadOnlyList<BackupEntry> lost) =>
        new(TransferKind.Restore, pen, backup.Title, backup.Size)
            { Source = backup, NewFileName = newFileName, Replaces = replaces, Lost = lost, HasLostOld = lost.Count > 0 };
}

/// <summary>
/// Runs pen jobs strictly one after another: neither the pen (slow USB flash) nor the download server
/// should be hit by parallel transfers, and a delete must never race an upload of the same file. While a job works with
/// the pen, the next book is already being downloaded, so that the pen does not wait for it later; see
/// <see cref="DownloadAhead"/>.
/// </summary>
public sealed class TransferQueue : IAsyncDisposable
{
    private readonly IBookDownloader _downloader;
    private readonly IPenFileWriter _writer;
    private readonly BackupStore? _backups;
    private readonly Channel<TransferJob> _channel = Channel.CreateUnbounded<TransferJob>(new() { SingleReader = true });
    private readonly List<TransferJob> _pending = [];
    private readonly Lock _lock = new();
    private readonly Task _worker;
    private readonly ILogger _log;
    /// <summary>The running job is done with downloading, if it had to at all.</summary>
    private bool _lineIsFree;
    /// <summary>Completes when the running job is over.</summary>
    private TaskCompletionSource _running = new();
    private long _lastNumber;
    /// <summary>The app is ending, nothing new begins.</summary>
    private bool _isStopped;
    /// <summary>When the running job got on the last time.</summary>
    private long _lastSign = Stopwatch.GetTimestamp();
    private readonly List<TransferJob> _ended = [];
    /// <summary>Null until somebody tells which pens are connected.</summary>
    private HashSet<long>? _connections;
    /// <summary>The last job whose book was downloaded before its turn, and the end of that work.</summary>
    private (TransferJob Job, Task Work)? _ahead;

    /// <param name="backups">Required for deleting, updating and restoring; plain uploads work without it.</param>
    public TransferQueue(IBookDownloader downloader, IPenFileWriter writer, BackupStore? backups = null,
        ILogger? logger = null)
    {
        _log = logger ?? NullLogger.Instance;
        _downloader = downloader;
        _writer = writer;
        _backups = backups;
        if (backups is not null) backups.IsNeeded = NeedsBackup;
        _worker = Task.Run(RunAsync);
    }

    /// <summary>
    /// Raised whenever a job changes state or progress: on a worker thread, or on the thread that orders or cancels it.
    /// </summary>
    public event EventHandler<TransferJob>? JobChanged;

    /// <summary>
    /// Raised on another worker thread while the book of a waiting job is downloaded (<see cref="TransferJob.IsAhead"/>).
    /// </summary>
    public event EventHandler<TransferJob>? AheadChanged;

    /// <summary>Queued and running jobs, in order.</summary>
    public IReadOnlyList<TransferJob> Pending
    {
        get { lock (_lock) return _pending.ToList(); }
    }

    /// <summary>What was on the pens when something was being done with them.</summary>
    public PenMemory Pens { get; } = new();

    /// <summary>Jobs that are over, but nobody has looked at how they ended.</summary>
    public IReadOnlyList<TransferJob> Ended
    {
        get { lock (_lock) return _ended.ToList(); }
    }

    /// <summary>The same, and from now on they are up to the caller.</summary>
    public IReadOnlyList<TransferJob> TakeEnded()
    {
        lock (_lock)
        {
            var ended = _ended.ToList();
            _ended.Clear();
            return ended;
        }
    }

    public bool IsPending(string bookKey, PenDrive pen)
    {
        lock (_lock) return _pending.Any(j => j.Book?.Key == bookKey && j.Pen.IsSameAs(pen));
    }

    /// <summary>True while a job that removes or writes <paramref name="fileName"/> on the pen waits or runs.</summary>
    public bool IsFilePending(string fileName, PenDrive pen)
    {
        lock (_lock)
            return _pending.Any(j => j.Pen.IsSameAs(pen) && TouchedFiles(j)
                .Contains(fileName, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>A job is going to read the backup, or may have to put it back; it must not be deleted now.</summary>
    public bool NeedsBackup(string id)
    {
        lock (_lock) return _pending.Any(j => j.Source?.Id == id || j.Backups.Concat(j.Lost).Any(b => b.Id == id));
    }

    private static IEnumerable<string> TouchedFiles(TransferJob job) => job.Kind switch
    {
        TransferKind.Delete or TransferKind.Name => [job.Target!.FileName],
        TransferKind.Restore => [job.NewFileName ?? job.Source!.FileName, .. job.Replaces.Select(r => r.FileName)],
        TransferKind.Sound => [job.Sound!.PenPath, .. job.Replaces.Select(r => r.FileName)],
        _ => [.. job.Book!.Files.Select(f => f.FileName), .. job.Replaces.Select(r => r.FileName)],
    };

    /// <summary>
    /// Adds an upload; returns null when the same book is already waiting for the same pen. Files in
    /// <paramref name="replaces"/> (older versions) are backed up and removed once the new version is verified.
    /// </summary>
    public TransferJob? Enqueue(Book book, PenDrive pen, IReadOnlyList<PenFileRef>? replaces = null) => Enqueue(book, pen, replaces, []);

    private TransferJob? Enqueue(Book book, PenDrive pen, IReadOnlyList<PenFileRef>? replaces, IReadOnlyList<BackupEntry> lost)
    {
        if (replaces is { Count: > 0 }) RequireBackups();
        return Add(TransferJob.ForUpload(book, pen, replaces ?? [], lost),
            j => j.Book?.Key == book.Key && j.Pen.IsSameAs(pen));
    }

    /// <summary>Backs the file up and deletes it from the pen; null when it is already waiting for that.</summary>
    public TransferJob? EnqueueDelete(PenDrive pen, PenFileRef file, long size)
    {
        RequireBackups();
        return Add(TransferJob.ForDelete(pen, file, size), j => j.Kind == TransferKind.Delete &&
            j.Pen.IsSameAs(pen) && string.Equals(j.Target!.FileName, file.FileName, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Writes a prepared sound to the pen; null when something already waits to be done with the file. What was there
    /// (<paramref name="replaces"/>) is backed up first. The local file must stay until the job is finished.
    /// </summary>
    public TransferJob? EnqueueSound(PenDrive pen, SoundFile sound, string title, PenFileRef? replaces = null) =>
        EnqueueSound(pen, sound, title, replaces is null ? [] : [replaces], []);

    private TransferJob? EnqueueSound(PenDrive pen, SoundFile sound, string title, IReadOnlyList<PenFileRef> replaces, IReadOnlyList<BackupEntry> lost)
    {
        if (replaces.Count > 0) RequireBackups();
        return Add(TransferJob.ForSound(pen, sound, title, replaces, lost),
            j => j.Pen.IsSameAs(pen) && TouchedFiles(j).Contains(sound.PenPath, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Writes a name into a recording on the pen; null when something already waits to be done with it.
    /// </summary>
    /// <param name="file">The recording and what it was called until now.</param>
    /// <param name="title">What the transfer is called, with the number of the sticker.</param>
    public TransferJob? EnqueueName(PenDrive pen, PenFileRef file, string name, string title, long size)
    {
        RequireBackups();
        return Add(TransferJob.ForName(pen, file, name, title, size),
            j => j.Pen.IsSameAs(pen) && TouchedFiles(j).Contains(file.FileName, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Writes a backup back to the pen; null when it is already waiting, or something else with a file of that name.
    /// </summary>
    /// <param name="replaces">
    /// What goes away for it, with a backup of its own: the version that once took its place, or whatever has the name now.
    /// </param>
    /// <param name="newFileName">Another name than the original one, which belongs to something else now.</param>
    public TransferJob? EnqueueRestore(PenDrive pen, BackupEntry backup, IReadOnlyList<PenFileRef>? replaces = null, string? newFileName = null) =>
        EnqueueRestore(pen, backup, newFileName, replaces ?? [], []);

    private TransferJob? EnqueueRestore(PenDrive pen, BackupEntry backup, string? newFileName, IReadOnlyList<PenFileRef> replaces, IReadOnlyList<BackupEntry> lost)
    {
        RequireBackups();
        var job = TransferJob.ForRestore(pen, backup, newFileName, replaces, lost);
        return Add(job, j => j.Pen.IsSameAs(pen)
            && (j.Source?.Id == backup.Id || j.Kind != TransferKind.Delete && TouchedFiles(j).Intersect(TouchedFiles(job), StringComparer.OrdinalIgnoreCase).Any()));
    }

    /// <summary>
    /// Reverts a finished deletion or update: everything it has removed goes back to the pen, and what it has written makes way
    /// for that, with a backup of its own. Every file is one job, so that the pen always has the old version or the new one.
    /// </summary>
    /// <returns>False when nothing was ordered, because something else is going to be done with one of the files.</returns>
    public bool EnqueueUndo(TransferJob done)
    {
        if (!done.CanUndo) return false;
        PenFileRef Ref(string name) => new(name, done.Title, done.Book?.Files.FirstOrDefault(f => IsSameFile(f.FileName, name))?.Size);
        // The old file that has the name of a new one goes first and takes its place.
        var old = done.Backups.OrderByDescending(b => done.Written.Any(name => IsSameFile(name, b.FileName))).ToList();
        lock (_lock)
        {
            if (_pending.Any(j => j.Kind != TransferKind.Delete && j.Pen.IsSameAs(done.Pen)
                    && TouchedFiles(j).Any(name => old.Any(b => IsSameFile(b.FileName, name)) || done.Written.Any(w => IsSameFile(w, name)))))
                return false;
        }
        // New files without such an old one go away with the first of them.
        var others = done.Written.Where(name => !old.Any(b => IsSameFile(b.FileName, name))).ToList();
        foreach (var backup in old)
        {
            EnqueueRestore(done.Pen, backup, done.Written.Where(name => IsSameFile(name, backup.FileName)).Concat(others).Select(Ref).ToList());
            others = [];
        }
        return true;
    }

    /// <summary>Orders a job that failed once more; null when the same or something in its way already waits.</summary>
    /// <param name="pen">The pen may be in another place now than it was the first time.</param>
    /// <param name="takesChanged">
    /// The user knows that the file on the pen is not the one from before (<see cref="TransferError.FileChanged"/>), and wants
    /// it replaced or deleted all the same.
    /// </param>
    public TransferJob? EnqueueAgain(TransferJob failed, PenDrive pen, bool takesChanged = false)
    {
        // Otherwise nobody would know that the old version has to come back when this attempt fails, too.
        var lost = failed.AllLost;
        var replaces = failed.Replaces.Select(Now).ToList();
        return failed.Kind switch
        {
            TransferKind.Upload => Enqueue(failed.Book!, pen, replaces, lost),
            TransferKind.Delete => EnqueueDelete(pen, Now(failed.Target!), failed.TotalBytes),
            TransferKind.Restore => EnqueueRestore(pen, failed.Source!, failed.NewFileName, replaces, lost),
            TransferKind.Sound => EnqueueSound(pen, failed.Sound!, failed.Title, replaces, lost),
            _ => EnqueueName(pen, Now(failed.Target!), failed.NewName!, failed.Title, failed.TotalBytes),
        };

        PenFileRef Now(PenFileRef file) => takesChanged && failed.Error == TransferError.FileChanged ? file with { Size = null } : file;
    }

    private void RequireBackups()
    {
        if (_backups is null) throw new InvalidOperationException("The queue was created without a backup store.");
    }

    private TransferJob? Add(TransferJob job, Func<TransferJob, bool> duplicate)
    {
        lock (_lock)
        {
            if (_isStopped || _pending.Any(duplicate)) return null;
            job.Number = ++_lastNumber;
            _pending.Add(job);
        }
        job.Token.Register(() => Drop(job));
        // Announce the queued job before the worker can pick it up, so observers see the states in order.
        JobChanged?.Invoke(this, job);
        _channel.Writer.TryWrite(job);
        DownloadAhead();
        bool isGone;
        lock (_lock) isGone = _connections?.Contains(job.Pen.Connection) == false;
        if (isGone) EndWithoutPen(job); // just now
        return job;
    }

    /// <summary>
    /// Takes a job out of the queue before its turn. Left there until the worker gets to it, which may take minutes, it
    /// would be in the way of the same thing ordered again. Does nothing with a job that has started.
    /// </summary>
    private void Drop(TransferJob job)
    {
        lock (_lock)
        {
            if (job.HasStarted || !_pending.Remove(job)) return;
            Stopped(job);
            _ended.Add(job);
        }
        JobChanged?.Invoke(this, job);
    }

    /// <summary>
    /// Ends the jobs of pens that are not connected any more. Each would fail by itself only when its turn comes, and
    /// another pen or disk may be in the same place by then.
    /// </summary>
    public void EndWithoutPen(IEnumerable<PenDrive> connected)
    {
        var there = connected.Select(p => p.Connection).ToHashSet();
        lock (_lock) _connections = there;
        foreach (var job in Pending.Reverse())
            if (!there.Contains(job.Pen.Connection)) EndWithoutPen(job);
    }

    private static void EndWithoutPen(TransferJob job) => job.Interrupt(new PenUnavailableException($"Pen '{job.Pen.Root}' was disconnected."));

    public void CancelAll()
    {
        // The last one first: otherwise the next one would start for the moment before it is canceled too.
        foreach (var job in Pending.Reverse()) job.Cancel();
    }

    /// <summary>
    /// Cancels everything for good and waits until the running job has left the pen in order. That may take minutes: a big book
    /// has to go back to a slow pen.
    /// </summary>
    /// <param name="patience">How long the pen may be silent before it is given up.</param>
    /// <returns>False when the pen does not answer any more.</returns>
    public async Task<bool> StopAsync(TimeSpan patience)
    {
        lock (_lock)
        {
            if (!_isStopped) Interlocked.Exchange(ref _lastSign, Stopwatch.GetTimestamp()); // it may have been slow until now
            _isStopped = true;
        }
        CancelAll();
        Task running;
        lock (_lock) running = _pending.Count > 0 ? _running.Task : Task.CompletedTask;
        while (!running.IsCompleted)
        {
            var left = patience - Stopwatch.GetElapsedTime(Interlocked.Read(ref _lastSign));
            if (left <= TimeSpan.Zero) return false;
            await Task.WhenAny(running, Task.Delay(left)).ConfigureAwait(false);
        }
        return true;
    }

    /// <summary>The app goes on after all; the queue takes orders again.</summary>
    public void Resume()
    {
        lock (_lock) _isStopped = false;
    }

    private async Task RunAsync()
    {
        await foreach (var job in _channel.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            lock (_lock)
            {
                if (job.IsFinished) continue; // it left the queue before its turn
                job.HasStarted = true;
                Interlocked.Exchange(ref _lastSign, Stopwatch.GetTimestamp());
                _running = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            await ProcessAsync(job).ConfigureAwait(false);
            lock (_lock)
            {
                _pending.Remove(job);
                _ended.Add(job);
                _lineIsFree = false;
            }
            JobChanged?.Invoke(this, job);
            _running.SetResult();
        }
    }

    /// <summary>
    /// Starts downloading the next book when the running job only needs the pen from now on. Always just one book, and
    /// never two downloads at the same time. What goes wrong here is not told: the job tries again when its turn comes.
    /// </summary>
    private void DownloadAhead()
    {
        lock (_lock)
        {
            if (!_lineIsFree || _ahead is { Job.IsWaiting: true }) return;
            if (_pending.Find(j => j.Kind == TransferKind.Upload && j.IsWaiting) is not { } next) return;
            // One that was canceled may need a moment to end.
            var before = _ahead?.Work ?? Task.CompletedTask;
            _ahead = (next, Task.Run(() => DownloadAheadAsync(next, before)));
            next.Token.Register(DownloadAhead); // canceled: another one can take its place
        }
    }

    private async Task DownloadAheadAsync(TransferJob job, Task before)
    {
        await before.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        try
        {
            job.Token.ThrowIfCancellationRequested();
            job.IsAhead = true;
            AheadChanged?.Invoke(this, job);
            await GetFilesAsync(job, bytes =>
            {
                job.PhaseBytes = bytes;
                // Its turn may have come meanwhile.
                (job.State == TransferState.Queued ? AheadChanged : JobChanged)?.Invoke(this, job);
            }, job.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            job.IsAhead = false;
            job.PhaseBytes = 0;
            if (!job.Token.IsCancellationRequested)
                _log.LogWarning(ex, "{Title} could not be downloaded ahead; trying again later", job.Title);
            AheadChanged?.Invoke(this, job);
        }
    }

    /// <summary>The job works only with the pen from now on.</summary>
    private void UsePen()
    {
        lock (_lock) _lineIsFree = true;
        DownloadAhead();
    }

    private async Task ProcessAsync(TransferJob job)
    {
        var ct = job.Token;
        try
        {
            ct.ThrowIfCancellationRequested();
            // Nothing can be done without the pen, and there is no need to download the rest of the queue for it.
            if (!Directory.Exists(job.Pen.Root)) throw new PenUnavailableException($"Pen '{job.Pen.Root}' is not connected.");
            Pens.Remember(job.Pen, TouchedFiles(job));
            _writer.RemoveLeftovers(job.Pen.Root);
            if (job.Kind != TransferKind.Upload) UsePen();
            switch (job.Kind)
            {
                case TransferKind.Upload:
                    await UploadAsync(job, ct).ConfigureAwait(false);
                    break;
                case TransferKind.Delete:
                    await BackUpAndDeleteAsync(job, job.Target!, BackupReason.Deleted, ct).ConfigureAwait(false);
                    break;
                case TransferKind.Restore:
                    await RestoreAsync(job, ct).ConfigureAwait(false);
                    break;
                case TransferKind.Name:
                    await NameAsync(job, ct).ConfigureAwait(false);
                    break;
                case TransferKind.Sound:
                    await CheckRoomAsync(job, [(job.Sound!.PenPath, new FileInfo(job.Sound.LocalPath).Length)], ct).ConfigureAwait(false);
                    await ReplaceAsync(job, token => WriteSoundAsync(job, token), ct).ConfigureAwait(false);
                    break;
            }
            job.State = TransferState.Done;
            _log.LogInformation("{Kind} of {Title} on '{Pen}' done", job.Kind, NameForLog(job), job.Pen.Root);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            Stopped(job);
        }
        catch (Exception ex)
        {
            Failed(job, await IsPenGoneAsync(job, ex).ConfigureAwait(false)
                ? new PenUnavailableException($"Pen '{job.Pen.Root}' was disconnected.", ex) : ex);
        }
    }

    /// <summary>How long a disk that has been unplugged may still seem to be there.</summary>
    public static TimeSpan LeavingTime { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>The system needs a moment to notice that a pen is gone, and till then it only says that it cannot read or write.</summary>
    private static async Task<bool> IsPenGoneAsync(TransferJob job, Exception ex)
    {
        if (ErrorOf(ex) != TransferError.Other || ex is not (IOException or UnauthorizedAccessException)) return false;
        for (var since = Stopwatch.GetTimestamp(); ;)
        {
            if (job.Interruption is not null || !Directory.Exists(job.Pen.Root)) return true;
            if (Stopwatch.GetElapsedTime(since) > LeavingTime) return false;
            await Task.Delay(50).ConfigureAwait(false);
        }
    }

    /// <summary>Somebody else ended the job: the user, or the pen that is gone.</summary>
    private void Stopped(TransferJob job)
    {
        if (job.Interruption is { } reason)
        {
            Failed(job, reason);
            return;
        }
        job.State = TransferState.Canceled;
        _log.LogInformation("{Kind} of {Title} on '{Pen}' canceled", job.Kind, NameForLog(job), job.Pen.Root);
    }

    private void Failed(TransferJob job, Exception ex)
    {
        job.Exception = ex;
        job.Error = ErrorOf(ex);
        job.State = TransferState.Failed;
        _log.LogError(ex, "{Kind} of {Title} on '{Pen}' failed ({Error})", job.Kind, NameForLog(job), job.Pen.Root,
            job.Error);
    }

    private static TransferError ErrorOf(Exception ex) => ex switch
    {
        InsufficientSpaceException { OnPen: true } => TransferError.NoSpaceOnPen,
        InsufficientSpaceException => TransferError.NoSpaceLocal,
        NameConflictException => TransferError.NameConflict,
        FileChangedException => TransferError.FileChanged,
        ChecksumMismatchException mismatch => mismatch.Error,
        DownloadFailedException => TransferError.Download,
        PenUnavailableException => TransferError.PenGone,
        _ => TransferError.Other,
    };

    /// <summary>
    /// The log may be sent with a problem report, so it must not tell what the user calls their own sounds. The file of
    /// a song is named after its title; the errors of the system contain it too, but there the log of the app hides it.
    /// </summary>
    private static string NameForLog(TransferJob job)
    {
        var path = job.Sound?.PenPath ?? job.Target?.FileName ?? job.Source?.FileName;
        return path is null || !PenSounds.IsSafePath(path) ? job.Title : PenSounds.StickerOf(path) is null ? "a song" : path;
    }

    /// <summary>Downloads the whole book before it touches the pen.</summary>
    private async Task UploadAsync(TransferJob job, CancellationToken ct)
    {
        await CheckRoomAsync(job, job.Book!.Files.Select(f => (f.FileName, f.Size ?? 0)), ct).ConfigureAwait(false);
        var files = await DownloadAsync(job, ct).ConfigureAwait(false);
        UsePen();
        await ReplaceAsync(job, token => WriteBookAsync(job, files, token), ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Writes the new version while the old one is still on the pen; they are swapped only when the new one is complete and
    /// verified, see <see cref="WayFor"/>. A failure or a cancellation until then leaves the pen as it was. When there is no
    /// room for both, the old files go first and come back if the write fails.
    /// </summary>
    private async Task ReplaceAsync(TransferJob job, Func<CancellationToken, Task> write, CancellationToken ct)
    {
        GoOnWithLost(job);
        // Not the files of the book that are new already.
        IEnumerable<PenFileRef> Old() => job.Replaces.Where(r => !job.Written.Any(w => IsSameFile(w, r.FileName)));
        try
        {
            try
            {
                await write(ct).ConfigureAwait(false);
            }
            catch (InsufficientSpaceException e) when (e.OnPen && Old().Any())
            {
                _log.LogInformation("No room for both versions of {Title}; the old one goes first", NameForLog(job));
                await RemoveOldAsync(job, Old().ToList(), ct).ConfigureAwait(false);
                await write(ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            var problem = await PutBackAsync(job).ConfigureAwait(false);
            // Who only canceled the update would not expect that a book is missing now.
            if (problem is not null && ex is OperationCanceledException) ExceptionDispatchInfo.Throw(problem);
            throw;
        }
    }

    /// <summary>What an earlier attempt could not put back is up to this one from now on.</summary>
    private void GoOnWithLost(TransferJob job)
    {
        // A part of the new version may be there already.
        var written = job.Book?.Files.Where(f => SizeOnPen(job.Pen.Root, f.FileName) == f.Size).Select(f => f.FileName)
            .Where(name => !job.Lost.Any(b => IsSameFile(b.FileName, name) && IsOnPen(job, b))).ToList() ?? [];
        // Not what somebody has restored, replaced or deleted meanwhile.
        foreach (var backup in job.Lost)
            if (File.Exists(_backups!.PathOf(backup))
                && (!File.Exists(Path.Combine(job.Pen.Root, backup.FileName)) || written.Any(name => IsSameFile(name, backup.FileName))))
                job.AddBackup(backup);
        if (job.Backups.Count > 0) job.Written.AddRange(written); // it has to go again when the old version comes back
        job.HasLostOld = false;
    }

    /// <summary>The file the copy was made of is on the pen, as far as its name and size tell.</summary>
    private static bool IsOnPen(TransferJob job, BackupEntry copy) => SizeOnPen(job.Pen.Root, copy.FileName) == copy.Size;

    /// <summary>
    /// What to do with the old files when the new one waits on the pen for its name: each replaces that of the same name, and
    /// the last file of a book also those whose names are not used any more. Null when nothing is replaced, and when the name
    /// belongs to a file nobody wanted to replace; that is a conflict.
    /// </summary>
    private Func<Task>? WayFor(TransferJob job, string fileName, bool isLast, CancellationToken ct)
    {
        var isReplaced = job.Replaces.Any(r => IsSameFile(r.FileName, fileName));
        if (job.Replaces.Count == 0 || !isReplaced && File.Exists(Path.Combine(job.Pen.Root, fileName))) return null;
        return () => RemoveOldAsync(job, job.Replaces.Where(r => IsSameFile(r.FileName, fileName) || isLast && !IsNew(job, r)), ct);
    }

    /// <summary>The new version of the book has a file of that name, too.</summary>
    private static bool IsNew(TransferJob job, PenFileRef file) => job.Book?.Files.Any(f => IsSameFile(f.FileName, file.FileName)) == true;

    private static bool IsSameFile(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>Copies all the files to this computer first; it can be canceled until the first one is deleted.</summary>
    private async Task RemoveOldAsync(TransferJob job, IEnumerable<PenFileRef> old, CancellationToken ct)
    {
        var copies = new List<BackupEntry>();
        try
        {
            foreach (var file in old)
                if (await BackUpAsync(job, file, BackupReason.Replaced, ct).ConfigureAwait(false) is { } copy) copies.Add(copy);
            ct.ThrowIfCancellationRequested();
        }
        catch
        {
            foreach (var copy in copies) DropCopy(job, copy);
            throw;
        }
        foreach (var copy in copies) await RemoveAsync(job, copy).ConfigureAwait(false);
    }

    /// <summary>
    /// What was removed goes back to the pen instead of the files that are new; the copies stay among the backups either way.
    /// </summary>
    /// <returns>Why it did not get there; null when everything is as it was.</returns>
    private async Task<Exception?> PutBackAsync(TransferJob job)
    {
        Exception? problem = null;
        foreach (var name in job.Written)
        {
            if (job.Interruption is not null) break; // another pen may be in its place
            try
            {
                await _writer.DeleteAsync(job.Pen.Root, name, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.LogWarning(ex, "Could not remove a file of the unfinished {Title}", NameForLog(job));
            }
        }
        foreach (var backup in job.Backups)
        {
            if (job.Interruption is not null) break;
            try
            {
                Set(job, TransferState.PuttingBack, 0, backup.Size);
                // It was there before, so there is room for it.
                await _writer.WriteAsync(job.Pen.Root, _backups!.PathOf(backup), backup.FileName, Progress(job), null,
                    CancellationToken.None, reserve: null).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                // The pen is gone or the name is taken; the user can still restore it from the backup list.
                _log.LogWarning(ex, "Could not put {File} back on the pen after a failed update", NameForLog(job));
                problem = ex;
            }
        }
        // Some may have never been removed, but nobody can tell without the pen.
        job.HasLostOld = job.Backups.Any(b => job.Interruption is not null || !IsOnPen(job, b));
        return job.HasLostOld ? job.Interruption ?? problem : null;
    }

    /// <summary>
    /// The name goes into the file in its place, so there is a copy for that moment. It stays among the backups only when
    /// something goes wrong, e.g. the pen is unplugged; otherwise there would be one for every changed name.
    /// </summary>
    private async Task NameAsync(TransferJob job, CancellationToken ct)
    {
        var file = job.Target!;
        var backup = await BackUpAsync(job, file, BackupReason.Replaced, ct).ConfigureAwait(false)
            ?? throw new FileNotFoundException($"'{file.FileName}' is not on the pen any more.");
        Set(job, TransferState.Verifying, 0);
        await _writer.NameSoundAsync(job.Pen.Root, file.FileName, job.NewName!, CancellationToken.None).ConfigureAwait(false);
        DropCopy(job, backup);
    }

    /// <summary>The file it was made of is on the pen as it should be.</summary>
    private void DropCopy(TransferJob job, BackupEntry copy)
    {
        job.ForgetBackup(copy);
        _backups!.Delete(copy.Id);
    }

    private async Task WriteSoundAsync(TransferJob job, CancellationToken ct)
    {
        Set(job, TransferState.Copying, 0, new FileInfo(job.Sound!.LocalPath).Length);
        var outcome = await _writer.WriteAsync(job.Pen.Root, job.Sound.LocalPath, job.Sound.PenPath, Progress(job),
            () => Set(job, TransferState.Verifying, job.PhaseBytes), ct,
            WayFor(job, job.Sound.PenPath, isLast: true, ct)).ConfigureAwait(false);
        job.AlreadyPresent = outcome == WriteOutcome.AlreadyPresent;
        if (!job.AlreadyPresent) job.Written.Add(job.Sound.PenPath);
    }

    /// <summary>
    /// What the pen has no room for, not even without the versions it replaces, is not worth downloading, and the old
    /// versions must not go away for it. A file that is there already needs no room; whether it is the right one is up to
    /// the writer.
    /// </summary>
    private async Task CheckRoomAsync(TransferJob job, IEnumerable<(string Name, long Size)> files, CancellationToken ct)
    {
        var pen = job.Pen.Root;
        var replaced = job.Replaces.Select(r => r.FileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var size = files.Where(f => replaced.Contains(f.Name) || !File.Exists(Path.Combine(pen, f.Name))).Sum(f => f.Size);
        if (size == 0) return;
        var needed = size + PenWriter.SpaceReserve;
        var freed = replaced.Sum(name => SizeOnPen(pen, name));
        if (await _writer.FreeSpaceAsync(pen, needed - freed, ct).ConfigureAwait(false) is { } free && free < needed - freed)
            throw new InsufficientSpaceException("Not enough space on the pen.", needed, free + freed, onPen: true);
    }

    /// <summary>Gets the book to this computer; most often it has been downloaded ahead, at least a part of it.</summary>
    private async Task<IReadOnlyList<string>> DownloadAsync(TransferJob job, CancellationToken ct)
    {
        Task ahead;
        lock (_lock) ahead = _ahead?.Work ?? Task.CompletedTask;
        Set(job, TransferState.Downloading, job.PhaseBytes, job.Book!.TotalSize);
        await ahead.WaitAsync(ct).ConfigureAwait(false);
        return await GetFilesAsync(job, ReportTo(job), ct).ConfigureAwait(false);
    }

    /// <summary>Local copies of the files of the book, in its order.</summary>
    private async Task<IReadOnlyList<string>> GetFilesAsync(TransferJob job, Action<long> report, CancellationToken ct)
    {
        var files = new List<string>();
        long before = 0;
        foreach (var file in job.Book!.Files)
        {
            ct.ThrowIfCancellationRequested();
            var done = before;
            files.Add(await _downloader.GetAsync(file, new SyncProgress(bytes => report(done + bytes)), ct).ConfigureAwait(false));
            before += file.Size ?? 0;
        }
        return files;
    }

    private async Task WriteBookAsync(TransferJob job, IReadOnlyList<string> files, CancellationToken ct)
    {
        var report = ReportTo(job);
        long before = 0;
        foreach (var (file, local) in job.Book!.Files.Zip(files))
        {
            var isLast = file == job.Book.Files[^1];
            ct.ThrowIfCancellationRequested();
            var done = before;
            Set(job, TransferState.Copying, done, job.Book.TotalSize);
            var outcome = await _writer.WriteAsync(job.Pen.Root, local, file.FileName,
                new SyncProgress(bytes => report(done + bytes)),
                () => Set(job, TransferState.Verifying, job.PhaseBytes), ct,
                WayFor(job, file.FileName, isLast, ct)).ConfigureAwait(false);
            if (outcome == WriteOutcome.Written) job.Written.Add(file.FileName);
            before += file.Size ?? 0;
            // The new version was there already, so nothing had to make way for it.
            if (isLast && outcome == WriteOutcome.AlreadyPresent)
                await RemoveOldAsync(job, job.Replaces.Where(r => !IsNew(job, r)), ct).ConfigureAwait(false);
        }
        job.AlreadyPresent = job.Written.Count == 0;
    }

    private async Task BackUpAndDeleteAsync(TransferJob job, PenFileRef file, BackupReason reason, CancellationToken ct)
    {
        if (await BackUpAsync(job, file, reason, ct).ConfigureAwait(false) is { } copy) await RemoveAsync(job, copy).ConfigureAwait(false);
    }

    /// <returns>
    /// Null when the file is gone already: somebody else removed it, or an earlier attempt did before the pen was unplugged.
    /// </returns>
    private async Task<BackupEntry?> BackUpAsync(TransferJob job, PenFileRef file, BackupReason reason, CancellationToken ct)
    {
        var there = new FileInfo(Path.Combine(job.Pen.Root, file.FileName));
        if (Directory.Exists(job.Pen.Root) && !there.Exists) return null;
        if (there.Exists && file.Size is { } expected && there.Length != expected) throw new FileChangedException(file.FileName);
        Set(job, TransferState.BackingUp, 0, SizeOnPen(job.Pen.Root, file.FileName));
        var copy = await _backups!.CreateAsync(job.Pen.Root, file.FileName,
            new BackupInfo(file.Title, job.Pen.Label, reason), Progress(job), ct).ConfigureAwait(false);
        job.AddBackup(copy);
        return copy;
    }

    /// <summary>Not cancelable: the verified copy exists, and deleting is a single quick step.</summary>
    private async Task RemoveAsync(TransferJob job, BackupEntry copy)
    {
        Set(job, TransferState.Deleting, 0);
        await _writer.DeleteAsync(job.Pen.Root, copy.FileName, CancellationToken.None).ConfigureAwait(false);
    }

    private async Task RestoreAsync(TransferJob job, CancellationToken ct)
    {
        var backup = job.Source!;
        var path = _backups!.PathOf(backup);
        if (!File.Exists(path)) throw new ChecksumMismatchException($"The backup of '{backup.FileName}' is missing.", TransferError.BackupDamaged);
        if (await FileHashing.HashFileAsync(path, ct).ConfigureAwait(false) != backup.Sha256)
            throw new ChecksumMismatchException($"The backup of '{backup.FileName}' is damaged.", TransferError.BackupDamaged);

        await ReplaceAsync(job, async token =>
        {
            Set(job, TransferState.Copying, 0, backup.Size);
            // It was there before, so it may use the last megabyte again.
            var name = job.NewFileName ?? backup.FileName;
            var outcome = await _writer.WriteAsync(job.Pen.Root, path, name, Progress(job),
                () => Set(job, TransferState.Verifying, job.PhaseBytes), token,
                WayFor(job, name, isLast: true, token), reserve: 0).ConfigureAwait(false);
            job.AlreadyPresent = outcome == WriteOutcome.AlreadyPresent;
        }, ct).ConfigureAwait(false);
    }

    private static long SizeOnPen(string penRoot, string fileName)
    {
        try
        {
            return new FileInfo(Path.Combine(penRoot, fileName)).Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private void Set(TransferJob job, TransferState state, long bytes, long? total = null)
    {
        job.State = state;
        if (state is TransferState.Copying or TransferState.Verifying or TransferState.Deleting) job.HasTouchedPen = true;
        if (total is { } t) job.TotalBytes = t;
        ReportTo(job)(bytes);
    }

    // Synchronous progress (no SynchronizationContext capture): reported straight from the worker thread.
    private SyncProgress Progress(TransferJob job) => new(ReportTo(job));

    private Action<long> ReportTo(TransferJob job) => bytes =>
    {
        job.PhaseBytes = bytes;
        Interlocked.Exchange(ref _lastSign, Stopwatch.GetTimestamp());
        JobChanged?.Invoke(this, job);
    };

    public async ValueTask DisposeAsync()
    {
        CancelAll();
        _channel.Writer.TryComplete();
        await _worker.ConfigureAwait(false);
        Task ahead;
        lock (_lock) ahead = _ahead?.Work ?? Task.CompletedTask;
        await ahead.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    private sealed class SyncProgress(Action<long> report) : IProgress<long>
    {
        public void Report(long value) => report(value);
    }
}
