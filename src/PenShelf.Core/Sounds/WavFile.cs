using System.Buffers.Binary;
using System.Text;

namespace PenShelf.Core.Sounds;

/// <summary>What the header of a WAV file says.</summary>
public sealed record WavInfo(
    int Format, int Channels, int SampleRate, int BitsPerSample, int BlockAlign, long DataStart, long DataLength)
{
    public const int Pcm = 1;
    /// <summary>4 bits per sample; the format the pen records in.</summary>
    public const int ImaAdpcm = 0x11;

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
/// The little of the WAV format the app needs: reading headers, writing 16-bit PCM, and decoding what the pen records.
/// macOS cannot open those recordings, because their blocks are unusually small.
/// </summary>
public static class WavFile
{
    private const int Extensible = 0xFFFE;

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
            // A small buffer: on the pen every read counts.
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 512);
            return ReadInfo(stream);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static WavInfo? ReadInfo(Stream stream)
    {
        Span<byte> head = stackalloc byte[12];
        if (stream.ReadAtLeast(head, 12, throwOnEndOfStream: false) < 12
            || !head[..4].SequenceEqual("RIFF"u8) || !head[8..].SequenceEqual("WAVE"u8)) return null;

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
                // A recorder that was cut off leaves a wrong length behind.
                return new WavInfo(kind, channels, rate, bits, align, start, Math.Min(length, stream.Length - start));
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
            stream.Position = start + length + (length & 1);
        }
        return null;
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
    internal static void WriteHeader(Stream output, int channels, int sampleRate, long dataLength)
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
