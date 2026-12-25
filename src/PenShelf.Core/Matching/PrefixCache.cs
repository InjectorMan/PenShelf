using System.Collections.Concurrent;
using PenShelf.Core.Pen;

namespace PenShelf.Core.Matching;

/// <summary>
/// Remembers the hashes of files that have not changed since. The pen is matched again after every transfer, while the next
/// one is already writing to it, and it copes badly with both at once: this way only the new file has to be read.
/// </summary>
public sealed class PrefixCache(IPrefixReader reader) : IPrefixReader
{
    private readonly ConcurrentDictionary<(string Path, int Length, long Size, DateTime Changed), string> _known = new();
    /// <summary>
    /// Damaged files with the message of the pen. It takes long until it gives up, so they are not tried after every transfer.
    /// </summary>
    private readonly ConcurrentDictionary<(string Path, int Length, long Size, DateTime Changed), string> _damaged = new();

    public async Task<string> HashPrefixAsync(string path, int length, CancellationToken ct)
    {
        var file = new FileInfo(path);
        if (!file.Exists) return await reader.HashPrefixAsync(path, length, ct).ConfigureAwait(false); // it says why
        var key = (path, length, file.Length, file.LastWriteTimeUtc);
        if (_known.TryGetValue(key, out var hash)) return hash;
        if (_damaged.TryGetValue(key, out var problem)) throw new IOException(problem);
        try
        {
            return _known[key] = await reader.HashPrefixAsync(path, length, ct).ConfigureAwait(false);
        }
        catch (IOException ex) when (ex is not PenUnavailableException)
        {
            _damaged[key] = ex.Message;
            throw;
        }
    }

    /// <summary>
    /// Another pen may come to the same place, with files that look the same. Or the user wants everything to be read again.
    /// </summary>
    public void Clear()
    {
        _known.Clear();
        _damaged.Clear();
    }
}
