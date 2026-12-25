using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using PenShelf.Core.Catalog;

namespace PenShelf.App.UiTests.Fakes;

/// <summary>A small catalog whose book files are a few kB of deterministic bytes, so uploads take milliseconds.</summary>
public sealed class TestCatalog
{
    public const string Url = "https://catalog.test/catalog.json";
    public const string PolishUrl = "https://catalog.test/pl.json";

    public const string Doprava = "Doprava";
    public const string VelkaKnihaHer = "Velká kniha her";
    public const string Zverolekar = "Zvěrolékař";
    public const string Atlas = "Atlas světa pro malé cestovatele, kteří se chtějí dozvědět opravdu všechno";

    public const string Zolw = "Żółw";
    public const string Zwierzeta = "Zwierzęta";
    public const string Gry = "Wielka księga gier";

    private readonly Dictionary<string, byte[]> _contents = new(StringComparer.Ordinal);

    /// <summary>Doprava sold together with a pen: the same file under another name.</summary>
    public const string Bundle = "Doprava s tužkou";

    /// <summary>The Czech catalog, shown by default.</summary>
    /// <param name="withBundle">Has also the <see cref="Bundle"/>, as the real one has such twins.</param>
    /// <param name="twin">Another book with the same file as Doprava; there are small ones that share one.</param>
    /// <param name="more">How many more books it has ("Kniha 000", …), so that there is something to scroll.</param>
    public TestCatalog(bool withBundle = false, string? twin = null, int more = 0) : this(Url, withBundle ? Bundle : twin, more)
    {
    }

    /// <summary>
    /// The Polish catalog. Like the real one it shares an id, a number and a whole file with the Czech one:
    /// "doprava" is another book here, 2600 belongs to another title, and Gry is the same file as Velká kniha her.
    /// </summary>
    public static TestCatalog Polish() => new(PolishUrl);

    private TestCatalog(string address, string? twin = null, int more = 0)
    {
        Address = address;
        Books = address == PolishUrl
            ?
            [
                CreateBook("doprava", Zolw, "4001", "zolw_4001.bnl", 5_500, 0xAD1457, "pl"),
                CreateBook("zwierzeta", Zwierzeta, "2600", "zwierzeta_2600.bnl", 7_500, 0x00838F, "pl"),
                CreateBook("velka-kniha-her", Gry, "3000", "velka_kniha_her_3000.bnl", 6_000, 0x1565C0, "pl", contentSeed: "velka-kniha-her"),
            ]
            :
        [
            CreateBook("doprava", Doprava, "1001", "doprava_1001.bnl", 5_000, 0x2E7D32),
            CreateBook("velka-kniha-her", VelkaKnihaHer, "3000", "velka_kniha_her_3000.bnl", 6_000, 0x1565C0),
            CreateBook("zverolekar", Zverolekar, "2600", "zverolekar_2600.bnl", 7_000, 0xE65100),
            CreateBook("atlas", Atlas, null, "atlas_sveta.bnl", 8_000, 0x6A1B9A),
        ];
        if (twin is not null)
            Books = [.. Books, CreateBook("doprava-s-tuzkou", twin, null, "set_doprava_1001.bnl", 5_000, 0x558B2F, contentSeed: "doprava")];
        Books = [.. Books, .. Enumerable.Range(0, more).Select(i => CreateBook($"kniha-{i}", $"Kniha {i:000}", null, $"kniha_{i:000}.bnl", 5_000 + i, 0x2E7D32))];
        var catalog = new BookCatalog
        {
            SchemaVersion = BookCatalog.SupportedSchemaVersion,
            GeneratedAt = new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero),
            CheckedAt = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero),
            Source = "https://catalog.test",
            Books = Books.ToList(),
        };
        Json = JsonSerializer.Serialize(catalog, BookCatalog.JsonOptions);
    }

    public string Address { get; }
    public IReadOnlyList<Book> Books { get; }
    public string Json { get; }
    public IReadOnlyDictionary<string, (byte[] Data, string ContentType)> Resources => _resources;
    private readonly Dictionary<string, (byte[] Data, string ContentType)> _resources = new(StringComparer.Ordinal);

    public Book Book(string title) => Books.Single(b => b.Title == title);

    /// <summary>Exact catalog content of the book's (only) file.</summary>
    public byte[] Content(string title) => _contents[Book(title).Id];

    private Book CreateBook(string id, string title, string? number, string fileName, int size, uint color,
        string edition = "cz", string? contentSeed = null)
    {
        var data = Bytes(contentSeed ?? (edition == "cz" ? id : $"{edition}-{id}"), size);
        _contents[id] = data;
        var sha = Convert.ToHexStringLower(SHA256.HashData(data));
        var file = new BookFile
        {
            FileName = fileName,
            Url = $"https://files.test/{edition}/{fileName}",
            Size = size,
            Sha256 = sha,
            // Files are smaller than the 64 KiB prefix, so the prefix hash covers the whole file.
            PrefixSha256 = sha,
        };
        var coverUrl = $"https://covers.test/{edition}/{id}.png";
        _resources[file.Url] = (data, "application/octet-stream");
        _resources[coverUrl] = (Png(color), "image/png");
        return new Book
        {
            Id = id,
            Title = title,
            Number = number,
            PageUrl = edition == "cz" ? $"https://books.test/{id}" : $"https://books.test/{edition}/{id}",
            CoverUrl = coverUrl,
            Files = [file],
        };
    }

    /// <summary>Deterministic pseudo-random bytes; different seeds give different content.</summary>
    public static byte[] Bytes(string seed, int size)
    {
        var data = new byte[size];
        var stableSeed = seed.Aggregate(size, (hash, c) => unchecked(hash * 31 + c));
        new Random(stableSeed).NextBytes(data);
        return data;
    }

    /// <summary>Solid-color square cover, so the screenshots show which row is which.</summary>
    private static byte[] Png(uint rgb)
    {
        const int size = 64;
        using var bitmap = new WriteableBitmap(new PixelSize(size, size), new Vector(96, 96),
            PixelFormats.Bgra8888, AlphaFormat.Premul);
        using (var buffer = bitmap.Lock())
        {
            var row = Enumerable.Repeat(unchecked((int)(0xFF000000 | rgb)), size).ToArray();
            for (var y = 0; y < size; y++)
                Marshal.Copy(row, 0, buffer.Address + y * buffer.RowBytes, size);
        }
        using var stream = new MemoryStream();
        bitmap.Save(stream, PngBitmapEncoderOptions.Default);
        return stream.ToArray();
    }
}
