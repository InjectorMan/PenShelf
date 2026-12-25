using PenShelf.Core.Catalog;
using PenShelf.Core.Pen;

namespace PenShelf.Core.Matching;

public enum MatchKind
{
    /// <summary>Same size and same content prefix as a catalog file: the current version.</summary>
    Current,
    /// <summary>Not identical to any catalog file, but the name or number points to a catalog book.</summary>
    Older,
    /// <summary>No relation to the catalog found.</summary>
    Unknown,
}

/// <param name="Books">Matching books: all books sharing the content for <see cref="MatchKind.Current"/>,
/// the candidates for <see cref="MatchKind.Older"/> (more than one = ambiguous), empty for unknown files.
/// They all come from one catalog.</param>
/// <param name="Duplicate">Another file on the pen has the same content and comes first by name.</param>
public sealed record PenFileMatch(PenFile File, MatchKind Kind, IReadOnlyList<Book> Books, bool Duplicate = false)
{
    /// <summary>The pen gives an error when the file is read, so nothing is known about its content.</summary>
    public bool IsUnreadable { get; init; }
}

public readonly record struct MatchProgress(int Done, int Total);

public static class PenCatalogMatcher
{
    public const int PrefixSize = 64 * 1024;
    public const int HeadSize = 1024 * 1024;

    /// <summary>
    /// Older pen files that an update of each book may replace: only files whose candidates are one book, or several
    /// catalog entries with the very same files (e.g. a book also sold in a bundle with the pen). Really ambiguous
    /// files ("maybe A / B") are never removed automatically. The key is <see cref="Book.Key"/>.
    /// </summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<PenFile>> ReplaceableOlderFiles(
        IEnumerable<PenFileMatch> matches) =>
        matches.Where(m => m.Kind == MatchKind.Older && IsSingleContent(m.Books))
            .SelectMany(m => m.Books.Select(b => (b.Key, m.File)))
            .GroupBy(x => x.Key, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, IReadOnlyList<PenFile> (g) => g.Select(x => x.File).ToList(),
                StringComparer.Ordinal);

    /// <summary>True for one book, or for several books whose files are identical (so they are one content).</summary>
    public static bool IsSingleContent(IReadOnlyList<Book> books)
    {
        if (books.Count == 1) return true;
        if (books.Count == 0) return false;
        var first = ContentKey(books[0]);
        return first.Length > 0 && books.All(b => ContentKey(b) == first);
    }

    /// <summary>
    /// Identity of the files of a book: the same for a book and its bundle with the pen, empty for a book without files.
    /// </summary>
    public static string ContentKey(Book book) =>
        string.Join('|', book.Files.Select(CatalogIndex.ContentId).Order(StringComparer.Ordinal));

    /// <summary>Pairs the pen files with the books of all catalogs, so a pen is recognized whichever is shown.</summary>
    /// <param name="catalogs">The catalog the user picked first: it wins when several match equally well.</param>
    public static async Task<IReadOnlyList<PenFileMatch>> MatchAsync(
        string penRoot, PenContent content, IReadOnlyList<BookCatalog> catalogs, IPrefixReader reader,
        IProgress<MatchProgress>? progress = null, CancellationToken ct = default)
    {
        var indexes = catalogs.Select(c => new CatalogIndex(c)).ToList();
        var toVerify = content.Files.Where(f => indexes.Any(i => i.BySize.ContainsKey(f.Size))).ToList();
        var done = 0;
        progress?.Report(new MatchProgress(0, toVerify.Count));

        var results = new List<(PenFileMatch Match, string? ContentId)>(content.Files.Count);
        foreach (var file in content.Files)
        {
            ct.ThrowIfCancellationRequested();
            string? contentId = null;
            IReadOnlyList<Book>? exact = null;

            if (indexes.Any(i => i.BySize.ContainsKey(file.Size)))
            {
                // The pen cannot handle parallel reads well, so files are verified one after another.
                try
                {
                    (exact, contentId) = await VerifyAsync(Path.Combine(penRoot, file.Name), file.Size, indexes, reader, ct)
                        .ConfigureAwait(false);
                }
                catch (IOException ex) when (ex is not PenUnavailableException)
                {
                    // One damaged file is no reason to give up the whole pen.
                    results.Add((new PenFileMatch(file, MatchKind.Unknown, []) { IsUnreadable = true }, null));
                    continue;
                }
                finally
                {
                    progress?.Report(new MatchProgress(++done, toVerify.Count));
                }
            }

            var match = exact is not null
                ? new PenFileMatch(file, MatchKind.Current, exact)
                : MatchByName(file, indexes);
            results.Add((match, contentId));
        }

        // The first file (by name) with a given content is the original, the others are duplicates.
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return results
            .OrderBy(r => r.Match.File.Name, StringComparer.OrdinalIgnoreCase)
            .Select(r => r.ContentId is not null && !seen.Add(r.ContentId) ? r.Match with { Duplicate = true } : r.Match)
            .OrderBy(m => m.File.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static async Task<(IReadOnlyList<Book>? Books, string? ContentId)> VerifyAsync(
        string path, long size, IReadOnlyList<CatalogIndex> indexes, IPrefixReader reader, CancellationToken ct)
    {
        // Shared by all catalogs: each hash is read from the pen at most once per file.
        string? prefix = null, head = null;
        foreach (var (index, file) in indexes.SelectMany(i =>
                     i.BySize.GetValueOrDefault(size, []).Select(c => (Index: i, c.File))))
        {
            bool same;
            if (file.PrefixSha256 is not null)
            {
                prefix ??= await reader.HashPrefixAsync(path, PrefixSize, ct).ConfigureAwait(false);
                same = file.PrefixSha256 == prefix;
            }
            else if (file.HeadSha256 is not null)
            {
                // Catalog saved before prefixSha256 existed: fall back to the slower 1 MiB hash.
                head ??= await reader.HashPrefixAsync(path, HeadSize, ct).ConfigureAwait(false);
                same = file.HeadSha256 == head;
            }
            else
            {
                continue; // nothing to verify against
            }

            if (same)
            {
                var id = CatalogIndex.ContentId(file);
                return (index.BooksByContent[id], id);
            }
        }
        return (null, null);
    }

    /// <summary>How well a file name points to books; a stronger match in one catalog beats a weaker one in another.</summary>
    private enum NameMatch
    {
        None,
        LostLetters,
        /// <summary>Only the number: the editions in other languages reuse some numbers for other books.</summary>
        Number,
        Name,
        NumberAndName,
    }

    private static PenFileMatch MatchByName(PenFile file, IReadOnlyList<CatalogIndex> indexes)
    {
        // MaxBy returns the first maximum, so the picked catalog wins a tie.
        var (strength, books) = indexes.Select(i => MatchByName(file, i)).MaxBy(m => m.Strength);
        return strength == NameMatch.None
            ? new PenFileMatch(file, MatchKind.Unknown, [])
            : new PenFileMatch(file, MatchKind.Older, books);
    }

    private static (NameMatch Strength, IReadOnlyList<Book> Books) MatchByName(PenFile file, CatalogIndex index)
    {
        var byName = index.ByKey.GetValueOrDefault(FileNameKey.Key(file.Name), []);
        List<Book> byLostLetters = byName.Count == 0 && FileNameKey.LostLetterPattern(file.Name) is { } pattern
            ? index.ByKey.Where(kv => pattern.IsMatch(kv.Key)).SelectMany(kv => kv.Value).DistinctBy(b => b.Key).ToList()
            : [];
        if (FileNameKey.Number(file.Name) is { } number && index.ByNumber.TryGetValue(number, out var byNumber))
        {
            var nameAgrees = byNumber.Any(n => byName.Concat(byLostLetters).Any(b => b.Key == n.Key));
            return (nameAgrees ? NameMatch.NumberAndName : NameMatch.Number, byNumber);
        }
        if (byName.Count > 0) return (NameMatch.Name, byName);
        return byLostLetters.Count > 0 ? (NameMatch.LostLetters, byLostLetters) : (NameMatch.None, []);
    }

    private sealed class CatalogIndex
    {
        public Dictionary<long, List<(BookFile File, Book Book)>> BySize { get; } = [];
        public Dictionary<string, List<Book>> BooksByContent { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, List<Book>> ByNumber { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, List<Book>> ByKey { get; } = new(StringComparer.Ordinal);

        public static string ContentId(BookFile f) => f.Sha256 ?? "url:" + f.Url;

        public CatalogIndex(BookCatalog catalog)
        {
            foreach (var book in catalog.Books)
            {
                foreach (var file in book.Files)
                {
                    if (file.Size is { } size) Add(BySize, size, (file, book));
                    AddBook(BooksByContent, ContentId(file), book);
                    AddBook(ByKey, FileNameKey.Key(file.FileName), book);
                    // Some books have no number in the catalog, only in their file names.
                    if (FileNameKey.Number(file.FileName) is { } fileNumber) AddBook(ByNumber, fileNumber, book);
                }
                AddBook(ByKey, FileNameKey.Key(book.Title), book);
                if (book.Number is { } n) AddBook(ByNumber, n, book);
            }
            ByKey.Remove("");
        }

        private static void Add<TKey, TValue>(Dictionary<TKey, List<TValue>> map, TKey key, TValue value)
            where TKey : notnull
        {
            if (!map.TryGetValue(key, out var list)) map[key] = list = [];
            list.Add(value);
        }

        private static void AddBook(Dictionary<string, List<Book>> map, string key, Book book)
        {
            if (!map.TryGetValue(key, out var list)) map[key] = list = [];
            if (!list.Any(b => b.Key == book.Key)) list.Add(book);
        }
    }
}
