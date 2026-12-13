using System.Net;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System.Net.Http.Headers;

namespace PenShelf.Core.Catalog;

public enum RefreshStatus
{
    /// <summary>A new catalog was downloaded and saved.</summary>
    Updated,
    /// <summary>The server confirmed the saved catalog is current (HTTP 304).</summary>
    NotModified,
    /// <summary>The download failed; the saved catalog is returned.</summary>
    Offline,
    /// <summary>The download failed and there is no saved catalog.</summary>
    Failed,
}

public sealed record CatalogRefreshResult(BookCatalog? Catalog, RefreshStatus Status, string? Error = null);

/// <summary>Downloads one public catalog and keeps a local copy so the app also works offline.</summary>
public sealed class CatalogClient(HttpClient http, AppPaths paths, CatalogSource source, ILogger? logger = null)
{
    private readonly string _file = paths.CatalogFile(source.Id);
    private readonly string _etagFile = paths.CatalogEtagFile(source.Id);
    /// <summary>Two refreshes of one catalog would write the same files.</summary>
    private readonly SemaphoreSlim _refreshing = new(1, 1);
    private readonly ILogger _log = logger ?? NullLogger.Instance;

    public CatalogSource Source => source;

    /// <summary>
    /// Moves the catalog saved by versions that knew only the Czech one to its new place, so the app still works
    /// offline right after an update. The ETag is dropped: the next refresh downloads the catalog anew.
    /// </summary>
    public static void MoveLegacyCache(AppPaths paths, ILogger? logger = null)
    {
        try
        {
            if (File.Exists(paths.LegacyCatalogEtagFile)) File.Delete(paths.LegacyCatalogEtagFile);
            if (!File.Exists(paths.LegacyCatalogFile)) return;
            var target = paths.CatalogFile("cz");
            Directory.CreateDirectory(paths.CatalogsDirectory);
            if (File.Exists(target)) File.Delete(paths.LegacyCatalogFile);
            else File.Move(paths.LegacyCatalogFile, target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger?.LogWarning(ex, "The catalog saved by an older version could not be moved");
        }
    }

    /// <summary>Returns the saved catalog, or null when there is none or it is unreadable.</summary>
    public async Task<BookCatalog?> LoadCachedAsync(CancellationToken ct = default)
    {
        if (!File.Exists(_file)) return null;
        try
        {
            return BookCatalog.Parse(await File.ReadAllTextAsync(_file, ct));
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            _log.LogWarning(ex, "Saved catalog {Catalog} is unreadable", source.Id);
            return null;
        }
    }

    public async Task<CatalogRefreshResult> RefreshAsync(CancellationToken ct = default)
    {
        await _refreshing.WaitAsync(ct);
        try
        {
            return await DownloadAsync(ct);
        }
        finally
        {
            _refreshing.Release();
        }
    }

    private async Task<CatalogRefreshResult> DownloadAsync(CancellationToken ct)
    {
        var cached = await LoadCachedAsync(ct);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, source.Url);
            var etag = cached is not null && File.Exists(_etagFile)
                ? (await File.ReadAllTextAsync(_etagFile, ct)).Trim()
                : null;
            if (!string.IsNullOrEmpty(etag) && EntityTagHeaderValue.TryParse(etag, out var tag))
                request.Headers.IfNoneMatch.Add(tag);

            using var response = await http.SendAsync(request, ct);
            if (response.StatusCode == HttpStatusCode.NotModified && cached is not null)
            {
                _log.LogInformation("Catalog {Catalog} not modified ({Books} books)", source.Id, cached.Books.Count);
                return new CatalogRefreshResult(cached, RefreshStatus.NotModified);
            }

            response.EnsureSuccessStatusCode();
            var json = await response.Content.ReadAsStringAsync(ct);
            var catalog = BookCatalog.Parse(json);

            Directory.CreateDirectory(paths.CatalogsDirectory);
            await WriteAtomicallyAsync(_file, json, ct);
            if (response.Headers.ETag is { } newTag)
                await File.WriteAllTextAsync(_etagFile, newTag.ToString(), ct);
            else if (File.Exists(_etagFile))
                File.Delete(_etagFile);

            _log.LogInformation("Catalog {Catalog} downloaded ({Books} books)", source.Id, catalog.Books.Count);
            return new CatalogRefreshResult(catalog, RefreshStatus.Updated);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException
                                       or UnauthorizedAccessException or InvalidDataException
                                   && !ct.IsCancellationRequested)
        {
            _log.LogWarning(ex, "Catalog download failed from {Url}; using {Source}", source.Url,
                cached is null ? "nothing" : "the saved copy");
            return cached is not null
                ? new CatalogRefreshResult(cached, RefreshStatus.Offline, ex.Message)
                : new CatalogRefreshResult(null, RefreshStatus.Failed, ex.Message);
        }
    }

    private static async Task WriteAtomicallyAsync(string path, string content, CancellationToken ct)
    {
        var tmp = path + ".tmp";
        await File.WriteAllTextAsync(tmp, content, ct);
        File.Move(tmp, path, overwrite: true);
    }
}
