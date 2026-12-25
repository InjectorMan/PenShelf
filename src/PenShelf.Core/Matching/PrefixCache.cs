using System.Collections.Concurrent;

namespace PenShelf.Core.Matching;

/// <summary>
/// Remembers the hashes of files that have not changed since. The pen is matched again after every transfer, while the next
/// one is already writing to it, and it copes badly with both at once: this way only the new file has to be read.
/// </summary>
public sealed class PrefixCache(IPrefixReader reader) : IPrefixReader
{
    private readonly ConcurrentDictionary<(string Path, int Length, long Size, DateTime Changed), string> _known = new();

    public async Task<string> HashPrefixAsync(string path, int length, CancellationToken ct)
    {
        var file = new FileInfo(path);
        if (!file.Exists) return await reader.HashPrefixAsync(path, length, ct).ConfigureAwait(false); // it says why
        var key = (path, length, file.Length, file.LastWriteTimeUtc);
        if (_known.TryGetValue(key, out var hash)) return hash;
        return _known[key] = await reader.HashPrefixAsync(path, length, ct).ConfigureAwait(false);
    }

    /// <summary>Another pen may come to the same place, with files that look the same.</summary>
    public void Clear() => _known.Clear();
}
