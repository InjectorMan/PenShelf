namespace PenShelf.Core.Catalog;

/// <summary>One of the published catalogs the user can pick.</summary>
/// <param name="Id">Short stable name; used in the settings and as the cache file name, so it must be a plain word.</param>
/// <param name="Url">Where the catalog is downloaded from.</param>
/// <param name="CultureName">Culture of the book titles; decides how they are sorted.</param>
public sealed record CatalogSource(string Id, Uri Url, string CultureName)
{
    private const string BaseUrl = "https://raw.githubusercontent.com/TomOndrej/albi-katalog/main/catalogs/";

    /// <summary>All catalogs of https://github.com/TomOndrej/albi-katalog; the first is the default.</summary>
    public static IReadOnlyList<CatalogSource> Published { get; } =
    [
        new("cz", new Uri(BaseUrl + "cz.json"), "cs-CZ"),
        new("pl", new Uri(BaseUrl + "pl.json"), "pl-PL"),
        // The international site with the English Tolki edition.
        new("eu", new Uri(BaseUrl + "eu.json"), "en-US"),
    ];

    /// <summary>
    /// The catalogs to offer: the published ones, or only the one from the PENSHELF_CATALOG_URL environment variable.
    /// </summary>
    public static IReadOnlyList<CatalogSource> Resolve() =>
        Environment.GetEnvironmentVariable("PENSHELF_CATALOG_URL") is { Length: > 0 } url
            ? [new CatalogSource("custom", new Uri(url), "cs-CZ")]
            : Published;

    /// <summary>The saved choice; the first catalog when nothing was saved or the saved one no longer exists.</summary>
    public static CatalogSource FindOrDefault(IReadOnlyList<CatalogSource> sources, string? id) =>
        sources.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase)) ?? sources[0];
}
