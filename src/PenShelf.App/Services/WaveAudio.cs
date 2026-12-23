using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace PenShelf.App.Services;

/// <summary>The part of the Windows wave functions (winmm) shared by playing and recording, always with 16-bit PCM.</summary>
[SupportedOSPlatform("windows")]
internal static class WaveAudio
{
    /// <summary>The device chosen in the Windows settings (WAVE_MAPPER).</summary>
    public const uint DefaultDevice = 0xFFFFFFFF;

    /// <summary>An event is set whenever a buffer is done.</summary>
    public const uint CallbackEvent = 0x00050000;

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct Format
    {
        public ushort Tag, Channels;
        public uint Rate, BytesPerSecond;
        public ushort BlockAlign, Bits, ExtraSize;

        public static Format Pcm16(int channels, int rate) => new()
        {
            Tag = 1,
            Channels = (ushort)channels,
            Rate = (uint)rate,
            BytesPerSecond = (uint)(rate * channels * 2),
            BlockAlign = (ushort)(channels * 2),
            Bits = 16,
        };
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Header
    {
        public nint Data;
        public uint Length, Recorded;
        public nint User;
        public uint Flags, Loops;
        public nint Next, Reserved;
    }

    /// <summary>A block of sound with its header, in memory that does not move: the device keeps pointers to it.</summary>
    public sealed class Buffer : IDisposable
    {
        private const uint Done = 1;
        private static readonly int RecordedAt = (int)Marshal.OffsetOf<Header>(nameof(WaveAudio.Header.Recorded));
        private static readonly int FlagsAt = (int)Marshal.OffsetOf<Header>(nameof(WaveAudio.Header.Flags));

        public static readonly uint HeaderSize = (uint)Marshal.SizeOf<Header>();

        private readonly nint _data;

        public nint Header { get; }
        public int Length { get; }

        public Buffer(int length)
        {
            Length = length;
            _data = Marshal.AllocHGlobal(length);
            Header = Marshal.AllocHGlobal((int)HeaderSize);
            Marshal.StructureToPtr(new Header { Data = _data, Length = (uint)length }, Header, false);
        }

        public Buffer(byte[] content) : this(content.Length) => Marshal.Copy(content, 0, _data, content.Length);

        /// <summary>The device is finished with it.</summary>
        public bool IsDone => ((uint)Marshal.ReadInt32(Header, FlagsAt) & Done) != 0;

        /// <summary>Copies what was recorded; returns its length.</summary>
        public int CopyTo(byte[] target)
        {
            var size = Math.Min(Marshal.ReadInt32(Header, RecordedAt), target.Length);
            Marshal.Copy(_data, target, 0, size);
            return size;
        }

        /// <summary>
        /// Only after the device gave it back (unprepared it). When it does not, e.g. a headset that was just unplugged,
        /// a bit of lost memory is better than the device writing into what belongs to somebody else.
        /// </summary>
        public void Dispose()
        {
            Marshal.FreeHGlobal(_data);
            Marshal.FreeHGlobal(Header);
        }
    }

    public static void Check(uint result, string what)
    {
        if (result != 0) throw new SoundException($"{what} failed (error {result}).");
    }

    [DllImport("winmm.dll", ExactSpelling = true)]
    public static extern uint waveOutOpen(out nint device, uint id, in Format format, nint callback, nint instance, uint flags);

    [DllImport("winmm.dll", ExactSpelling = true)]
    public static extern uint waveOutPrepareHeader(nint device, nint header, uint size);

    [DllImport("winmm.dll", ExactSpelling = true)]
    public static extern uint waveOutUnprepareHeader(nint device, nint header, uint size);

    [DllImport("winmm.dll", ExactSpelling = true)]
    public static extern uint waveOutWrite(nint device, nint header, uint size);

    [DllImport("winmm.dll", ExactSpelling = true)]
    public static extern uint waveOutReset(nint device);

    [DllImport("winmm.dll", ExactSpelling = true)]
    public static extern uint waveOutClose(nint device);

    [DllImport("winmm.dll", ExactSpelling = true)]
    public static extern uint waveInOpen(out nint device, uint id, in Format format, nint callback, nint instance, uint flags);

    [DllImport("winmm.dll", ExactSpelling = true)]
    public static extern uint waveInPrepareHeader(nint device, nint header, uint size);

    [DllImport("winmm.dll", ExactSpelling = true)]
    public static extern uint waveInUnprepareHeader(nint device, nint header, uint size);

    [DllImport("winmm.dll", ExactSpelling = true)]
    public static extern uint waveInAddBuffer(nint device, nint header, uint size);

    [DllImport("winmm.dll", ExactSpelling = true)]
    public static extern uint waveInStart(nint device);

    [DllImport("winmm.dll", ExactSpelling = true)]
    public static extern uint waveInReset(nint device);

    [DllImport("winmm.dll", ExactSpelling = true)]
    public static extern uint waveInClose(nint device);
}
