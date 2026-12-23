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
    Task<WriteOutcome> WriteAsync(string penRoot, string sourcePath, string fileName, IProgress<long>? progress,
        Action? onVerifying, CancellationToken ct);

    /// <summary>
    /// Writes a name into a recording on the pen (see <see cref="WavFile.SetTitle"/>). The file is changed in its place,
    /// so the caller makes a verified copy of it first.
    /// </summary>
    Task NameSoundAsync(string penRoot, string path, string name, CancellationToken ct);

    /// <summary>Removes such a file from the pen; one that is already gone is not an error.</summary>
    Task DeleteAsync(string penRoot, string fileName, CancellationToken ct);
}

/// <summary>
/// Copies a verified local file (a book, a sound or a backup) to the pen. Existing files are never overwritten; the data
/// is written to "&lt;name&gt;.part" first, which the pen ignores, renamed when complete and then verified.
/// </summary>
public sealed class PenWriter(Func<string, long?>? freeSpace = null) : IPenFileWriter
{
    public const long SpaceReserve = 1024 * 1024;
    private const int VerifyBytes = PenCatalogMatcher.PrefixSize;

    private readonly Func<string, long?> _freeSpace = freeSpace ?? FileHashing.FreeSpace;

    // The pen is always FAT32, so the rules must not depend on the host OS (on Linux/macOS '\' is a valid character).
    private static readonly char[] FatInvalidChars = ['\\', '/', ':', '*', '?', '"', '<', '>', '|'];

    /// <summary>A plain .bnl name for the pen's root: no path separators and nothing FAT32 rejects.</summary>
    public static bool IsSafePenFileName(string name) =>
        name.EndsWith(".bnl", StringComparison.OrdinalIgnoreCase) && IsFatName(name);

    internal static bool IsFatName(string name) => name.IndexOfAny(FatInvalidChars) < 0 && !name.Any(char.IsControl);

    /// <summary>What may be written, deleted and backed up: a book in the root or a sound in its place.</summary>
    public static bool IsSafePenPath(string path) => IsSafePenFileName(path) || PenSounds.IsSafePath(path);

    public Task<WriteOutcome> WriteAsync(string penRoot, string sourcePath, BookFile file,
        IProgress<long>? progress, Action? onVerifying, CancellationToken ct) =>
        WriteAsync(penRoot, sourcePath, file.FileName, progress, onVerifying, ct);

    public async Task<WriteOutcome> WriteAsync(string penRoot, string sourcePath, string name,
        IProgress<long>? progress, Action? onVerifying, CancellationToken ct)
    {
        if (!IsSafePenPath(name))
            throw new InvalidDataException($"Refusing to write unexpected file name '{name}'.");
        if (!Directory.Exists(penRoot)) throw new PenUnavailableException($"Pen '{penRoot}' is not connected.");

        var target = Path.Combine(penRoot, name);
        var part = target + ".part";
        var size = new FileInfo(sourcePath).Length;

        try
        {
            if (File.Exists(target))
            {
                if (await SameContentAsync(target, sourcePath, size, ct).ConfigureAwait(false))
                    return WriteOutcome.AlreadyPresent;
                throw new NameConflictException(name);
            }

            if (_freeSpace(penRoot) is { } free && free < size + SpaceReserve)
                throw new InsufficientSpaceException("Not enough space on the pen.", size + SpaceReserve, free, onPen: true);

            Directory.CreateDirectory(Path.GetDirectoryName(target)!); // the folder of the sounds may be missing
            await CopyAsync(sourcePath, part, progress, ct).ConfigureAwait(false);
            File.Move(part, target, overwrite: false);
            RemoveMacSidecar(target);

            onVerifying?.Invoke();
            if (!await SameContentAsync(target, sourcePath, size, CancellationToken.None).ConfigureAwait(false))
            {
                FileHashing.TryDelete(target);
                throw new ChecksumMismatchException($"'{name}' was not written correctly to the pen.");
            }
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
            FileHashing.TryDelete(part);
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
            await WhenFreeAsync(() => WavFile.SetTitle(target, name)).ConfigureAwait(false);
            RemoveMacSidecar(target);
            var expected = before with { Title = string.IsNullOrWhiteSpace(name) ? null : name.Trim() };
            if (WavFile.TryReadInfo(target) != expected)
                throw new ChecksumMismatchException($"The name was not written correctly to '{path}'.");
        }
        catch (Exception ex) when (ex is IOException and not ChecksumMismatchException or UnauthorizedAccessException)
        {
            if (!Directory.Exists(penRoot))
                throw new PenUnavailableException($"Pen '{penRoot}' was disconnected.", ex);
            throw;
        }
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
            if (File.Exists(target)) await WhenFreeAsync(() => File.Delete(target)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (!Directory.Exists(penRoot))
                throw new PenUnavailableException($"Pen '{penRoot}' was disconnected.", ex);
            throw;
        }
    }

    /// <summary>
    /// Something else may be reading the file just now: the list of the sounds, or an antivirus. Windows then refuses to
    /// change or delete it, so it is worth waiting for a moment.
    /// </summary>
    private static async Task WhenFreeAsync(Action change)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                change();
                return;
            }
            catch (IOException ex) when (attempt < 10 && IsInUse(ex))
            {
                await Task.Delay(200).ConfigureAwait(false);
            }
        }
    }

    /// <summary>A sharing or lock violation on Windows; EWOULDBLOCK on Linux and macOS.</summary>
    private static bool IsInUse(IOException ex) =>
        OperatingSystem.IsWindows() ? (ex.HResult & 0xFFFF) is 32 or 33 : ex.HResult is 11 or 35;

    /// <summary>
    /// FAT32 cannot hold the extended attributes macOS gives to new files, so macOS keeps them in a hidden "._name" file
    /// next to the book. The pen has no use for it and could take "._name.bnl" for a broken book.
    /// </summary>
    private static void RemoveMacSidecar(string target)
    {
        if (!OperatingSystem.IsMacOS()) return;
        FileHashing.TryDelete(Path.Combine(Path.GetDirectoryName(target)!, "._" + Path.GetFileName(target)));
    }

    private static async Task CopyAsync(string source, string part, IProgress<long>? progress, CancellationToken ct)
    {
        FileHashing.TryDelete(part); // leftover from an interrupted earlier attempt
        await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, useAsync: true);
        await using var output = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20,
            FileOptions.Asynchronous | FileOptions.WriteThrough);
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
