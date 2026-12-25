using System.Security.Cryptography;

namespace PenShelf.Core;

public static class FileHashing
{
    /// <summary>SHA-256 (lowercase hex) of the whole file.</summary>
    public static async Task<string> HashFileAsync(string path, CancellationToken ct)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, useAsync: true);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false));
    }

    /// <summary>SHA-256 of <paramref name="length"/> bytes starting at <paramref name="offset"/> (fewer at the end of the file).</summary>
    public static async Task<string> HashRangeAsync(string path, long offset, int length, CancellationToken ct)
    {
        var buffer = new byte[length];
        var total = 0;
        await using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1, useAsync: true))
        {
            stream.Seek(offset, SeekOrigin.Begin);
            int read;
            while (total < length && (read = await stream.ReadAsync(buffer.AsMemory(total, length - total), ct).ConfigureAwait(false)) > 0)
                total += read;
        }
        return Convert.ToHexStringLower(SHA256.HashData(buffer.AsSpan(0, total)));
    }

    /// <summary>
    /// Something else may be reading the file just now: the list of the sounds, or an antivirus. Windows then refuses to
    /// change or delete it, so it is worth waiting for a moment.
    /// </summary>
    /// <param name="needsName">
    /// The change needs the name of a file that has just been deleted. Windows keeps it until nobody reads that file any more.
    /// </param>
    public static async Task WhenFreeAsync(Action change, bool needsName = false)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                change();
                return;
            }
            catch (Exception ex) when (attempt < 10 && (IsInUse(ex) || needsName && IsNameTaken(ex)))
            {
                await Task.Delay(200).ConfigureAwait(false);
            }
        }
    }

    /// <summary>A sharing or lock violation on Windows; EWOULDBLOCK on Linux and macOS.</summary>
    private static bool IsInUse(Exception ex) =>
        ex is IOException && (OperatingSystem.IsWindows() ? (ex.HResult & 0xFFFF) is 32 or 33 : ex.HResult is 11 or 35);

    /// <summary>"File exists", "already exists" and "access denied"; which of them depends on the file system.</summary>
    private static bool IsNameTaken(Exception ex) => OperatingSystem.IsWindows() && (ex.HResult & 0xFFFF) is 80 or 183 or 5;

    /// <summary>Free space of the volume that holds <paramref name="path"/>, or null when it cannot be determined.</summary>
    public static long? FreeSpace(string path)
    {
        try
        {
            // Outside Windows every path has the root "/", which is the system disk and not the pen in /Volumes.
            // DriveInfo takes any path there and answers for the volume that holds it.
            var full = Path.GetFullPath(path);
            var volume = OperatingSystem.IsWindows() ? Path.GetPathRoot(full) : full;
            return string.IsNullOrEmpty(volume) ? null : new DriveInfo(volume).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort cleanup (e.g. the pen was unplugged); nothing else to do.
        }
    }
}
