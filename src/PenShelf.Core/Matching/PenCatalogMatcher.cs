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

    /// <summary>
    /// The name only hints at the book: another edition has one of that name or number, too, or the book has a different
    /// number. Such a file may be shown as an older version, but nothing may take its place.
    /// </summary>
    public bool IsDoubtful { get; init; }

    /// <summary>The file certainly is an older version of one book, so an update can replace it.</summary>
    public bool IsReplaceable => Kind == MatchKind.Older && !IsDoubtful && PenCatalogMatcher.IsSingleContent(Books);
}

public readonly record struct MatchProgress(int Done, int Total);

public static class PenCatalogMatcher
{
    public const int PrefixSize = 64 * 1024;
    public const int HeadSize = 1024 * 1024;

    /// <summary>
    /// Older pen files that an update of each book may replace: only files whose candidates are one book, or several
    /// catalog entries with the very same files (e.g. a book also sold in a bundle with the pen). Really ambiguous
    /// files ("maybe A / B") and doubtful ones are never removed automatically. The key is <see cref="Book.Key"/>.
    /// </summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<PenFile>> ReplaceableOlderFiles(
        IEnumerable<PenFileMatch> matches) =>
        matches.Where(m => m.IsReplaceable)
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
    /// <param name="isComplete">
    /// These are all the catalogs. When one is missing, a file may belong to it, and so may the whole pen.
    /// </param>
    public static async Task<IReadOnlyList<PenFileMatch>> MatchAsync(
        string penRoot, PenContent content, IReadOnlyList<BookCatalog> catalogs, IPrefixReader reader,
        IProgress<MatchProgress>? progress = null, CancellationToken ct = default, bool isComplete = true)
    {
        var indexes = catalogs.Select(c => new CatalogIndex(c)).ToList();
        var toVerify = content.Files.Where(f => indexes.Any(i => i.BySize.ContainsKey(f.Size))).ToList();
        var done = 0;
        progress?.Report(new MatchProgress(0, toVerify.Count));

        var results = new List<(PenFile File, IReadOnlyList<Book>? Exact, string? ContentId, bool IsUnreadable)>(content.Files.Count);
        foreach (var file in content.Files)
        {
            ct.ThrowIfCancellationRequested();
            if (!indexes.Any(i => i.BySize.ContainsKey(file.Size)))
            {
                results.Add((file, null, null, false));
                continue;
            }
            try
            {
                // The pen cannot handle parallel reads well, so files are verified one after another.
                var (exact, contentId) = await VerifyAsync(Path.Combine(penRoot, file.Name), file.Size, indexes, reader, ct)
                    .ConfigureAwait(false);
                results.Add((file, exact, contentId, false));
            }
            catch (IOException ex) when (ex is not PenUnavailableException)
            {
                // One damaged file is no reason to give up the whole pen.
                results.Add((file, null, null, true));
            }
            finally
            {
                progress?.Report(new MatchProgress(++done, toVerify.Count));
            }
        }

        var names = results.Where(r => r.Exact is null && !r.IsUnreadable)
            .ToDictionary(r => r.File, r => indexes.Select(i => MatchByName(r.File, i)).ToList());
        var home = Home.Of(results.Select(r => indexes.Select((index, i) =>
            r.ContentId is { } id ? index.BooksByContent.ContainsKey(id)
            : names.TryGetValue(r.File, out var its) && its[i].Strength >= NameMatch.NumberAndName).ToList()).ToList(), isComplete);

        // The first file (by name) with a given content is the original, the others are duplicates.
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return results.OrderBy(r => r.File.Name, StringComparer.OrdinalIgnoreCase)
            .Select(r =>
                r.IsUnreadable ? new PenFileMatch(r.File, MatchKind.Unknown, []) { IsUnreadable = true }
                : r.Exact is { } books ? new PenFileMatch(r.File, MatchKind.Current, books, Duplicate: !seen.Add(r.ContentId!))
                : MatchByName(r.File, names[r.File], home))
            .ToList();
    }

    /// <summary>
    /// The edition the pen belongs to. The editions have some names and numbers in common for different books, so a name or a
    /// number alone means something only within one of them.
    /// </summary>
    /// <param name="Index">The one most files certainly come from; null when that cannot be told.</param>
    /// <param name="IsOnly">No file certainly comes from another one.</param>
    /// <param name="IsComplete">All catalogs are known.</param>
    private readonly record struct Home(int? Index, bool IsOnly, bool IsComplete)
    {
        /// <param name="files">For each file, which of the catalogs it certainly comes from.</param>
        public static Home Of(List<List<bool>> files, bool isComplete)
        {
            var counts = files.Count == 0 ? [] : files[0].Select((_, i) => files.Count(f => f[i])).ToList();
            var most = counts.DefaultIfEmpty().Max();
            // Without the right catalog the pen would seem to belong to the one that knows a few of its files.
            var isKnown = most > 0 && counts.Count(n => n == most) == 1 && (isComplete || most * 2 > files.Count);
            var index = isKnown ? counts.IndexOf(most) : -1;
            return new Home(isKnown ? index : null, isKnown && files.All(f => f[index] || !f.Contains(true)), isComplete);
        }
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
        /// <summary>The name fits, but the book has another number than the file.</summary>
        NameWithOtherNumber,
        /// <summary>Only the number: the editions in other languages reuse some numbers for other books.</summary>
        Number,
        Name,
        NumberAndName,
        /// <summary>The very name the file has in the catalog; an update most often keeps it.</summary>
        FileName,
    }

    /// <param name="matches">What each catalog says about the name, the picked one first.</param>
    private static PenFileMatch MatchByName(PenFile file, List<(NameMatch Strength, IReadOnlyList<Book> Books)> matches, Home home)
    {
        if (matches.Count == 0) return new PenFileMatch(file, MatchKind.Unknown, []);
        // MaxBy returns the first maximum, so a tie goes to the edition of the pen, and after it to the picked catalog.
        var best = Enumerable.Range(0, matches.Count).OrderByDescending(i => i == home.Index).MaxBy(i => matches[i].Strength);
        var (strength, books) = matches[best];
        if (strength == NameMatch.None) return new PenFileMatch(file, MatchKind.Unknown, []);

        var contents = books.Select(ContentKey).ToHashSet(StringComparer.Ordinal);
        var hasRival = matches.Where((m, i) => i != best && m.Strength == strength).Any(m => !contents.SetEquals(m.Books.Select(ContentKey)));
        var isCertain = strength switch
        {
            NameMatch.NameWithOtherNumber => false,
            >= NameMatch.NumberAndName => (home.IsComplete || home.Index is not null) && (!hasRival || home.IsOnly && home.Index == best),
            // The catalog that is missing may have the same number or name for another book.
            _ => home.IsComplete && !hasRival && best == (home.Index ?? 0),
        };
        return new PenFileMatch(file, MatchKind.Older, books) { IsDoubtful = !isCertain };
    }

    private static bool HasNumber(Book book) =>
        book.Number is not null || book.Files.Any(f => FileNameKey.Number(f.FileName) is not null);

    /// <summary>What the name points to, together with the books that have the very same content under another name.</summary>
    private static (NameMatch Strength, IReadOnlyList<Book> Books) MatchByName(PenFile file, CatalogIndex index)
    {
        var (strength, books) = FindByName(file, index);
        return (strength, books.Concat(books.SelectMany(b => index.ByWholeContent[ContentKey(b)])).DistinctBy(b => b.Key).ToList());
    }

    private static (NameMatch Strength, IReadOnlyList<Book> Books) FindByName(PenFile file, CatalogIndex index)
    {
        if (index.ByFileName.TryGetValue(file.Name, out var byFileName)) return (NameMatch.FileName, byFileName);
        var byName = index.ByKey.GetValueOrDefault(FileNameKey.Key(file.Name), []);
        List<Book> byLostLetters = byName.Count == 0 && FileNameKey.LostLetterPattern(file.Name) is { } pattern
            ? index.ByKey.Where(kv => pattern.IsMatch(kv.Key)).SelectMany(kv => kv.Value).DistinctBy(b => b.Key).ToList()
            : [];
        var number = FileNameKey.Number(file.Name);
        if (number is not null && index.ByNumber.TryGetValue(number, out var byNumber))
        {
            var nameAgrees = byNumber.Any(n => byName.Concat(byLostLetters).Any(b => b.Key == n.Key));
            return (nameAgrees ? NameMatch.NumberAndName : NameMatch.Number, byNumber);
        }
        var books = byName.Count > 0 ? byName : byLostLetters;
        if (books.Count == 0) return (NameMatch.None, []);
        if (number is not null && books.Any(HasNumber)) return (NameMatch.NameWithOtherNumber, books);
        return (byName.Count > 0 ? NameMatch.Name : NameMatch.LostLetters, books);
    }

    private sealed class CatalogIndex
    {
        public Dictionary<long, List<(BookFile File, Book Book)>> BySize { get; } = [];
        public Dictionary<string, List<Book>> BooksByContent { get; } = new(StringComparer.Ordinal);
        /// <summary>By all the files of the book, see <see cref="ContentKey"/>: it and its bundle with the pen.</summary>
        public Dictionary<string, List<Book>> ByWholeContent { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, List<Book>> ByNumber { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, List<Book>> ByKey { get; } = new(StringComparer.Ordinal);
        /// <summary>FAT32 does not care about the case.</summary>
        public Dictionary<string, List<Book>> ByFileName { get; } = new(StringComparer.OrdinalIgnoreCase);

        public static string ContentId(BookFile f) => f.Sha256 ?? "url:" + f.Url;

        public CatalogIndex(BookCatalog catalog)
        {
            foreach (var book in catalog.Books)
            {
                AddBook(ByWholeContent, ContentKey(book), book);
                foreach (var file in book.Files)
                {
                    if (file.Size is { } size) Add(BySize, size, (file, book));
                    AddBook(BooksByContent, ContentId(file), book);
                    AddBook(ByFileName, file.FileName, book);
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
