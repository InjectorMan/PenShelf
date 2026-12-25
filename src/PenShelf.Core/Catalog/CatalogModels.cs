using System.Text.Json;
using System.Text.Json.Serialization;

namespace PenShelf.Core.Catalog;

// Mirrors catalog.json schema v1 from https://github.com/TomOndrej/albi-katalog (catalog.schema.json).

public sealed record BookCatalog
{
    public const int SupportedSchemaVersion = 1;

    public int SchemaVersion { get; init; }
    public DateTimeOffset GeneratedAt { get; init; }
    public DateTimeOffset CheckedAt { get; init; }
    public string Source { get; init; } = "";
    public List<Book> Books { get; init; } = [];

    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>Parses and validates a catalog; throws <see cref="InvalidDataException"/> when it is unusable.</summary>
    public static BookCatalog Parse(string json)
    {
        BookCatalog? catalog;
        try
        {
            catalog = JsonSerializer.Deserialize<BookCatalog>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Catalog is not valid JSON.", ex);
        }

        if (catalog is null)
            throw new InvalidDataException("Catalog is empty.");
        if (catalog.SchemaVersion != SupportedSchemaVersion)
            throw new InvalidDataException($"Unsupported catalog schema version {catalog.SchemaVersion}.");
        // One bad entry must not take the others with it, and an update to a book without files would only delete the old one.
        catalog = catalog with { Books = (catalog.Books ?? []).Where(IsUsable).ToList() };
        if (catalog.Books.Count == 0)
            throw new InvalidDataException("Catalog contains no books.");
        return catalog;
    }

    private static bool IsUsable(Book? book) =>
        !string.IsNullOrWhiteSpace(book?.Title) && book.PageUrl is not null
        && book.Files is { Count: > 0 } && book.Files.All(f => f is { FileName: not null, Url: not null });
}

public sealed record Book
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public string? Number { get; init; }
    public required string PageUrl { get; init; }
    public DateTimeOffset? PageLastmod { get; init; }
    public string? CoverUrl { get; init; }
    public List<string> ImageUrls { get; init; } = [];
    public List<BookFile> Files { get; init; } = [];

    /// <summary>
    /// Identity of the book across catalogs. <see cref="Id"/> is unique only within one: the Czech and the Polish
    /// catalog share some (e.g. "globus-junior") for different books.
    /// </summary>
    [JsonIgnore]
    public string Key => PageUrl;

    public long TotalSize => Files.Sum(f => f.Size ?? 0);
}

public sealed record BookFile
{
    public required string FileName { get; init; }
    public required string Url { get; init; }
    public List<string> AltUrls { get; init; } = [];
    public long? Size { get; init; }
    public string? Sha256 { get; init; }
    public string? HeadSha256 { get; init; }
    /// <summary>SHA-256 of the first 64 KiB; missing in catalogs generated before it was introduced.</summary>
    public string? PrefixSha256 { get; init; }
}
