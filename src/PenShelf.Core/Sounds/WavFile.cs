using System.Buffers.Binary;
using System.Text;

namespace PenShelf.Core.Sounds;

/// <summary>What the header of a WAV file says.</summary>
/// <param name="Title">Name of the sound (INAM), if somebody gave it one.</param>
public sealed record WavInfo(
    int Format, int Channels, int SampleRate, int BitsPerSample, int BlockAlign, long DataStart, long DataLength,
    string? Title = null)
{
    public const int Pcm = 1;
    /// <summary>4 bits per sample; the format the pen records in.</summary>
    public const int ImaAdpcm = 0x11;

    /// <summary>Where the next chunk begins; chunks start at even positions.</summary>
    internal long DataEnd => DataStart + DataLength + (DataLength & 1);

    /// <summary>Samples of one channel in an IMA ADPCM block: one in its header, then two in each byte.</summary>
    internal int SamplesPerBlock => (BlockAlign - 4 * Channels) * 2 / Channels + 1;

    public TimeSpan Duration
    {
        get
        {
            var samples = Format == ImaAdpcm ? DataLength / BlockAlign * SamplesPerBlock : DataLength / BlockAlign;
            return TimeSpan.FromSeconds((double)samples / SampleRate);
        }
    }
}

/// <summary>
/// The little of the WAV format the app needs: headers, names, writing 16-bit PCM, and decoding what the pen records.
/// macOS cannot open those recordings, because their blocks are unusually small.
/// </summary>
public static class WavFile
{
    private const int Extensible = 0xFFFE;

    /// <summary>The pen fills its recordings up to whole sectors.</summary>
    private const int Sector = 512;
    /// <summary>A longer list of texts does not come from here and is not worth reading from the pen.</summary>
    private const int LongestList = 4096;

    private static readonly int[] IndexSteps = [-1, -1, -1, -1, 2, 4, 6, 8];

    private static readonly int[] StepSizes =
    [
        7, 8, 9, 10, 11, 12, 13, 14, 16, 17, 19, 21, 23, 25, 28, 31, 34, 37, 41, 45, 50, 55, 60, 66, 73, 80, 88, 97, 107,
        118, 130, 143, 157, 173, 190, 209, 230, 253, 279, 307, 337, 371, 408, 449, 494, 544, 598, 658, 724, 796, 876, 963,
        1060, 1166, 1282, 1411, 1552, 1707, 1878, 2066, 2272, 2499, 2749, 3024, 3327, 3660, 4026, 4428, 4871, 5358, 5894,
        6484, 7132, 7845, 8630, 9493, 10442, 11487, 12635, 13899, 15289, 16818, 18500, 20350, 22385, 24623, 27086, 29794,
        32767,
    ];

    /// <summary>The header; null when the file is not a WAV file that makes sense or cannot be read.</summary>
    public static WavInfo? TryReadInfo(string path)
    {
        try
        {
            // A small buffer: on the pen every read counts. Nobody may delete the file meanwhile: on Windows its name would stay
            // taken until the end, and the sound that replaces it could not get it.
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 512);
            return ReadInfo(stream, out _);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <param name="titleBefore">Place of a name before the sound, where some other programs write it.</param>
    private static WavInfo? ReadInfo(Stream stream, out (long At, int Size)? titleBefore)
    {
        titleBefore = null;
        Span<byte> head = stackalloc byte[12];
        if (stream.ReadAtLeast(head, 12, throwOnEndOfStream: false) < 12
            || !head[..4].SequenceEqual("RIFF"u8) || !head[8..].SequenceEqual("WAVE"u8)) return null;

        var end = Math.Min(8L + BinaryPrimitives.ReadUInt32LittleEndian(head[4..]), stream.Length);
        string? title = null;
        (int Format, int Channels, int Rate, int Bits, int Align)? format = null;
        Span<byte> chunk = stackalloc byte[8];
        Span<byte> body = stackalloc byte[40];
        while (stream.ReadAtLeast(chunk, 8, throwOnEndOfStream: false) == 8)
        {
            long length = BinaryPrimitives.ReadUInt32LittleEndian(chunk[4..]);
            var start = stream.Position;
            if (chunk[..4].SequenceEqual("data"u8))
            {
                if (format is not var (kind, channels, rate, bits, align)) return null;
                // A recorder that was cut off leaves a wrong length behind: none yet, or more than there is.
                var rest = stream.Length - start;
                if (length > rest || length == 0 && EndOfChunks(stream, start) < stream.Length) length = rest;
                var info = new WavInfo(kind, channels, rate, bits, align, start, length);
                return info with { Title = FindTitle(stream, info.DataEnd, end) ?? title };
            }
            if (chunk[..4].SequenceEqual("fmt "u8))
            {
                var size = (int)Math.Min(length, body.Length);
                if (size < 16 || stream.ReadAtLeast(body[..size], size, throwOnEndOfStream: false) < size) return null;
                int Word(Span<byte> from, int at) => BinaryPrimitives.ReadUInt16LittleEndian(from[at..]);
                var tag = Word(body, 0);
                if (tag == Extensible && size >= 26) tag = Word(body, 24);
                var read = (Format: tag, Channels: Word(body, 2), Rate: BinaryPrimitives.ReadInt32LittleEndian(body[4..]),
                    Bits: Word(body, 14), Align: Word(body, 12));
                if (read.Channels < 1 || read.Rate < 1 || read.Align < 1
                    || read.Format == WavInfo.ImaAdpcm && read.Align <= 4 * read.Channels) return null;
                format = read;
            }
            if (chunk[..4].SequenceEqual("LIST"u8)) title = ReadTitle(stream, length, out titleBefore);
            stream.Position = start + length + (length & 1);
        }
        return null;
    }

    /// <summary>Looks for the name among the chunks after the sound.</summary>
    private static string? FindTitle(Stream stream, long position, long end)
    {
        Span<byte> chunk = stackalloc byte[8];
        while (position + 8 <= end)
        {
            stream.Position = position;
            if (stream.ReadAtLeast(chunk, 8, throwOnEndOfStream: false) < 8) return null;
            long length = BinaryPrimitives.ReadUInt32LittleEndian(chunk[4..]);
            if (chunk[..4].SequenceEqual("LIST"u8) && ReadTitle(stream, length, out _) is { } title) return title;
            position += 8 + length + (length & 1);
        }
        return null;
    }

    /// <summary>Where the chunks that begin at the position end; what is behind that is something else.</summary>
    private static long EndOfChunks(Stream stream, long position)
    {
        Span<byte> chunk = stackalloc byte[8];
        while (true)
        {
            stream.Position = position;
            if (stream.ReadAtLeast(chunk, 8, throwOnEndOfStream: false) < 8 || chunk[..4].ContainsAnyExceptInRange((byte)' ', (byte)'~'))
                return position;
            long length = BinaryPrimitives.ReadUInt32LittleEndian(chunk[4..]);
            if (position + 8 + length > stream.Length) return position;
            position += 8 + length + (length & 1);
        }
    }

    /// <summary>The name in a list of texts about the sound ("INFO"); null when there is none.</summary>
    private static string? ReadTitle(Stream stream, long length, out (long At, int Size)? place)
    {
        place = null;
        if (length is < 4 or > LongestList) return null;
        var start = stream.Position;
        var list = new byte[length];
        if (stream.ReadAtLeast(list, list.Length, throwOnEndOfStream: false) < list.Length || !list.AsSpan(0, 4).SequenceEqual("INFO"u8))
            return null;
        for (var at = 4; at + 8 <= list.Length;)
        {
            var size = BinaryPrimitives.ReadInt32LittleEndian(list.AsSpan(at + 4));
            if (size < 0 || size > list.Length - at - 8) return null;
            if (list.AsSpan(at, 4).SequenceEqual("INAM"u8))
            {
                place = (start + at + 8, size);
                var text = new string(Encoding.UTF8.GetString(list, at + 8, size).TakeWhile(c => c != '\0').Where(c => !char.IsControl(c)).ToArray());
                return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
            }
            at += 8 + size + (size & 1);
        }
        return null;
    }

    /// <summary>
    /// Writes the name into the file, behind the sound; an empty one only removes the old. The sound itself is not
    /// touched, and the file stays valid even when the work is interrupted.
    /// </summary>
    public static void SetTitle(string path, string title)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var info = ReadInfo(stream, out var titleBefore) ?? throw new InvalidDataException("Not a WAV file.");
        // The texts there are replaced and the pen fills its files up to whole sectors. Anything more could be a part of the
        // sound the header does not know about, and nobody would get it back.
        if (stream.Length - EndOfChunks(stream, info.DataEnd) > Sector)
            throw new InvalidDataException("There is more in the file than its header says.");
        var list = string.IsNullOrWhiteSpace(title) ? [] : TitleList(title.Trim());
        var end = info.DataEnd + list.Length;
        if (end - 8 > uint.MaxValue) throw new InvalidDataException("The sound is too long for a WAV file.");
        var length = info.Format == WavInfo.ImaAdpcm ? (end + Sector - 1) / Sector * Sector : end;

        stream.SetLength(Math.Max(stream.Length, length));
        stream.Position = info.DataEnd;
        stream.Write(list);
        stream.Write(new byte[length - end]);
        stream.SetLength(length);
        if (list.Length == 0 && titleBefore is var (at, size)) // it would be found again
        {
            stream.Position = at;
            stream.Write(new byte[size]);
        }
        stream.Flush(flushToDisk: true);

        // Only now does the file say that there is something behind the sound, and where the sound really ends.
        WriteNumber(stream, info.DataStart - 4, info.DataLength);
        WriteNumber(stream, 4, end - 8);
        stream.Flush(flushToDisk: true);
    }

    private static void WriteNumber(Stream stream, long position, long number)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, (uint)number);
        stream.Position = position;
        stream.Write(bytes);
    }

    private static byte[] TitleList(string title)
    {
        var text = Encoding.UTF8.GetBytes(title + "\0");
        using var list = new MemoryStream();
        using var writer = new BinaryWriter(list);
        var padding = text.Length & 1;
        writer.Write("LIST"u8);
        writer.Write(4 + 8 + text.Length + padding);
        writer.Write("INFOINAM"u8);
        writer.Write(text.Length);
        writer.Write(text);
        if (padding == 1) writer.Write((byte)0);
        return list.ToArray();
    }

    /// <summary>True for recordings made by the pen, which only <see cref="DecodeAdpcm"/> can read.</summary>
    public static bool IsPenRecording(string path) =>
        TryReadInfo(path) is { Format: WavInfo.ImaAdpcm, Channels: 1, BitsPerSample: 4 };

    /// <summary>Writes a recording made by the pen as plain 16-bit PCM.</summary>
    public static void DecodeAdpcm(string source, string target)
    {
        var info = TryReadInfo(source);
        if (info is not { Format: WavInfo.ImaAdpcm, Channels: 1, BitsPerSample: 4 })
            throw new InvalidDataException("Not a recording of the pen.");

        using var input = File.OpenRead(source);
        input.Position = info.DataStart;
        var blocks = info.DataLength / info.BlockAlign;
        using var output = File.Create(target);
        WriteHeader(output, 1, info.SampleRate, blocks * info.SamplesPerBlock * 2);

        var block = new byte[info.BlockAlign];
        var samples = new byte[info.SamplesPerBlock * 2];
        for (long i = 0; i < blocks; i++)
        {
            input.ReadExactly(block);
            DecodeBlock(block, samples);
            output.Write(samples);
        }
    }

    private static void DecodeBlock(ReadOnlySpan<byte> block, Span<byte> samples)
    {
        int value = BinaryPrimitives.ReadInt16LittleEndian(block);
        var index = Math.Clamp((int)block[2], 0, StepSizes.Length - 1);
        BinaryPrimitives.WriteInt16LittleEndian(samples, (short)value);
        var at = 2;
        foreach (var pair in block[4..])
        {
            for (var shift = 0; shift <= 4; shift += 4)
            {
                var code = pair >> shift & 0xF;
                var step = StepSizes[index];
                var difference = step >> 3;
                if ((code & 1) != 0) difference += step >> 2;
                if ((code & 2) != 0) difference += step >> 1;
                if ((code & 4) != 0) difference += step;
                value = Math.Clamp((code & 8) != 0 ? value - difference : value + difference, short.MinValue, short.MaxValue);
                index = Math.Clamp(index + IndexSteps[code & 7], 0, StepSizes.Length - 1);
                BinaryPrimitives.WriteInt16LittleEndian(samples[at..], (short)value);
                at += 2;
            }
        }
    }

    /// <summary>The 44-byte header of a 16-bit PCM file.</summary>
    public static void WriteHeader(Stream output, int channels, int sampleRate, long dataLength)
    {
        if (dataLength > uint.MaxValue - 36) throw new InvalidDataException("The sound is too long for a WAV file.");
        using var writer = new BinaryWriter(output, Encoding.ASCII, leaveOpen: true);
        writer.Write("RIFF"u8);
        writer.Write((uint)(36 + dataLength));
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)WavInfo.Pcm);
        writer.Write((short)channels);
        writer.Write(sampleRate);
        writer.Write(sampleRate * channels * 2);
        writer.Write((short)(channels * 2));
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write((uint)dataLength);
    }
}
