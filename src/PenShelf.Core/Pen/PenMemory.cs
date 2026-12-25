using System.Collections.Concurrent;

namespace PenShelf.Core.Pen;

/// <summary>
/// Tells whether a pen that was unplugged has come back. To the system all of them look the same, so it goes by the books: they
/// have to be exactly those from before, apart from what the last transfer was changing. Two pens with the very same books
/// cannot be told apart.
/// </summary>
public sealed class PenMemory
{
    private sealed record Seen(IReadOnlyDictionary<string, long> Books, IReadOnlySet<string> Changing);

    private readonly ConcurrentDictionary<long, Seen> _seen = new();

    /// <summary>A transfer is going to change these files. Reads the pen, so it is only for the one who works with it.</summary>
    public void Remember(PenDrive pen, IEnumerable<string> changing)
    {
        if (Read(pen) is { } books) _seen[pen.Connection] = new Seen(books, changing.ToHashSet(StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>The pen has just been read. A transfer may be changing it.</summary>
    public void Remember(PenDrive pen, PenContent content)
    {
        var books = ByName(content.Files.Select(f => (f.Name, f.Size)));
        _seen.AddOrUpdate(pen.Connection, _ => new Seen(books, new HashSet<string>()), (_, seen) => seen with { Books = books });
    }

    /// <summary>Reads the pen that is connected now.</summary>
    /// <returns>False also when nobody can tell, e.g. because there are no other books.</returns>
    public bool IsSame(PenDrive before, PenDrive now)
    {
        if (before.IsSameAs(now)) return true;
        if ((before.TotalBytes, before.Label) != (now.TotalBytes, now.Label)) return false;
        if (!_seen.TryGetValue(before.Connection, out var seen) || Read(now) is not { } books) return false;
        var others = books.Keys.Union(seen.Books.Keys, StringComparer.OrdinalIgnoreCase).Where(name => !seen.Changing.Contains(name)).ToList();
        return others.Count > 0 && others.All(name => seen.Books.TryGetValue(name, out var size) && books.TryGetValue(name, out var sizeNow) && size == sizeNow);
    }

    private static Dictionary<string, long>? Read(PenDrive pen)
    {
        try
        {
            return ByName(PenContentReader.Books(new DirectoryInfo(pen.Root)).Select(f => (f.Name, f.Length)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static Dictionary<string, long> ByName(IEnumerable<(string Name, long Size)> files)
    {
        var books = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, size) in files) books[name] = size;
        return books;
    }
}
