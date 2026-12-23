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
    Done,
    Failed,
    Canceled,
}

public enum TransferError
{
    None,
    NoSpaceOnPen,
    NoSpaceLocal,
    NameConflict,
    Checksum,
    Download,
    PenGone,
    Other,
}

/// <summary>A file on the pen together with the name it is shown under (the matched book title or the file name).</summary>
public sealed record PenFileRef(string FileName, string Title);

/// <summary>A prepared sound on this computer and where it belongs on the pen (see <c>PenSounds</c>).</summary>
public sealed record SoundFile(string LocalPath, string PenPath);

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
    /// <summary>What the bottom bar shows: the book title, or the title of the file being deleted or restored.</summary>
    public string Title { get; }

    /// <summary>The book being uploaded (<see cref="TransferKind.Upload"/> only).</summary>
    public Book? Book { get; private init; }
    /// <summary>Older files of the book that the upload removes once the new version is on the pen.</summary>
    public IReadOnlyList<PenFileRef> Replaces { get; private init; } = [];
    /// <summary>The file to delete, or the recording to name.</summary>
    public PenFileRef? Target { get; private init; }
    /// <summary>The backup to write back (<see cref="TransferKind.Restore"/> only).</summary>
    public BackupEntry? Source { get; private init; }
    /// <summary>The sound to write (<see cref="TransferKind.Sound"/> only).</summary>
    public SoundFile? Sound { get; private init; }
    /// <summary>The new name (<see cref="TransferKind.Name"/> only); empty to remove the old one.</summary>
    public string? NewName { get; private init; }

    /// <summary>Backups taken by this job, in order; restoring them undoes the job.</summary>
    public IReadOnlyList<BackupEntry> Backups
    {
        get { lock (_backups) return _backups.ToList(); }
    }

    public TransferState State { get; internal set; } = TransferState.Queued;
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

    /// <summary>A finished delete or update that removed files from the pen; restoring the backups reverts it.</summary>
    public bool CanUndo => State == TransferState.Done && Kind != TransferKind.Restore && Backups.Count > 0;

    internal CancellationToken Token => _cts.Token;

    public void Cancel() => _cts.Cancel();

    internal void AddBackup(BackupEntry entry)
    {
        lock (_backups) _backups.Add(entry);
    }

    internal static TransferJob ForUpload(Book book, PenDrive pen, IReadOnlyList<PenFileRef> replaces) =>
        new(TransferKind.Upload, pen, book.Title, book.TotalSize) { Book = book, Replaces = replaces };

    internal static TransferJob ForDelete(PenDrive pen, PenFileRef file, long size) =>
        new(TransferKind.Delete, pen, file.Title, size) { Target = file };

    internal static TransferJob ForSound(PenDrive pen, SoundFile sound, string title, IReadOnlyList<PenFileRef> replaces) =>
        new(TransferKind.Sound, pen, title, SizeOf(sound.LocalPath)) { Sound = sound, Replaces = replaces };

    internal static TransferJob ForName(PenDrive pen, PenFileRef file, string name, string title, long size) =>
        new(TransferKind.Name, pen, title, size) { Target = file, NewName = name };

    private static long SizeOf(string path) => new FileInfo(path) is { Exists: true } file ? file.Length : 0;

    internal static TransferJob ForRestore(PenDrive pen, BackupEntry backup) =>
        new(TransferKind.Restore, pen, backup.Title, backup.Size) { Source = backup };
}

/// <summary>
/// Runs pen jobs strictly one after another: neither the pen (slow USB flash) nor the download server
/// should be hit by parallel transfers, and a delete must never race an upload of the same file.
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

    /// <param name="backups">Required for deleting, updating and restoring; plain uploads work without it.</param>
    public TransferQueue(IBookDownloader downloader, IPenFileWriter writer, BackupStore? backups = null,
        ILogger? logger = null)
    {
        _log = logger ?? NullLogger.Instance;
        _downloader = downloader;
        _writer = writer;
        _backups = backups;
        _worker = Task.Run(RunAsync);
    }

    /// <summary>Raised on the worker thread whenever a job changes state or progress.</summary>
    public event EventHandler<TransferJob>? JobChanged;

    /// <summary>Queued and running jobs, in order.</summary>
    public IReadOnlyList<TransferJob> Pending
    {
        get { lock (_lock) return _pending.ToList(); }
    }

    public bool IsPending(string bookKey, string penRoot)
    {
        lock (_lock) return _pending.Any(j => j.Book?.Key == bookKey && j.Pen.Root == penRoot);
    }

    /// <summary>True while a job that removes or writes <paramref name="fileName"/> on the pen waits or runs.</summary>
    public bool IsFilePending(string fileName, string penRoot)
    {
        lock (_lock)
            return _pending.Any(j => j.Pen.Root == penRoot && TouchedFiles(j)
                .Contains(fileName, StringComparer.OrdinalIgnoreCase));
    }

    private static IEnumerable<string> TouchedFiles(TransferJob job) => job.Kind switch
    {
        TransferKind.Delete or TransferKind.Name => [job.Target!.FileName],
        TransferKind.Restore => [job.Source!.FileName],
        TransferKind.Sound => [job.Sound!.PenPath, .. job.Replaces.Select(r => r.FileName)],
        _ => job.Replaces.Select(r => r.FileName),
    };

    /// <summary>
    /// Adds an upload; returns null when the same book is already waiting for the same pen. Files in
    /// <paramref name="replaces"/> (older versions) are backed up and removed once the new version is verified.
    /// </summary>
    public TransferJob? Enqueue(Book book, PenDrive pen, IReadOnlyList<PenFileRef>? replaces = null)
    {
        if (replaces is { Count: > 0 }) RequireBackups();
        return Add(TransferJob.ForUpload(book, pen, replaces ?? []),
            j => j.Book?.Key == book.Key && j.Pen.Root == pen.Root);
    }

    /// <summary>Backs the file up and deletes it from the pen; null when it is already waiting for that.</summary>
    public TransferJob? EnqueueDelete(PenDrive pen, PenFileRef file, long size)
    {
        RequireBackups();
        return Add(TransferJob.ForDelete(pen, file, size), j => j.Kind == TransferKind.Delete &&
            j.Pen.Root == pen.Root && string.Equals(j.Target!.FileName, file.FileName, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Writes a prepared sound to the pen; null when something already waits to be done with the file. What was there
    /// (<paramref name="replaces"/>) is backed up first. The local file must stay until the job is finished.
    /// </summary>
    public TransferJob? EnqueueSound(PenDrive pen, SoundFile sound, string title, PenFileRef? replaces = null)
    {
        if (replaces is not null) RequireBackups();
        return Add(TransferJob.ForSound(pen, sound, title, replaces is null ? [] : [replaces]),
            j => j.Pen.Root == pen.Root && TouchedFiles(j).Contains(sound.PenPath, StringComparer.OrdinalIgnoreCase));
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
            j => j.Pen.Root == pen.Root && TouchedFiles(j).Contains(file.FileName, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>Writes a backup back to the pen under its original name; null when it is already waiting.</summary>
    public TransferJob? EnqueueRestore(PenDrive pen, BackupEntry backup)
    {
        RequireBackups();
        return Add(TransferJob.ForRestore(pen, backup),
            j => j.Kind == TransferKind.Restore && j.Pen.Root == pen.Root && j.Source!.Id == backup.Id);
    }

    private void RequireBackups()
    {
        if (_backups is null) throw new InvalidOperationException("The queue was created without a backup store.");
    }

    private TransferJob? Add(TransferJob job, Func<TransferJob, bool> duplicate)
    {
        lock (_lock)
        {
            if (_pending.Any(duplicate)) return null;
            _pending.Add(job);
        }
        // Announce the queued job before the worker can pick it up, so observers see the states in order.
        JobChanged?.Invoke(this, job);
        _channel.Writer.TryWrite(job);
        return job;
    }

    public void CancelAll()
    {
        foreach (var job in Pending) job.Cancel();
    }

    private async Task RunAsync()
    {
        await foreach (var job in _channel.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            await ProcessAsync(job).ConfigureAwait(false);
            lock (_lock) _pending.Remove(job);
            JobChanged?.Invoke(this, job);
        }
    }

    private async Task ProcessAsync(TransferJob job)
    {
        var ct = job.Token;
        try
        {
            ct.ThrowIfCancellationRequested();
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
                case TransferKind.Sound when job.Replaces.Count > 0:
                    await ReplaceOldFirstAsync(job, WriteSoundAsync, ct).ConfigureAwait(false);
                    break;
                case TransferKind.Sound:
                    await WriteSoundAsync(job, ct).ConfigureAwait(false);
                    break;
            }
            job.State = TransferState.Done;
            _log.LogInformation("{Kind} of {Title} on {Pen} done", job.Kind, NameForLog(job), job.Pen.Root);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            job.State = TransferState.Canceled;
            _log.LogInformation("{Kind} of {Title} on {Pen} canceled", job.Kind, NameForLog(job), job.Pen.Root);
        }
        catch (Exception ex)
        {
            job.Exception = ex;
            job.Error = ex switch
            {
                InsufficientSpaceException { OnPen: true } => TransferError.NoSpaceOnPen,
                InsufficientSpaceException => TransferError.NoSpaceLocal,
                NameConflictException => TransferError.NameConflict,
                ChecksumMismatchException => TransferError.Checksum,
                DownloadFailedException => TransferError.Download,
                PenUnavailableException => TransferError.PenGone,
                _ => TransferError.Other,
            };
            job.State = TransferState.Failed;
            _log.LogError(ex, "{Kind} of {Title} on {Pen} failed ({Error})", job.Kind, NameForLog(job), job.Pen.Root,
                job.Error);
        }
    }

    /// <summary>
    /// The log may be sent with a problem report, so it must not tell what the user calls their own sounds. The file of
    /// a song is named after its title.
    /// </summary>
    private static string NameForLog(TransferJob job)
    {
        var path = job.Sound?.PenPath ?? job.Target?.FileName ?? job.Source?.FileName;
        return path is null || !PenSounds.IsSafePath(path) ? job.Title : PenSounds.StickerOf(path) is null ? "a song" : path;
    }

    /// <summary>
    /// Writes the new version first and removes the older files only after it is verified, so a failure leaves the
    /// old version on the pen. When the new file has the same name as an old one, or the pen has no room for both,
    /// the old files are backed up and removed first and restored if the write fails.
    /// </summary>
    private async Task UploadAsync(TransferJob job, CancellationToken ct)
    {
        var newNames = job.Book!.Files.Select(f => f.FileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (job.Replaces.Any(r => newNames.Contains(r.FileName)))
        {
            await ReplaceOldFirstAsync(job, WriteBookAsync, ct).ConfigureAwait(false);
            return;
        }

        try
        {
            await WriteBookAsync(job, ct).ConfigureAwait(false);
        }
        catch (InsufficientSpaceException e) when (e.OnPen && job.Replaces.Count > 0)
        {
            await ReplaceOldFirstAsync(job, WriteBookAsync, ct).ConfigureAwait(false);
            return;
        }

        // The new version is on the pen; finish the swap even if the user cancels now, to avoid a duplicate.
        foreach (var old in job.Replaces)
            await BackUpAndDeleteAsync(job, old, BackupReason.Replaced, CancellationToken.None).ConfigureAwait(false);
    }

    private async Task ReplaceOldFirstAsync(TransferJob job, Func<TransferJob, CancellationToken, Task> write,
        CancellationToken ct)
    {
        var removed = new List<BackupEntry>();
        try
        {
            foreach (var old in job.Replaces)
                removed.Add(await BackUpAndDeleteAsync(job, old, BackupReason.Replaced, ct).ConfigureAwait(false));
            await write(job, ct).ConfigureAwait(false);
        }
        catch
        {
            // Put the old version back; its backup stays in the list either way.
            foreach (var backup in removed)
            {
                try
                {
                    await _writer.WriteAsync(job.Pen.Root, _backups!.PathOf(backup), backup.FileName, null, null,
                        CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    _log.LogWarning(ex, "Could not put {File} back on the pen after a failed update", backup.FileName);
                    // The pen is gone or the name is taken; the user can still restore it from the backup list.
                }
            }
            throw;
        }
    }

    /// <summary>
    /// The name goes into the file in its place, so there is a copy for that moment. It stays among the backups only when
    /// something goes wrong, e.g. the pen is unplugged; otherwise there would be one for every changed name.
    /// </summary>
    private async Task NameAsync(TransferJob job, CancellationToken ct)
    {
        var file = job.Target!;
        Set(job, TransferState.BackingUp, 0, SizeOnPen(job.Pen.Root, file.FileName));
        var backup = await _backups!.CreateAsync(job.Pen.Root, file.FileName,
            new BackupInfo(file.Title, job.Pen.Label, BackupReason.Replaced), Progress(job), ct).ConfigureAwait(false);

        Set(job, TransferState.Verifying, 0);
        await _writer.NameSoundAsync(job.Pen.Root, file.FileName, job.NewName!, CancellationToken.None).ConfigureAwait(false);
        _backups.Delete(backup.Id);
    }

    private async Task WriteSoundAsync(TransferJob job, CancellationToken ct)
    {
        Set(job, TransferState.Copying, 0, new FileInfo(job.Sound!.LocalPath).Length);
        var outcome = await _writer.WriteAsync(job.Pen.Root, job.Sound.LocalPath, job.Sound.PenPath, Progress(job),
            () => Set(job, TransferState.Verifying, job.PhaseBytes), ct).ConfigureAwait(false);
        job.AlreadyPresent = outcome == WriteOutcome.AlreadyPresent;
    }

    private async Task WriteBookAsync(TransferJob job, CancellationToken ct)
    {
        var written = false;
        foreach (var file in job.Book!.Files)
        {
            ct.ThrowIfCancellationRequested();

            Set(job, TransferState.Downloading, 0, job.Book.TotalSize);
            var local = await _downloader.GetAsync(file, Progress(job), ct).ConfigureAwait(false);

            Set(job, TransferState.Copying, 0);
            var outcome = await _writer.WriteAsync(job.Pen.Root, local, file.FileName, Progress(job),
                () => Set(job, TransferState.Verifying, job.PhaseBytes), ct).ConfigureAwait(false);
            written |= outcome == WriteOutcome.Written;
        }
        job.AlreadyPresent = !written;
    }

    private async Task<BackupEntry> BackUpAndDeleteAsync(TransferJob job, PenFileRef file, BackupReason reason,
        CancellationToken ct)
    {
        Set(job, TransferState.BackingUp, 0, SizeOnPen(job.Pen.Root, file.FileName));
        var backup = await _backups!.CreateAsync(job.Pen.Root, file.FileName,
            new BackupInfo(file.Title, job.Pen.Label, reason), Progress(job), ct).ConfigureAwait(false);
        job.AddBackup(backup);

        // Not cancelable any more: the verified copy exists, deleting is a single quick step.
        Set(job, TransferState.Deleting, 0);
        await _writer.DeleteAsync(job.Pen.Root, file.FileName, CancellationToken.None).ConfigureAwait(false);
        return backup;
    }

    private async Task RestoreAsync(TransferJob job, CancellationToken ct)
    {
        var backup = job.Source!;
        var path = _backups!.PathOf(backup);
        if (!File.Exists(path)) throw new FileNotFoundException($"The backup of '{backup.FileName}' is missing.", path);
        if (await FileHashing.HashFileAsync(path, ct).ConfigureAwait(false) != backup.Sha256)
            throw new ChecksumMismatchException($"The backup of '{backup.FileName}' is damaged.");

        Set(job, TransferState.Copying, 0, backup.Size);
        var outcome = await _writer.WriteAsync(job.Pen.Root, path, backup.FileName, Progress(job),
            () => Set(job, TransferState.Verifying, job.PhaseBytes), ct).ConfigureAwait(false);
        job.AlreadyPresent = outcome == WriteOutcome.AlreadyPresent;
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
        if (total is { } t) job.TotalBytes = t;
        job.PhaseBytes = bytes;
        JobChanged?.Invoke(this, job);
    }

    // Synchronous progress (no SynchronizationContext capture): reported straight from the worker thread.
    private SyncProgress Progress(TransferJob job) => new(bytes =>
    {
        job.PhaseBytes = bytes;
        JobChanged?.Invoke(this, job);
    });

    public async ValueTask DisposeAsync()
    {
        CancelAll();
        _channel.Writer.TryComplete();
        await _worker.ConfigureAwait(false);
    }

    private sealed class SyncProgress(Action<long> report) : IProgress<long>
    {
        public void Report(long value) => report(value);
    }
}
