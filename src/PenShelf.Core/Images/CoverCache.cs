using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace PenShelf.Core.Images;

/// <summary>Downloads book cover images once and keeps them on disk.</summary>
public sealed class CoverCache(HttpClient http, AppPaths paths, int maxConcurrency = 4, ILogger? logger = null)
{
    private readonly ILogger _log = logger ?? NullLogger.Instance;
    private readonly SemaphoreSlim _gate = new(maxConcurrency);
    private readonly ConcurrentDictionary<string, Task<string?>> _pending = new(StringComparer.Ordinal);

    /// <summary>Returns the local path of the image, or null when it cannot be downloaded; the next call tries it again.</summary>
    public async Task<string?> GetAsync(string url)
    {
        var loading = _pending.GetOrAdd(url, LoadAsync);
        string? path = null;
        try
        {
            path = await loading;
        }
        finally
        {
            if (path is null) _pending.TryRemove(KeyValuePair.Create(url, loading));
        }
        return path;
    }

    public string LocalPathFor(string url)
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(url)));
        var ext = Path.GetExtension(new Uri(url).AbsolutePath);
        if (ext.Length is 0 or > 5) ext = ".img";
        return Path.Combine(paths.CoversDirectory, hash + ext);
    }

    private async Task<string?> LoadAsync(string url)
    {
        var path = LocalPathFor(url);
        if (File.Exists(path)) return path;

        await _gate.WaitAsync();
        try
        {
            Directory.CreateDirectory(paths.CoversDirectory);
            var tmp = path + ".tmp";
            using (var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead))
            {
                response.EnsureSuccessStatusCode();
                await using var source = await response.Content.ReadAsStreamAsync();
                await using var target = File.Create(tmp);
                await source.CopyToAsync(target);
            }
            File.Move(tmp, path, overwrite: true);
            return path;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException
                                       or UnauthorizedAccessException)
        {
            // A missing cover is not an error worth surfacing; the row shows a placeholder instead.
            _log.LogDebug(ex, "Cover {Url} could not be downloaded", url);
            return null;
        }
        finally
        {
            _gate.Release();
        }
    }
}
