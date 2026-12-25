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
/// downloaded once and reused for every pen, and identical files of different books share one copy.
/// </summary>
/// <param name="patience">
/// How long a download may stand still before it counts as failed. The time limit of <see cref="HttpClient"/> ends with
/// the headers, so without this a lost connection would hold up the whole queue for good.
/// </param>
public sealed class BookStore(HttpClient http, AppPaths paths, Func<string, long?>? freeSpace = null,
    ILogger? logger = null, TimeSpan? patience = null) : IBookDownloader
{
    private readonly TimeSpan _patience = patience ?? TimeSpan.FromMinutes(1);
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
        }
        finally
        {
            FileHashing.TryDelete(part);
        }
    }

    private static InvalidDataException MissingChecksum(BookFile f) =>
        new($"Catalog entry '{f.FileName}' has no size or checksum.");
}
