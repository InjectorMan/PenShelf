using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PenShelf.Core.Catalog;
using PenShelf.Core.Transfers;

namespace PenShelf.Core.Library;

/// <summary>Obtains a verified local copy of a catalog file.</summary>
public interface IBookDownloader
{
    /// <summary>Returns the path of a local file whose SHA-256 matches the catalog; downloads it if needed.</summary>
    Task<string> GetAsync(BookFile file, IProgress<long>? progress, CancellationToken ct);
}

/// <summary>
/// Local library of downloaded books (AppPaths.BooksDirectory). Files are stored as "&lt;sha256&gt;.bnl", so a book is
/// downloaded once and reused for every pen, and identical files of different books share one copy. What nobody has used
/// for <see cref="Retention"/> is removed; it can be downloaded again, and a whole catalog takes more than 20 GB.
/// </summary>
/// <param name="patience">
/// How long a download may stand still before it counts as failed. The time limit of <see cref="HttpClient"/> ends with
/// the headers, so without this a lost connection would hold up the whole queue for good.
/// </param>
public sealed class BookStore(HttpClient http, AppPaths paths, Func<string, long?>? freeSpace = null,
    ILogger? logger = null, TimeSpan? patience = null, TimeProvider? time = null) : IBookDownloader
{
    /// <summary>As long as the backups are kept (<c>BackupStore.Retention</c>).</summary>
    public static readonly TimeSpan Retention = TimeSpan.FromDays(30);

    private readonly TimeSpan _patience = patience ?? TimeSpan.FromMinutes(1);
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly ILogger _log = logger ?? NullLogger.Instance;
    private readonly Func<string, long?> _freeSpace = freeSpace ?? FileHashing.FreeSpace;

    public string PathFor(BookFile file) =>
        Path.Combine(paths.BooksDirectory, (file.Sha256 ?? throw MissingChecksum(file)) + ".bnl");

    public async Task<string> GetAsync(BookFile file, IProgress<long>? progress, CancellationToken ct)
    {
        if (file.Sha256 is null || file.Size is not { } size) throw MissingChecksum(file);
        var path = PathFor(file);

        if (File.Exists(path))
        {
            // Hashing a local file is fast; never hand a damaged copy to the pen.
            if (new FileInfo(path).Length == size &&
                await FileHashing.HashFileAsync(path, ct).ConfigureAwait(false) == file.Sha256)
            {
                MarkAsUsed(path);
                progress?.Report(size);
                return path;
            }
            FileHashing.TryDelete(path);
        }

        Directory.CreateDirectory(paths.BooksDirectory);
        if (_freeSpace(paths.BooksDirectory) is { } free && free < size)
            throw new InsufficientSpaceException("Not enough disk space for the download.", size, free, onPen: false);

        Exception? last = null;
        foreach (var url in file.AltUrls.Prepend(file.Url))
        {
            try
            {
                await DownloadAsync(url, path, file, size, progress, ct).ConfigureAwait(false);
                _log.LogInformation("Downloaded {File} ({Size} B) from {Url}", file.FileName, size, url);
                return path;
            }
            // Canceled, but not with our token: a timeout, i.e. a failed download.
            catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException
                                       && !ct.IsCancellationRequested)
            {
                _log.LogWarning(ex, "Download of {File} from {Url} failed", file.FileName, url);
                last = ex; // try the next URL with the same content
            }
        }
        if (last is ChecksumMismatchException mismatch) throw mismatch;
        throw new DownloadFailedException($"Could not download '{file.FileName}'.", last);
    }

    private async Task DownloadAsync(string url, string path, BookFile file, long size, IProgress<long>? progress,
        CancellationToken ct)
    {
        var part = path + ".part";
        try
        {
            using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using var stalled = CancellationTokenSource.CreateLinkedTokenSource(ct);
            long total = 0;
            await using (var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var target = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, useAsync: true))
            {
                var buffer = new byte[1 << 16];
                while (true)
                {
                    stalled.CancelAfter(_patience);
                    var read = await source.ReadAsync(buffer, stalled.Token).ConfigureAwait(false);
                    if (read == 0) break;
                    await target.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    hash.AppendData(buffer, 0, read);
                    total += read;
                    progress?.Report(total);
                }
            }

            var sha = Convert.ToHexStringLower(hash.GetHashAndReset());
            if (total != size || sha != file.Sha256)
                throw new ChecksumMismatchException($"Downloaded '{file.FileName}' does not match the catalog.");

            File.Move(part, path, overwrite: true);
            MarkAsUsed(path);
        }
        finally
        {
            FileHashing.TryDelete(part);
        }
    }

    /// <summary>The time of the last change says when the copy was used the last time.</summary>
    private void MarkAsUsed(string path)
    {
        try
        {
            File.SetLastWriteTimeUtc(path, _time.GetUtcNow().UtcDateTime);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Somebody holds the file; it is only going to be removed a bit earlier.
        }
    }

    /// <summary>Removes the copies not used for <see cref="Retention"/>, and what an interrupted download left behind.</summary>
    public void Prune()
    {
        var folder = new DirectoryInfo(paths.BooksDirectory);
        if (!folder.Exists) return;
        var limit = (_time.GetUtcNow() - Retention).UtcDateTime;
        foreach (var file in folder.EnumerateFiles("*.bnl*").Where(f => f.LastWriteTimeUtc < limit))
        {
            FileHashing.TryDelete(file.FullName);
            _log.LogInformation("Removed the unused copy {File} ({Size} B)", file.Name, file.Length);
        }
    }

    private static InvalidDataException MissingChecksum(BookFile f) =>
        new($"Catalog entry '{f.FileName}' has no size or checksum.");
}
