using System.Diagnostics;
using PenShelf.Core.Catalog;
using PenShelf.Core.Matching;
using PenShelf.Core.Sounds;
using PenShelf.Core.Transfers;

namespace PenShelf.Core.Pen;

public enum WriteOutcome
{
    Written,
    /// <summary>The same file was already on the pen under the target name; nothing was written.</summary>
    AlreadyPresent,
}

public interface IPenFileWriter
{
    /// <summary>Copies a local file to the pen as <paramref name="fileName"/> (a book, or a path from <see cref="PenSounds"/>); never overwrites.</summary>
    /// <param name="makeWay">
    /// Removes the old file of that name. Called only when the new one is complete and verified on the pen, still under a
    /// temporary name; without it a different file of the same name is an error.
    /// </param>
    /// <param name="reserve">
    /// Room that has to stay free on the pen; null for a file that was there until now, its room is not even checked.
    /// </param>
    Task<WriteOutcome> WriteAsync(string penRoot, string sourcePath, string fileName, IProgress<long>? progress,
        Action? onVerifying, CancellationToken ct, Func<Task>? makeWay = null, long? reserve = PenWriter.SpaceReserve);

    /// <summary>
    /// Deletes what interrupted writes left on the pen, and what macOS puts next to a file, also when somebody copies it in
    /// Finder. Nobody can see it there and it takes room. Only for the one who writes, and not during a write.
    /// </summary>
    void RemoveLeftovers(string penRoot)
    {
    }

    /// <summary>
    /// Writes a name into a recording on the pen (see <see cref="WavFile.SetTitle"/>). The file is changed in its place,
    /// so the caller makes a verified copy of it first.
    /// </summary>
    Task NameSoundAsync(string penRoot, string path, string name, CancellationToken ct);

    /// <summary>Removes such a file from the pen; one that is already gone is not an error.</summary>
    Task DeleteAsync(string penRoot, string fileName, CancellationToken ct);

    /// <summary>Free space of the pen; null when it cannot be told.</summary>
    long? FreeSpace(string penRoot);

    /// <summary>
    /// The same, but when it is less than <paramref name="wanted"/> and something has just been deleted, the system gets a
    /// moment to count that.
    /// </summary>
    Task<long?> FreeSpaceAsync(string penRoot, long wanted, CancellationToken ct) => Task.FromResult(FreeSpace(penRoot));
}

/// <summary>
/// Copies a verified local file (a book, a sound or a backup) to the pen. Existing files are never overwritten; the data
/// is written to "&lt;name&gt;.part" first, which the pen ignores, renamed when complete and then verified.
/// </summary>
public sealed class PenWriter(Func<string, long?>? freeSpace = null) : IPenFileWriter
{
    public const long SpaceReserve = 1024 * 1024;
    private const string Unfinished = ".part";
    private const int VerifyBytes = PenCatalogMatcher.PrefixSize;

    private readonly Func<string, long?> _freeSpace = freeSpace ?? FileHashing.FreeSpace;

    /// <summary>
    /// macOS counts the room of a deleted file in the background: right after the deletion it still tells the old number (on
    /// a fast disk for some 5 ms). On a nearly full pen the new version of a book would have no room then, although the old
    /// one is gone, and neither would the old one that should come back.
    /// </summary>
    private static readonly TimeSpan CountingTime = TimeSpan.FromSeconds(2);
    private long? _lastDeletion;
    /// <summary>On Windows the name of a deleted file stays taken as long as somebody still reads it.</summary>
    private static readonly TimeSpan NameTime = TimeSpan.FromSeconds(10);

    // The pen is always FAT32, so the rules must not depend on the host OS (on Linux/macOS '\' is a valid character).
    private static readonly char[] FatInvalidChars = ['\\', '/', ':', '*', '?', '"', '<', '>', '|'];

    /// <summary>A plain .bnl name for the pen's root: no path separators and nothing FAT32 rejects.</summary>
    public static bool IsSafePenFileName(string name) =>
        name.EndsWith(".bnl", StringComparison.OrdinalIgnoreCase) && IsFatName(name);

    internal static bool IsFatName(string name) => name.IndexOfAny(FatInvalidChars) < 0 && !name.Any(char.IsControl);

    /// <summary>What may be written, deleted and backed up: a book in the root or a sound in its place.</summary>
    public static bool IsSafePenPath(string path) => IsSafePenFileName(path) || PenSounds.IsSafePath(path);

    public long? FreeSpace(string penRoot) => _freeSpace(penRoot);

    public async Task<long?> FreeSpaceAsync(string penRoot, long wanted, CancellationToken ct)
    {
        while (true)
        {
            var free = _freeSpace(penRoot);
            if (free is null || free >= wanted) return free;
            if (_lastDeletion is not { } deleted || Stopwatch.GetElapsedTime(deleted) > CountingTime) return free;
            await Task.Delay(20, ct).ConfigureAwait(false);
        }
    }

    /// <summary>What is unfinished or left over takes room as well.</summary>
    private void DeleteUnfinished(string path)
    {
        if (!File.Exists(path)) return;
        FileHashing.TryDelete(path);
        _lastDeletion = Stopwatch.GetTimestamp();
    }

    public Task<WriteOutcome> WriteAsync(string penRoot, string sourcePath, BookFile file,
        IProgress<long>? progress, Action? onVerifying, CancellationToken ct) =>
        WriteAsync(penRoot, sourcePath, file.FileName, progress, onVerifying, ct);

    public void RemoveLeftovers(string penRoot)
    {
        foreach (var folder in new[] { "", PenSounds.StickerFolder + "/" })
        {
            var directory = new DirectoryInfo(Path.Combine(penRoot, folder));
            if (!directory.Exists) continue;
            foreach (var file in directory.EnumerateFiles("*" + Unfinished))
                if (IsSafePenPath(folder + file.Name[..^Unfinished.Length])) DeleteUnfinished(file.FullName);
            foreach (var file in directory.EnumerateFiles(Sidecar + "*"))
                if (IsSafePenPath(folder + file.Name[Sidecar.Length..]) && IsAppleDouble(file.FullName)) FileHashing.TryDelete(file.FullName);
        }
    }

    public async Task<WriteOutcome> WriteAsync(string penRoot, string sourcePath, string name,
        IProgress<long>? progress, Action? onVerifying, CancellationToken ct, Func<Task>? makeWay = null, long? reserve = SpaceReserve)
    {
        if (!IsSafePenPath(name))
            throw new InvalidDataException($"Refusing to write unexpected file name '{name}'.");
        if (!Directory.Exists(penRoot)) throw new PenUnavailableException($"Pen '{penRoot}' is not connected.");

        var target = Path.Combine(penRoot, name);
        var part = target + Unfinished;
        var size = new FileInfo(sourcePath).Length;

        try
        {
            if (File.Exists(target))
            {
                if (await SameContentAsync(target, sourcePath, size, ct).ConfigureAwait(false))
                    return WriteOutcome.AlreadyPresent;
                if (makeWay is null) throw new NameConflictException(name);
            }

            DeleteUnfinished(part); // leftover from an interrupted earlier attempt
            if (size + reserve is { } needed && await FreeSpaceAsync(penRoot, needed, ct).ConfigureAwait(false) is { } free && free < needed)
                throw new InsufficientSpaceException("Not enough space on the pen.", needed, free, onPen: true);

            Directory.CreateDirectory(Path.GetDirectoryName(target)!); // the folder of the sounds may be missing
            await CopyAsync(sourcePath, part, progress, ct).ConfigureAwait(false);
            onVerifying?.Invoke();
            if (!await SameContentAsync(part, sourcePath, size, ct).ConfigureAwait(false))
                throw new ChecksumMismatchException($"'{name}' was not written correctly to the pen.", TransferError.PenWrite);
            if (makeWay is not null) await makeWay().ConfigureAwait(false);
            // The name may be that of a file deleted a moment ago, by this write or by the one before.
            await FileHashing.WhenFreeAsync(() => File.Move(part, target, overwrite: false),
                needsName: _lastDeletion is { } deleted && Stopwatch.GetElapsedTime(deleted) < NameTime).ConfigureAwait(false);
            RemoveMacSidecar(target);
            return WriteOutcome.Written;
        }
        catch (Exception ex) when (ex is IOException and not (NameConflictException or InsufficientSpaceException
                                       or ChecksumMismatchException or PenUnavailableException)
                                   || ex is UnauthorizedAccessException)
        {
            if (!Directory.Exists(penRoot))
                throw new PenUnavailableException($"Pen '{penRoot}' was disconnected.", ex);
            throw;
        }
        finally
        {
            DeleteUnfinished(part);
        }
    }

    public async Task NameSoundAsync(string penRoot, string path, string name, CancellationToken ct)
    {
        if (PenSounds.StickerOf(path) is null)
            throw new InvalidDataException($"Refusing to name unexpected file '{path}'.");
        ct.ThrowIfCancellationRequested();
        if (!Directory.Exists(penRoot)) throw new PenUnavailableException($"Pen '{penRoot}' is not connected.");
        try
        {
            var target = Path.Combine(penRoot, path);
            var before = WavFile.TryReadInfo(target) ?? throw new InvalidDataException($"'{path}' cannot be read.");
            await FileHashing.WhenFreeAsync(() => WavFile.SetTitle(target, name)).ConfigureAwait(false);
            RemoveMacSidecar(target);
            var expected = before with { Title = string.IsNullOrWhiteSpace(name) ? null : name.Trim() };
            if (WavFile.TryReadInfo(target) != expected)
                throw new ChecksumMismatchException($"The name was not written correctly to '{path}'.", TransferError.PenWrite);
        }
        catch (Exception ex) when (ex is IOException and not ChecksumMismatchException or UnauthorizedAccessException)
        {
            if (!Directory.Exists(penRoot))
                throw new PenUnavailableException($"Pen '{penRoot}' was disconnected.", ex);
            throw;
        }
    }

    /// <summary>
    /// The file is not on the pen. A disk that somebody has just unplugged says that about every file, and then it would look as if
    /// this one had been deleted.
    /// </summary>
    /// <exception cref="IOException">Nobody can tell, because the pen cannot be read.</exception>
    internal static bool IsGone(string penRoot, string fileName)
    {
        var file = new FileInfo(Path.Combine(penRoot, fileName));
        if (file.Exists) return false;
        // The folder of the sounds may be missing as well.
        if (file.Directory is { Exists: true } folder && folder.EnumerateFiles().Any(f => f.Name.Equals(file.Name, StringComparison.OrdinalIgnoreCase)))
            throw new IOException($"'{fileName}' cannot be read.");
        if (!Directory.Exists(penRoot)) throw new PenUnavailableException($"Pen '{penRoot}' was disconnected.");
        return true;
    }

    public async Task DeleteAsync(string penRoot, string fileName, CancellationToken ct)
    {
        if (!IsSafePenPath(fileName))
            throw new InvalidDataException($"Refusing to delete unexpected file name '{fileName}'.");
        ct.ThrowIfCancellationRequested();
        if (!Directory.Exists(penRoot)) throw new PenUnavailableException($"Pen '{penRoot}' is not connected.");
        try
        {
            var target = Path.Combine(penRoot, fileName);
            if (IsGone(penRoot, fileName)) return;
            await FileHashing.WhenFreeAsync(() => File.Delete(target)).ConfigureAwait(false);
            _lastDeletion = Stopwatch.GetTimestamp();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (!Directory.Exists(penRoot))
                throw new PenUnavailableException($"Pen '{penRoot}' was disconnected.", ex);
            throw;
        }
    }

    /// <summary>
    /// FAT32 cannot hold the extended attributes macOS gives to new files, so macOS keeps them in a hidden "._name" file
    /// next to the book. The pen has no use for it and could take "._name.bnl" for a broken book.
    /// </summary>
    private const string Sidecar = "._";

    private static void RemoveMacSidecar(string target)
    {
        if (!OperatingSystem.IsMacOS()) return;
        FileHashing.TryDelete(Path.Combine(Path.GetDirectoryName(target)!, Sidecar + Path.GetFileName(target)));
    }

    /// <summary>Such a file for sure, not only something with a similar name.</summary>
    private static bool IsAppleDouble(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            Span<byte> start = stackalloc byte[4];
            return file.ReadAtLeast(start, start.Length, throwOnEndOfStream: false) == start.Length && start.SequenceEqual((ReadOnlySpan<byte>)[0, 5, 0x16, 7]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static async Task CopyAsync(string source, string part, IProgress<long>? progress, CancellationToken ct)
    {
        await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, useAsync: true);
        await using var output = await CreateAsync(part).ConfigureAwait(false);
        var buffer = new byte[1 << 20];
        long total = 0;
        int read;
        while ((read = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            total += read;
            progress?.Report(total);
        }
        output.Flush(flushToDisk: true);
    }

    /// <summary>On Windows somebody, e.g. an antivirus, may still hold the unfinished file of a write that ended a moment ago.</summary>
    private static async Task<FileStream> CreateAsync(string part)
    {
        FileStream? file = null;
        await FileHashing.WhenFreeAsync(() =>
        {
            FileHashing.TryDelete(part);
            file = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20, FileOptions.Asynchronous | FileOptions.WriteThrough);
        }, needsName: true).ConfigureAwait(false);
        return file!;
    }

    /// <summary>Size plus the first and last 64 KiB; reading the whole file back would double the time on the slow pen.</summary>
    private static async Task<bool> SameContentAsync(string onPen, string source, long size, CancellationToken ct)
    {
        if (new FileInfo(onPen).Length != size) return false;
        var tail = Math.Max(0, size - VerifyBytes);
        return await FileHashing.HashRangeAsync(onPen, 0, VerifyBytes, ct).ConfigureAwait(false)
               == await FileHashing.HashRangeAsync(source, 0, VerifyBytes, ct).ConfigureAwait(false)
               && await FileHashing.HashRangeAsync(onPen, tail, VerifyBytes, ct).ConfigureAwait(false)
               == await FileHashing.HashRangeAsync(source, tail, VerifyBytes, ct).ConfigureAwait(false);
    }
}
