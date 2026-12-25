using System.Collections.Concurrent;

namespace PenShelf.Core.Pen;

/// <summary>Whether a pen is the one from before.</summary>
public enum PenMatch
{
    Same,
    /// <summary>It has other books.</summary>
    Another,
    /// <summary>There is nothing to go by.</summary>
    Unknown,
    /// <summary>It could not be read; another time it may.</summary>
    Unreadable,
}

/// <summary>
/// Tells whether a pen that was unplugged has come back. To the system all of them look the same, so it goes by the books: they
/// have to be exactly those from before, apart from what a transfer was just changing when the pen was unplugged. Two pens with
/// the very same books cannot be told apart.
/// </summary>
public sealed class PenMemory
{
    /// <param name="Changing">
    /// The files of the last transfer. That one was about them, so when there are no others on the pen, they are not enough to tell
    /// whose it is.
    /// </param>
    /// <param name="IsOver">The transfer has ended while the pen was connected, so it is known what it has left there.</param>
    private sealed record Seen(IReadOnlyDictionary<string, long> Books, IReadOnlySet<string> Changing, bool IsOver);

    private readonly ConcurrentDictionary<long, Seen> _seen = new();

    /// <summary>A transfer is going to change these files. Reads the pen, so it is only for the one who works with it.</summary>
    public void Remember(PenDrive pen, IEnumerable<string> changing)
    {
        if (Read(pen) is { } books) _seen[pen.Connection] = new Seen(books, changing.ToHashSet(StringComparer.OrdinalIgnoreCase), IsOver: false);
    }

    /// <summary>The transfer is over, and the pen has been there all the time.</summary>
    public void RememberEnd(PenDrive pen)
    {
        if (_seen.TryGetValue(pen.Connection, out var seen) && Read(pen) is { } books) _seen[pen.Connection] = seen with { Books = books, IsOver = true };
    }

    /// <summary>The pen has just been read. A transfer may be changing it.</summary>
    public void Remember(PenDrive pen, PenContent content)
    {
        var books = ByName(content.Files.Select(f => (f.Name, f.Size)));
        _seen.AddOrUpdate(pen.Connection, _ => new Seen(books, new HashSet<string>(), IsOver: true), (_, seen) => seen with { Books = books });
    }

    /// <summary>Reads the pen that is connected now.</summary>
    public PenMatch Match(PenDrive before, PenDrive now)
    {
        if (before.IsSameAs(now)) return PenMatch.Same;
        if ((before.TotalBytes, before.Label) != (now.TotalBytes, now.Label)) return PenMatch.Another;
        if (!_seen.TryGetValue(before.Connection, out var seen)) return PenMatch.Unknown;
        if (Read(now) is not { } books) return PenMatch.Unreadable;
        var names = books.Keys.Union(seen.Books.Keys, StringComparer.OrdinalIgnoreCase).ToList();
        var others = names.Where(name => !seen.Changing.Contains(name)).ToList();
        if (!(seen.IsOver ? names : others).All(name =>
            seen.Books.TryGetValue(name, out var size) && books.TryGetValue(name, out var sizeNow) && size == sizeNow)) return PenMatch.Another;
        if (others.Count == 0) return PenMatch.Unknown;
        // It may be unplugged again before anybody reads it.
        _seen.TryAdd(now.Connection, seen with { Books = books, IsOver = true });
        return PenMatch.Same;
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
