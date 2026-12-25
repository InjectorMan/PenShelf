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
    /// <param name="IsExact">The transfer was not just changing them, so they have to be the same as well.</param>
    private sealed record Seen(IReadOnlyDictionary<string, long> Books, IReadOnlySet<string> Changing, bool IsExact = true);

    private readonly ConcurrentDictionary<long, Seen> _seen = new();

    /// <summary>
    /// A transfer is going to change these files, but not before <see cref="RememberChange"/>: a book is downloaded first, and then it
    /// has another name until it is complete. Reads the pen, so it is only for the one who works with it.
    /// </summary>
    public void RememberStart(PenDrive pen, IEnumerable<string> changing)
    {
        if (Read(pen) is { } books) _seen[pen.Connection] = new Seen(books, changing.ToHashSet(StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>From now on nobody can tell what has happened to the files of the transfer when the pen is unplugged.</summary>
    public void RememberChange(PenDrive pen)
    {
        while (_seen.TryGetValue(pen.Connection, out var seen) && seen.IsExact && !_seen.TryUpdate(pen.Connection, seen with { IsExact = false }, seen))
        {
        }
    }

    /// <summary>The transfer is over, and the pen has been there all the time.</summary>
    public void RememberEnd(PenDrive pen)
    {
        if (_seen.TryGetValue(pen.Connection, out var seen) && Read(pen) is { } books) _seen[pen.Connection] = seen with { Books = books, IsExact = true };
    }

    /// <summary>The pen has just been read. A transfer may be changing it.</summary>
    public void Remember(PenDrive pen, PenContent content)
    {
        var books = ByName(content.Files.Select(f => (f.Name, f.Size)));
        _seen.AddOrUpdate(pen.Connection, _ => new Seen(books, new HashSet<string>()), (_, seen) => seen with { Books = books });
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
        if (!(seen.IsExact ? names : others).All(name =>
            seen.Books.TryGetValue(name, out var size) && books.TryGetValue(name, out var sizeNow) && size == sizeNow)) return PenMatch.Another;
        if (others.Count == 0) return PenMatch.Unknown;
        // It may be unplugged again before anybody reads it.
        _seen.TryAdd(now.Connection, seen with { Books = books, IsExact = true });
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
