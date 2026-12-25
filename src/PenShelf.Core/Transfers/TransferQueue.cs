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

/// <summary>A file that a transfer has written to the pen.</summary>
internal sealed record WrittenFile(string Name, long Size);

/// <summary>One request for the pen: upload or update a book or a sound, delete files, or restore backups.</summary>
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
    /// <summary>The files to delete, several when a book is there more times, or the one recording to name.</summary>
    public IReadOnlyList<PenFileRef> Targets { get; private init; } = [];
    /// <summary>
    /// The backups to write back (<see cref="TransferKind.Restore"/> only). Several when "Undo" brings back everything that a deletion
    /// or an update has removed: either all of them get to the pen, or it stays as it was.
    /// </summary>
    public IReadOnlyList<BackupEntry> Sources { get; private init; } = [];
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
    internal List<WrittenFile> Written { get; } = [];
    /// <summary>The same of an earlier attempt that could not take them away again. Once this job gets to the pen, they are among its own.</summary>
    internal IReadOnlyList<WrittenFile> WrittenBefore { get; set; } = [];
    internal IReadOnlyList<WrittenFile> AllWritten => Written.Concat(WrittenBefore).DistinctBy(w => w.Name, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>The files that are going to be on the pen in the end.</summary>
    internal IEnumerable<string> NewFiles => Kind switch
    {
        TransferKind.Upload => Book!.Files.Select(f => f.FileName),
        TransferKind.Sound => [Sound!.PenPath],
        TransferKind.Restore => Sources.Select(b => NewFileName ?? b.FileName),
        _ => [],
    };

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
    public bool IsSameAs(TransferJob other) => Kind == other.Kind && Kind switch
    {
        TransferKind.Upload => Book!.Key == other.Book!.Key,
        TransferKind.Restore => Sources.Select(b => b.Id).SequenceEqual(other.Sources.Select(b => b.Id)),
        TransferKind.Sound => string.Equals(Sound!.PenPath, other.Sound!.PenPath, StringComparison.OrdinalIgnoreCase),
        _ => Targets.Select(t => t.FileName).Intersect(other.Targets.Select(t => t.FileName), StringComparer.OrdinalIgnoreCase).Any(),
    };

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

    /// <summary>This job or an earlier attempt has taken something away from the pen, and what is to come instead is not there yet.</summary>
    public bool IsBetweenVersions => !IsFinished && (HasLostOld || Backups.Count > 0 && Kind is not (TransferKind.Delete or TransferKind.Name));

    /// <summary>What is missing on the pen.</summary>
    public IReadOnlyList<BackupEntry> AllLost => HasLostOld ? AllRemoved.Where(b => !_restored.Contains(b.Sha256)).ToList() : [];
    /// <summary>What somebody has restored since this job has failed.</summary>
    private readonly HashSet<string> _restored = [];

    /// <summary>Everything this job and the earlier attempts have a copy of.</summary>
    internal IReadOnlyList<BackupEntry> AllRemoved => Latest(Backups.Reverse().Concat(Lost));

    /// <summary>Several attempts may have a copy of the same file each; the one that was made last is what was there.</summary>
    private static IReadOnlyList<BackupEntry> Latest(IEnumerable<BackupEntry> backups) =>
        backups.DistinctBy(b => b.FileName, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>This failure is told instead of an earlier one of the same thing, so it has to tell also what that one lost.</summary>
    public void TakeOver(TransferJob earlier)
    {
        WrittenBefore = WrittenBefore.Concat(earlier.AllWritten).DistinctBy(w => w.Name, StringComparer.OrdinalIgnoreCase).ToList();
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
        return FindLost(AllLost.Where(IsThere).ToList());
    }

    /// <summary>Somebody has restored these to the pen.</summary>
    /// <returns>Whether nothing is missing any more.</returns>
    public bool FindLost(IReadOnlyList<BackupEntry> restored)
    {
        _restored.UnionWith(restored.Select(b => b.Sha256));
        if (!HasLostOld || AllLost.Count > 0) return false;
        (HasLostOld, Lost) = (false, []);
        return true;
    }

    /// <summary>Another job has succeeded on the same pen since this one has failed.</summary>
    /// <returns>Whether nothing is left for this one to do.</returns>
    public bool IsDoneBy(TransferJob done)
    {
        // What that one was about is the user's own wish; the next attempt of this one must not take it away.
        bool IsTheirs(WrittenFile file) => done.NewFiles.Contains(file.Name, StringComparer.OrdinalIgnoreCase);
        Written.RemoveAll(IsTheirs);
        WrittenBefore = WrittenBefore.Where(f => !IsTheirs(f)).ToList();
        if (Kind != TransferKind.Restore || done.Kind != TransferKind.Restore) return IsSameAs(done);
        // Several files that "Undo" could not bring back may be restored one after another.
        _restored.UnionWith(done.Sources.Select(b => b.Sha256));
        return Sources.All(b => _restored.Contains(b.Sha256));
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

    internal static TransferJob ForUpload(Book book, PenDrive pen, IReadOnlyList<PenFileRef> replaces) =>
        new(TransferKind.Upload, pen, book.Title, book.TotalSize) { Book = book, Replaces = replaces };

    internal static TransferJob ForDelete(PenDrive pen, IReadOnlyList<PenFileRef> files, long size) =>
        new(TransferKind.Delete, pen, files[0].Title, size) { Targets = files };

    internal static TransferJob ForSound(PenDrive pen, SoundFile sound, string title, IReadOnlyList<PenFileRef> replaces) =>
        new(TransferKind.Sound, pen, title, SizeOf(sound.LocalPath)) { Sound = sound, Replaces = replaces };

    internal static TransferJob ForName(PenDrive pen, PenFileRef file, string name, string title, long size) =>
        new(TransferKind.Name, pen, title, size) { Targets = [file], NewName = name };

    internal static long SizeOf(string path) => new FileInfo(path) is { Exists: true } file ? file.Length : 0;

    internal static TransferJob ForRestore(PenDrive pen, IReadOnlyList<BackupEntry> backups, string? newFileName, IReadOnlyList<PenFileRef> replaces) =>
        new(TransferKind.Restore, pen, backups[0].Title, backups.Sum(b => b.Size)) { Sources = backups, NewFileName = newFileName, Replaces = replaces };

    /// <summary>The next attempt has to know what the last one has left behind; otherwise nobody would put it right when this one fails, too.</summary>
    internal TransferJob After(TransferJob? failed)
    {
        if (failed is null) return this;
        (Lost, WrittenBefore) = (Kind == TransferKind.Delete ? failed.AllRemoved : failed.AllLost, failed.AllWritten);
        HasLostOld = failed.HasLostOld;
        return this;
    }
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
        lock (_lock) return _pending.Any(j => j.Sources.Concat(j.Backups).Concat(j.Lost).Any(b => b.Id == id));
    }

    /// <summary>Everything the job may write or remove on the pen.</summary>
    public static IEnumerable<string> TouchedFiles(TransferJob job) => job.NewFiles.Concat(job.Targets.Concat(job.Replaces).Select(f => f.FileName));

    /// <summary>
    /// Adds an upload; returns null when the same book is already waiting for the same pen. Files in
    /// <paramref name="replaces"/> (older versions) are backed up and removed once the new version is verified.
    /// </summary>
    public TransferJob? Enqueue(Book book, PenDrive pen, IReadOnlyList<PenFileRef>? replaces = null) => Enqueue(book, pen, replaces ?? [], null);

    private TransferJob? Enqueue(Book book, PenDrive pen, IReadOnlyList<PenFileRef> replaces, TransferJob? failed)
    {
        if (replaces.Count > 0) RequireBackups();
        return Add(TransferJob.ForUpload(book, pen, replaces).After(failed), j => j.Book?.Key == book.Key && j.Pen.IsSameAs(pen));
    }

    /// <summary>
    /// Backs the files up and deletes them from the pen, all of them in one step. Those that already wait for that are left out; null
    /// when there are no others.
    /// </summary>
    /// <param name="files">With the same title: it is one book.</param>
    public TransferJob? EnqueueDelete(PenDrive pen, IReadOnlyList<PenFileRef> files) => EnqueueDelete(pen, files, files.Sum(f => f.Size ?? 0), null);

    public TransferJob? EnqueueDelete(PenDrive pen, PenFileRef file, long size) => EnqueueDelete(pen, [file], size, null);

    private TransferJob? EnqueueDelete(PenDrive pen, IReadOnlyList<PenFileRef> files, long size, TransferJob? failed)
    {
        RequireBackups();
        HashSet<string> waiting;
        lock (_lock)
            waiting = _pending.Where(j => j.Kind == TransferKind.Delete && j.Pen.IsSameAs(pen)).SelectMany(TouchedFiles).ToHashSet(StringComparer.OrdinalIgnoreCase);
        files = files.Where(f => !waiting.Contains(f.FileName)).ToList();
        return files.Count == 0 ? null : Add(TransferJob.ForDelete(pen, files, size).After(failed), _ => false);
    }

    /// <summary>
    /// Writes a prepared sound to the pen; null when something already waits to be done with the file. What was there
    /// (<paramref name="replaces"/>) is backed up first. The local file must stay until the job is finished.
    /// </summary>
    public TransferJob? EnqueueSound(PenDrive pen, SoundFile sound, string title, PenFileRef? replaces = null) =>
        EnqueueSound(pen, sound, title, replaces is null ? [] : [replaces], null);

    private TransferJob? EnqueueSound(PenDrive pen, SoundFile sound, string title, IReadOnlyList<PenFileRef> replaces, TransferJob? failed)
    {
        if (replaces.Count > 0) RequireBackups();
        return Add(TransferJob.ForSound(pen, sound, title, replaces).After(failed),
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
    public TransferJob? EnqueueRestore(PenDrive pen, BackupEntry backup, IReadOnlyList<PenFileRef>? replaces = null, string? newFileName = null)
    {
        RequireBackups();
        var job = TransferJob.ForRestore(pen, [backup], newFileName, replaces ?? []);
        return Add(job, j => j.Pen.IsSameAs(pen)
            && (j.Sources.Any(b => b.Id == backup.Id) || j.Kind != TransferKind.Delete && TouchedFiles(j).Intersect(TouchedFiles(job), StringComparer.OrdinalIgnoreCase).Any()));
    }

    /// <summary>
    /// Reverts a finished deletion or update as one job: everything it has removed goes back to the pen, and all that it has written
    /// makes way for that, with a backup.
    /// </summary>
    /// <returns>False when nothing was ordered, because something else is going to be done with one of the files.</returns>
    public bool EnqueueUndo(TransferJob done)
    {
        if (!done.CanUndo) return false;
        RequireBackups();
        var names = done.Backups.Select(b => b.FileName).Concat(done.Written.Select(w => w.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        lock (_lock)
        {
            if (_pending.Any(j => j.Kind != TransferKind.Delete && j.Pen.IsSameAs(done.Pen) && TouchedFiles(j).Any(names.Contains))) return false;
        }
        var written = done.Written.Select(w => new PenFileRef(w.Name, done.Title, w.Size)).ToList();
        return Add(TransferJob.ForRestore(done.Pen, done.Backups, null, written), _ => false) is not null;
    }

    /// <summary>Orders a job that failed once more; null when the same or something in its way already waits.</summary>
    /// <param name="pen">The pen may be in another place now than it was the first time.</param>
    /// <param name="takesChanged">
    /// The user knows that the file on the pen is not the one from before (<see cref="TransferError.FileChanged"/>), and wants
    /// it replaced or deleted all the same: the one that was found there then, not whatever may be there next time.
    /// </param>
    public TransferJob? EnqueueAgain(TransferJob failed, PenDrive pen, bool takesChanged = false)
    {
        var replaces = failed.Replaces.Select(Now).ToList();
        var targets = failed.Targets.Select(Now).ToList();
        return failed.Kind switch
        {
            TransferKind.Upload => Enqueue(failed.Book!, pen, replaces, failed),
            TransferKind.Delete => EnqueueDelete(pen, targets, failed.TotalBytes, failed),
            TransferKind.Restore => Add(TransferJob.ForRestore(pen, failed.Sources, failed.NewFileName, replaces).After(failed),
                j => j.Pen.IsSameAs(pen) && j.Sources.Any(b => failed.Sources.Any(f => f.Id == b.Id))),
            TransferKind.Sound => EnqueueSound(pen, failed.Sound!, failed.Title, replaces, failed),
            _ => EnqueueName(pen, targets[0], failed.NewName!, failed.Title, failed.TotalBytes),
        };

        PenFileRef Now(PenFileRef file) => takesChanged && failed.Exception is FileChangedException changed && IsSameFile(changed.FileName, file.FileName)
            ? file with { Size = changed.Size } : file;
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
        bool isGone;
        lock (_lock) isGone = _connections?.Contains(job.Pen.Connection) == false;
        if (isGone)
        {
            EndWithoutPen(job); // just now; the worker must not get it, because another pen may be in the same place already
            return job;
        }
        _channel.Writer.TryWrite(job);
        DownloadAhead();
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
            // Otherwise another pen may be in its place already.
            if (job.Interruption is null && job.Error != TransferError.PenGone) Pens.RememberEnd(job.Pen);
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
            Pens.RememberStart(job.Pen, TouchedFiles(job));
            _writer.RemoveLeftovers(job.Pen.Root);
            if (job.Kind != TransferKind.Upload) UsePen();
            switch (job.Kind)
            {
                case TransferKind.Upload:
                    await UploadAsync(job, ct).ConfigureAwait(false);
                    break;
                case TransferKind.Delete:
                    GoOnFromBefore(job); // "Undo" brings back also what an earlier attempt has already deleted
                    await RemoveAsync(job, job.Targets, BackupReason.Deleted, ct).ConfigureAwait(false);
                    break;
                case TransferKind.Restore:
                    await RestoreAsync(job, ct).ConfigureAwait(false);
                    break;
                case TransferKind.Name:
                    await NameAsync(job, ct).ConfigureAwait(false);
                    break;
                case TransferKind.Sound:
                    await CheckRoomAsync(job, [(job.Sound!.PenPath, TransferJob.SizeOf(job.Sound.LocalPath))], ct).ConfigureAwait(false);
                    await ReplaceAsync(job, [(job.Sound.LocalPath, job.Sound.PenPath)], ct).ConfigureAwait(false);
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
        if (job.Book is not null || TouchedFiles(job).FirstOrDefault(PenSounds.IsSafePath) is not { } path) return job.Title;
        return PenSounds.StickerOf(path) is null ? "a song" : path;
    }

    /// <summary>Downloads the whole book before it touches the pen.</summary>
    private async Task UploadAsync(TransferJob job, CancellationToken ct)
    {
        await CheckRoomAsync(job, job.Book!.Files.Select(f => (f.FileName, f.Size ?? 0)), ct).ConfigureAwait(false);
        var files = await DownloadAsync(job, ct).ConfigureAwait(false);
        UsePen();
        await ReplaceAsync(job, files.Zip(job.Book.Files, (local, file) => (local, file.FileName)).ToList(), ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Writes the new version while the old one is still on the pen; they are swapped only when the new one is complete and
    /// verified, see <see cref="WayFor"/>. A failure or a cancellation until then leaves the pen as it was. When there is no
    /// room for both, the old files go first and come back if the write fails.
    /// </summary>
    /// <param name="files">The new version: files on this computer and their names on the pen.</param>
    /// <param name="reserve">What was on the pen before may use also the last megabyte again.</param>
    private async Task ReplaceAsync(TransferJob job, IReadOnlyList<(string LocalPath, string Name)> files, CancellationToken ct,
        long reserve = PenWriter.SpaceReserve)
    {
        GoOnFromBefore(job);
        // Not the files that are new already.
        IEnumerable<PenFileRef> Old() => job.Replaces.Where(r => !job.Written.Any(w => IsSameFile(w.Name, r.FileName)));
        try
        {
            try
            {
                await WriteAsync(job, files, reserve, ct).ConfigureAwait(false);
            }
            catch (InsufficientSpaceException e) when (e.OnPen && Old().Any())
            {
                _log.LogInformation("No room for both versions of {Title}; the old one goes first", NameForLog(job));
                await RemoveAsync(job, Old().ToList(), BackupReason.Replaced, ct).ConfigureAwait(false);
                await WriteAsync(job, files, reserve, ct).ConfigureAwait(false);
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

    /// <summary>
    /// What an earlier attempt has removed or written, and could not put right, is up to this one from now on. Not what somebody has
    /// restored, replaced or deleted meanwhile.
    /// </summary>
    private void GoOnFromBefore(TransferJob job)
    {
        job.Written.AddRange(job.WrittenBefore.Where(w => SizeOnPen(job.Pen.Root, w.Name) == w.Size));
        foreach (var backup in job.Lost)
            if (File.Exists(_backups!.PathOf(backup))
                && (!File.Exists(Path.Combine(job.Pen.Root, backup.FileName)) || job.Written.Any(w => IsSameFile(w.Name, backup.FileName))))
                job.AddBackup(backup);
        (job.WrittenBefore, job.HasLostOld) = ([], false);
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
        return () => RemoveAsync(job, job.Replaces.Where(r => IsSameFile(r.FileName, fileName) || isLast && !IsNew(job, r)), BackupReason.Replaced, ct);
    }

    /// <summary>The new version has a file of that name, too.</summary>
    private static bool IsNew(TransferJob job, PenFileRef file) => job.NewFiles.Any(name => IsSameFile(name, file.FileName));

    private static bool IsSameFile(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Copies all the files to this computer first; it can be canceled until the first one is deleted. That is a single quick step
    /// and there is a verified copy, so from then on it goes on to the end.
    /// </summary>
    private async Task RemoveAsync(TransferJob job, IEnumerable<PenFileRef> files, BackupReason reason, CancellationToken ct)
    {
        var copies = new List<BackupEntry>();
        try
        {
            foreach (var file in files)
                if (await BackUpAsync(job, file, reason, ct).ConfigureAwait(false) is { } copy) copies.Add(copy);
            ct.ThrowIfCancellationRequested(); // also when another pen may be in the place of this one
        }
        catch
        {
            foreach (var copy in copies) DropCopy(job, copy);
            throw;
        }
        foreach (var copy in copies)
        {
            if (job.Interruption is { } gone) throw gone; // another pen may be in its place, perhaps with a file of the same name
            Set(job, TransferState.Deleting, 0);
            await _writer.DeleteAsync(job.Pen.Root, copy.FileName, CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// What was removed goes back to the pen instead of the files that are new; the copies stay among the backups either way.
    /// </summary>
    /// <returns>Why it did not get there; null when everything is as it was.</returns>
    private async Task<Exception?> PutBackAsync(TransferJob job)
    {
        Exception? problem = null;
        foreach (var file in job.Written.ToList())
        {
            if (job.Interruption is not null) break; // another pen may be in its place
            try
            {
                Pens.RememberChange(job.Pen);
                await _writer.DeleteAsync(job.Pen.Root, file.Name, CancellationToken.None).ConfigureAwait(false);
                job.Written.Remove(file);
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
                await _writer.WriteAsync(job.Pen.Root, _backups!.PathOf(backup), backup.FileName, Progress(job), () => Pens.RememberChange(job.Pen),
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
        var file = job.Targets[0];
        var backup = await BackUpAsync(job, file, BackupReason.Replaced, ct).ConfigureAwait(false)
            ?? throw new FileNotFoundException($"'{file.FileName}' is not on the pen any more.");
        if (ct.IsCancellationRequested)
        {
            DropCopy(job, backup);
            ct.ThrowIfCancellationRequested();
        }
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

    /// <summary>
    /// What the pen has no room for, not even without the versions it replaces, is not worth downloading, and the old
    /// versions must not go away for it. A file that is there already needs no room; whether it is the right one is up to
    /// the writer.
    /// </summary>
    private async Task CheckRoomAsync(TransferJob job, IEnumerable<(string Name, long Size)> files, CancellationToken ct,
        long reserve = PenWriter.SpaceReserve)
    {
        var pen = job.Pen.Root;
        var replaced = job.Replaces.Select(r => r.FileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var size = files.Where(f => replaced.Contains(f.Name) || !File.Exists(Path.Combine(pen, f.Name))).Sum(f => f.Size);
        if (size == 0) return;
        var needed = size + reserve;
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

    /// <summary>Writes the new version to the pen, one file after another.</summary>
    private async Task WriteAsync(TransferJob job, IReadOnlyList<(string LocalPath, string Name)> files, long reserve, CancellationToken ct)
    {
        var report = ReportTo(job);
        var sizes = files.Select(f => TransferJob.SizeOf(f.LocalPath)).ToList();
        long before = 0;
        for (var i = 0; i < files.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var (local, name) = files[i];
            var (done, isLast) = (before, i == files.Count - 1);
            Set(job, TransferState.Copying, done, sizes.Sum());
            var outcome = await _writer.WriteAsync(job.Pen.Root, local, name, new SyncProgress(bytes => report(done + bytes)),
                () => Set(job, TransferState.Verifying, job.PhaseBytes), ct, WayFor(job, name, isLast, ct), reserve).ConfigureAwait(false);
            if (outcome == WriteOutcome.Written) job.Written.Add(new WrittenFile(name, sizes[i]));
            // It was there already, so nothing had to make way for it.
            else if (isLast) await RemoveAsync(job, job.Replaces.Where(r => !IsNew(job, r)), BackupReason.Replaced, ct).ConfigureAwait(false);
            before += sizes[i];
        }
        job.AlreadyPresent = job.Written.Count == 0;
    }

    /// <returns>
    /// Null when the file is gone already: somebody else removed it, or an earlier attempt did before the pen was unplugged.
    /// </returns>
    private async Task<BackupEntry?> BackUpAsync(TransferJob job, PenFileRef file, BackupReason reason, CancellationToken ct)
    {
        if (PenWriter.IsGone(job.Pen.Root, file.FileName)) return null;
        var size = new FileInfo(Path.Combine(job.Pen.Root, file.FileName)).Length;
        if (file.Size is { } expected && size != expected) throw new FileChangedException(file.FileName, size);
        Set(job, TransferState.BackingUp, 0, size);
        var copy = await _backups!.CreateAsync(job.Pen.Root, file.FileName,
            new BackupInfo(file.Title, job.Pen.Label, reason), Progress(job), ct).ConfigureAwait(false);
        job.AddBackup(copy);
        return copy;
    }

    private async Task RestoreAsync(TransferJob job, CancellationToken ct)
    {
        foreach (var backup in job.Sources)
        {
            var path = _backups!.PathOf(backup);
            if (!File.Exists(path)) throw new ChecksumMismatchException($"The backup of '{backup.FileName}' is missing.", TransferError.BackupDamaged);
            if (await FileHashing.HashFileAsync(path, ct).ConfigureAwait(false) != backup.Sha256)
                throw new ChecksumMismatchException($"The backup of '{backup.FileName}' is damaged.", TransferError.BackupDamaged);
        }
        var files = job.Sources.Select(b => (LocalPath: _backups!.PathOf(b), Name: job.NewFileName ?? b.FileName)).ToList();
        await CheckRoomAsync(job, files.Zip(job.Sources, (f, b) => (f.Name, b.Size)), ct, reserve: 0).ConfigureAwait(false);
        await ReplaceAsync(job, files, ct, reserve: 0).ConfigureAwait(false);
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
        if (state is TransferState.Verifying or TransferState.Deleting) Pens.RememberChange(job.Pen); // then the file gets its name, or it goes away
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
