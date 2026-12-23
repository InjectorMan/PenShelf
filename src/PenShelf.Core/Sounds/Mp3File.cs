namespace PenShelf.Core.Sounds;

/// <summary>The little of the MP3 format the app needs.</summary>
public static class Mp3File
{
    private const int HeaderSize = 10;

    /// <summary>Removes the tags (ID3v2) before the sound, because some pens stumble over them.</summary>
    /// <exception cref="InvalidDataException">There is no MPEG sound behind them; the file stays as it was.</exception>
    public static void RemoveTags(string path)
    {
        var temporary = path + ".tmp";
        try
        {
            using (var input = File.OpenRead(path))
            {
                var start = FindSound(input);
                if (start == 0) return;
                input.Position = start;
                using var output = File.Create(temporary);
                input.CopyTo(output);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            FileHashing.TryDelete(temporary);
        }
    }

    private static long FindSound(Stream stream)
    {
        Span<byte> head = stackalloc byte[HeaderSize];
        long start = 0;
        while (true)
        {
            stream.Position = start;
            var read = stream.ReadAtLeast(head, HeaderSize, throwOnEndOfStream: false);
            if (read == HeaderSize && head[..3].SequenceEqual("ID3"u8))
            {
                // Seven bits in each byte; the flag says that there is a copy of the header at the end.
                var size = head[6] << 21 | head[7] << 14 | head[8] << 7 | head[9];
                start += HeaderSize + size + ((head[5] & 0x10) != 0 ? HeaderSize : 0);
                continue;
            }
            // Every frame begins with eleven ones.
            return read >= 2 && head[0] == 0xFF && (head[1] & 0xE0) == 0xE0 ? start
                : throw new InvalidDataException("There is no MPEG sound in the file.");
        }
    }
}
