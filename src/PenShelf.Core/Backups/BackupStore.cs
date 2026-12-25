using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PenShelf.Core.Pen;
using PenShelf.Core.Transfers;

namespace PenShelf.Core.Backups;

public enum BackupReason
{
    /// <summary>The file was deleted from the pen.</summary>
    Deleted,
    /// <summary>The file was an older version replaced by an update.</summary>
    Replaced,
}

/// <summary>What the backup is shown as; the file name and content come from the pen.</summary>
public sealed record BackupInfo(string Title, string? PenLabel, BackupReason Reason);

/// <summary>A verified local copy of a file that was removed from a pen.</summary>
public sealed record BackupEntry(
    string Id,
    string FileName,
    long Size,
    string Sha256,
    DateTimeOffset CreatedAt,
    string? PenLabel,
    BackupReason Reason,
    string Title);

/// <summary>
/// Local copies of pen files taken before they are deleted or replaced. Each copy is verified by SHA-256 before the
/// caller may remove the original. Copies older than <see cref="Retention"/> are removed automatically.
/// </summary>
public sealed class BackupStore
{
    public static readonly TimeSpan Retention = TimeSpan.FromDays(30);
    private const long SpaceReserve = 16 * 1024 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _dir;
    private readonly string _indexFile;
    private readonly TimeProvider _time;
    private readonly Func<string, long?> _freeSpace;
    private readonly Lock _lock = new();
    private readonly ILogger _log;
    /// <summary>What the index said the last time it could be read.</summary>
    private List<BackupEntry> _entries = [];

    public BackupStore(AppPaths paths, TimeProvider? time = null, Func<string, long?>? freeSpace = null,
        ILogger? logger = null)
    {
        _log = logger ?? NullLogger.Instance;
        _dir = paths.BackupsDirectory;
        _indexFile = Path.Combine(_dir, "index.json");
        _time = time ?? TimeProvider.System;
        _freeSpace = freeSpace ?? FileHashing.FreeSpace;
    }

    /// <summary>Somebody is going to read the backup, so it stays however old it is.</summary>
    public Func<string, bool> IsNeeded { get; set; } = _ => false;

    /// <summary>Raised (on any thread) when a backup was added or removed.</summary>
    public event EventHandler? Changed;

    /// <summary>All backups, newest first.</summary>
    public IReadOnlyList<BackupEntry> List()
    {
        lock (_lock) return Entries().OrderByDescending(e => e.CreatedAt).ToList();
    }

    public bool Contains(string id) => List().Any(e => e.Id == id);

    public string PathOf(BackupEntry entry) => Path.Combine(_dir, entry.Id + ".bnl");

    /// <summary>Copies <paramref name="fileName"/> from the pen and verifies the copy; the original is not touched.</summary>
    public async Task<BackupEntry> CreateAsync(string penRoot, string fileName, BackupInfo info,
        IProgress<long>? progress, CancellationToken ct)
    {
        if (!PenWriter.IsSafePenPath(fileName))
            throw new InvalidDataException($"Refusing to back up unexpected file name '{fileName}'.");
        var source = Path.Combine(penRoot, fileName);
        Directory.CreateDirectory(_dir);

        var id = Guid.NewGuid().ToString("N");
        var target = Path.Combine(_dir, id + ".bnl");
        var part = target + ".part";
        try
        {
            long size;
            string sha;
            try
            {
                size = new FileInfo(source).Length;
                if (_freeSpace(_dir) is { } free && free < size + SpaceReserve)
                    throw new InsufficientSpaceException("Not enough space for the backup.", size + SpaceReserve, free,
                        onPen: false);
                sha = await CopyAndHashAsync(source, part, progress, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException and not InsufficientSpaceException
                                       || ex is UnauthorizedAccessException)
            {
                if (!Directory.Exists(penRoot))
                    throw new PenUnavailableException($"Pen '{penRoot}' was disconnected.", ex);
                throw;
            }

            // Read the copy back: the original may only be removed once a good copy is on this disk.
            if (new FileInfo(part).Length != size ||
                await FileHashing.HashFileAsync(part, CancellationToken.None).ConfigureAwait(false) != sha)
                throw new ChecksumMismatchException($"The backup of '{fileName}' does not match the original.", TransferError.BackupFailed);
            File.Move(part, target);

            var entry = new BackupEntry(id, fileName, size, sha, _time.GetUtcNow(), info.PenLabel, info.Reason,
                info.Title);
            lock (_lock)
            {
                Entries().Add(entry);
                Save();
            }
            Changed?.Invoke(this, EventArgs.Empty);
            Prune();
            return entry;
        }
        finally
        {
            FileHashing.TryDelete(part);
        }
    }

    public void Delete(string id) => Delete([id]);

    /// <summary>Deletes several backups at once; ids that are not there any more are skipped.</summary>
    public void Delete(IReadOnlyCollection<string> ids)
    {
        lock (_lock)
        {
            var entries = Entries();
            var known = entries.Where(e => ids.Contains(e.Id)).ToList();
            if (known.Count == 0) return;
            foreach (var entry in known)
            {
                entries.Remove(entry);
                FileHashing.TryDelete(PathOf(entry));
            }
            Save();
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Removes backups older than <see cref="Retention"/>, entries whose file is gone and old files without an entry
    /// (a damaged index never deletes recent copies).
    /// </summary>
    public void Prune()
    {
        var limit = _time.GetUtcNow() - Retention;
        var changed = false;
        // Asked outside the lock, the answer has one of its own.
        var needed = List().Where(e => e.CreatedAt < limit && IsNeeded(e.Id)).Select(e => e.Id).ToHashSet();
        lock (_lock)
        {
            var entries = Entries();
            foreach (var old in entries.Where(e => e.CreatedAt < limit && !needed.Contains(e.Id) || !File.Exists(PathOf(e))).ToList())
            {
                FileHashing.TryDelete(PathOf(old));
                entries.Remove(old);
                changed = true;
            }
            if (changed) Save();

            if (Directory.Exists(_dir))
            {
                var known = entries.Select(e => e.Id + ".bnl").ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var file in new DirectoryInfo(_dir).EnumerateFiles("*.bnl*"))
                {
                    if (known.Contains(file.Name) || file.LastWriteTimeUtc >= limit.UtcDateTime) continue;
                    FileHashing.TryDelete(file.FullName);
                }
            }
        }
        if (changed) Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Always read again, because another PenShelf may have added its backups since. An index that cannot be read must
    /// not empty the list, which would then be saved.
    /// </summary>
    private List<BackupEntry> Entries()
    {
        try
        {
            _entries = File.Exists(_indexFile) ? ReadIndex() : [];
            _entries.RemoveAll(e => e is null || !PenWriter.IsSafePenPath(e.FileName) || !IsId(e.Id));
        }
        catch (JsonException ex)
        {
            _log.LogError(ex, "Backup index is damaged; {Count} backups are known from before", _entries.Count);
            SetIndexAside();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.LogWarning(ex, "Backup index is unreadable; {Count} backups are known from before", _entries.Count);
        }
        return _entries;
    }

    /// <summary>
    /// The next backup would write a new index over the damaged one. The copies are still in the folder, and what is left of
    /// the index says what they are.
    /// </summary>
    private void SetIndexAside()
    {
        try
        {
            File.Move(_indexFile, Path.Combine(_dir, $"index-damaged-{_time.GetUtcNow():yyyyMMdd-HHmmss}.json"), overwrite: true);
            if (_entries.Count > 0) Save();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.LogWarning(ex, "The damaged index could not be set aside");
        }
    }

    private List<BackupEntry> ReadIndex()
    {
        // The other PenShelf may replace the file at the same moment.
        using var stream = new FileStream(_indexFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return JsonSerializer.Deserialize<List<BackupEntry>>(stream, JsonOptions) ?? [];
    }

    private static bool IsId(string? id) => id is { Length: 32 } && id.All(char.IsAsciiHexDigitLower);

    private void Save()
    {
        Directory.CreateDirectory(_dir);
        var tmp = _indexFile + ".tmp";
        using (var stream = File.Create(tmp))
        {
            JsonSerializer.Serialize(stream, _entries, JsonOptions);
            stream.Flush(flushToDisk: true); // a power failure could leave an empty file under the new name
        }
        File.Move(tmp, _indexFile, overwrite: true);
    }

    private static async Task<string> CopyAndHashAsync(string source, string part, IProgress<long>? progress,
        CancellationToken ct)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, useAsync: true))
        await using (var output = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20,
                         FileOptions.Asynchronous | FileOptions.WriteThrough))
        {
            var buffer = new byte[1 << 20];
            long total = 0;
            int read;
            while ((read = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                sha.AppendData(buffer, 0, read);
                await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                total += read;
                progress?.Report(total);
            }
            output.Flush(flushToDisk: true);
        }
        return Convert.ToHexStringLower(sha.GetHashAndReset());
    }
}
