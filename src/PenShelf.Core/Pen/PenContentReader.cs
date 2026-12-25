using PenShelf.Core.Sounds;

namespace PenShelf.Core.Pen;

public sealed record PenFile(string Name, long Size, DateTimeOffset LastWriteTime);

public sealed record PenContent(
    IReadOnlyList<PenFile> Files,
    long TotalBytes,
    long FreeBytes,
    bool UpdateFilePresent)
{
    /// <summary>The user's own recordings and songs.</summary>
    public IReadOnlyList<PenSound> Sounds { get; init; } = [];

    public long BooksBytes => Files.Sum(f => f.Size);
    public long UsedBytes => Math.Max(0, TotalBytes - FreeBytes);
}

/// <summary>The pen disappeared or could not be read.</summary>
public sealed class PenUnavailableException(string message, Exception? inner = null) : IOException(message, inner);

public static class PenContentReader
{
    /// <summary>Firmware update file; the pen applies it on the next power-on (name case varies).</summary>
    public const string UpdateFileName = "UpdateA.chp";

    private static readonly EnumerationOptions RootOnly = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = true,
        MatchCasing = MatchCasing.CaseInsensitive,
        MatchType = MatchType.Simple,
        AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
    };

    public static Task<PenContent> ReadAsync(PenDrive pen, CancellationToken ct = default) =>
        Task.Run(() => Read(pen), ct);

    /// <summary>
    /// Lists the books in the pen's root and the user's own sounds. Only directory metadata and the headers of the
    /// recordings are read, never whole files.
    /// </summary>
    public static PenContent Read(PenDrive pen)
    {
        try
        {
            var root = new DirectoryInfo(pen.Root);
            if (!root.Exists) throw new PenUnavailableException($"Pen root '{pen.Root}' does not exist.");

            var files = Books(root)
                .Select(f => new PenFile(f.Name, f.Length, new DateTimeOffset(f.LastWriteTimeUtc, TimeSpan.Zero)))
                .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var updatePending = root.EnumerateFiles("*.chp", RootOnly)
                .Any(f => f.Name.Equals(UpdateFileName, StringComparison.OrdinalIgnoreCase));

            var (total, free) = ReadSpace(pen);
            return new PenContent(files, total, free, updatePending) { Sounds = PenSounds.Read(pen.Root) };
        }
        catch (Exception ex) when (ex is IOException and not PenUnavailableException or UnauthorizedAccessException)
        {
            throw new PenUnavailableException($"Pen '{pen.Root}' could not be read: {ex.Message}", ex);
        }
    }

    internal static IEnumerable<FileInfo> Books(DirectoryInfo root) =>
        root.EnumerateFiles("*.bnl", RootOnly).Where(f => f.Name.EndsWith(".bnl", StringComparison.OrdinalIgnoreCase));

    public static (long Total, long Free) ReadSpace(PenDrive pen)
    {
        try
        {
            var drive = new DriveInfo(pen.Root);
            if (drive.IsReady) return (drive.TotalSize, drive.AvailableFreeSpace);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            // Not a drive root (e.g. a test folder) or the volume is busy: fall back to the detected values.
        }
        return (pen.TotalBytes, pen.FreeBytes);
    }
}
