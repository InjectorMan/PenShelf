using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace PenShelf.App.Services;

/// <summary>
/// The few calls of Windows Media Foundation needed to read sounds and to make an MP3. There is no wrapper for them in
/// .NET, so the methods are called by their position in the interface, which never changes.
/// </summary>
[SupportedOSPlatform("windows")]
internal static unsafe class MediaFoundation
{
    private const uint Version = 0x00020070;
    /// <summary>MFT_ENUM_FLAG_ALL without those that have to be unlocked first (FIELDOFUSE), and SORTANDFILTER.</summary>
    private const uint UsableEncoders = 0x77;

    private static readonly Guid MajorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    private static readonly Guid Subtype = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    private static readonly Guid ChannelCount = new("37e48bf5-645e-4c5b-89de-ada9e29b696a");
    private static readonly Guid SampleRate = new("5faeeae7-0290-4c31-9e8a-c534f68d9dba");
    private static readonly Guid BitsPerSample = new("f2deb57f-40fa-4764-aa33-ed4f2d1ff669");
    private static readonly Guid BlockAlignment = new("322de230-9eeb-43bd-ab7a-ff412251541d");
    private static readonly Guid BytesPerSecond = new("1aab75c8-cfef-451c-ab95-ac034b8e1731");
    private static readonly Guid Audio = new("73647561-0000-0010-8000-00aa00389b71");
    private static readonly Guid Pcm = new("00000001-0000-0010-8000-00aa00389b71");
    private static readonly Guid Mp3 = new("00000055-0000-0010-8000-00aa00389b71");

    /// <summary>Started once and left running until the app ends; when it fails, the next sound tries it again.</summary>
    private static readonly Lazy<bool> Started = new(() =>
    {
        Check(MFStartup(Version, 0), "Starting Media Foundation");
        return true;
    }, LazyThreadSafetyMode.PublicationOnly);

    private static void Start() => _ = Started.Value;

    /// <summary>The editions of Windows without media ("N") have these functions only after an optional download.</summary>
    public static bool IsAvailable
    {
        get
        {
            try
            {
                return Started.Value;
            }
            catch (Exception ex) when (ex is SoundException or DllNotFoundException or EntryPointNotFoundException)
            {
                return false;
            }
        }
    }

    private static void Check(int result, string what)
    {
        if (result < 0) throw new SoundException($"{what} failed (0x{result:X8}).");
    }

    /// <summary>A reference to a COM object, given back in <see cref="Dispose"/>.</summary>
    private class ComObject(nint address) : IDisposable
    {
        public nint Address { get; private set; } = address;

        protected void* Method(int position) => (*(void***)Address)[position];

        public void Dispose()
        {
            if (Address == 0) return;
            ((delegate* unmanaged[Stdcall]<nint, uint>)Method(2))(Address);
            Address = 0;
        }
    }

    /// <summary>IMFMediaType; the positions are those of IMFAttributes.</summary>
    private sealed class MediaType(nint address) : ComObject(address)
    {
        public static MediaType Create()
        {
            Check(MFCreateMediaType(out var type), "MFCreateMediaType");
            return new MediaType(type);
        }

        /// <summary>16-bit PCM.</summary>
        public static MediaType CreatePcm(int channels, int rate)
        {
            var type = Create();
            type.Set(MajorType, Audio);
            type.Set(Subtype, Pcm);
            type.Set(ChannelCount, channels);
            type.Set(SampleRate, rate);
            type.Set(BitsPerSample, 16);
            type.Set(BlockAlignment, channels * 2);
            type.Set(BytesPerSecond, rate * channels * 2);
            return type;
        }

        public int Channels => Get(ChannelCount);
        public int Rate => Get(SampleRate);
        public int Bits => Get(BitsPerSample);
        public int Speed => Get(BytesPerSecond);

        /// <summary>Zero when the type does not say.</summary>
        private int Get(Guid key)
        {
            uint value;
            return ((delegate* unmanaged[Stdcall]<nint, Guid*, uint*, int>)Method(7))(Address, &key, &value) < 0 ? 0 : (int)value;
        }

        private void Set(Guid key, int value) =>
            Check(((delegate* unmanaged[Stdcall]<nint, Guid*, uint, int>)Method(21))(Address, &key, (uint)value), "SetUINT32");

        private void Set(Guid key, Guid value) =>
            Check(((delegate* unmanaged[Stdcall]<nint, Guid*, Guid*, int>)Method(24))(Address, &key, &value), "SetGUID");
    }

    /// <summary>IMFMediaBuffer.</summary>
    private sealed class MediaBuffer(nint address) : ComObject(address)
    {
        public static MediaBuffer Create(ReadOnlySpan<byte> content)
        {
            Check(MFCreateMemoryBuffer((uint)content.Length, out var address), "MFCreateMemoryBuffer");
            var buffer = new MediaBuffer(address);
            content.CopyTo(new Span<byte>(buffer.Lock(out _), content.Length));
            buffer.Unlock();
            Check(((delegate* unmanaged[Stdcall]<nint, uint, int>)buffer.Method(6))(address, (uint)content.Length), "SetCurrentLength");
            return buffer;
        }

        public byte[] ToArray()
        {
            var data = Lock(out var length);
            try
            {
                return new ReadOnlySpan<byte>(data, length).ToArray();
            }
            finally
            {
                Unlock();
            }
        }

        private byte* Lock(out int length)
        {
            byte* data;
            uint size, used;
            Check(((delegate* unmanaged[Stdcall]<nint, byte**, uint*, uint*, int>)Method(3))(Address, &data, &size, &used), "Lock");
            length = (int)used;
            return data;
        }

        private void Unlock() => _ = ((delegate* unmanaged[Stdcall]<nint, int>)Method(4))(Address);
    }

    /// <summary>IMFSample.</summary>
    private sealed class Sample(nint address) : ComObject(address)
    {
        public static Sample Create(ReadOnlySpan<byte> content, TimeSpan start, TimeSpan length)
        {
            Check(MFCreateSample(out var address), "MFCreateSample");
            var sample = new Sample(address);
            using var buffer = MediaBuffer.Create(content);
            Check(((delegate* unmanaged[Stdcall]<nint, nint, int>)sample.Method(42))(address, buffer.Address), "AddBuffer");
            // A tick of TimeSpan is 100 ns, the same as here.
            Check(((delegate* unmanaged[Stdcall]<nint, long, int>)sample.Method(36))(address, start.Ticks), "SetSampleTime");
            Check(((delegate* unmanaged[Stdcall]<nint, long, int>)sample.Method(38))(address, length.Ticks), "SetSampleDuration");
            return sample;
        }

        public byte[] ToArray()
        {
            nint address;
            Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Method(41))(Address, &address), "ConvertToContiguousBuffer");
            using var buffer = new MediaBuffer(address);
            return buffer.ToArray();
        }
    }

    /// <summary>Reads the first sound track of any file Windows can open, as 16-bit PCM (IMFSourceReader).</summary>
    public sealed class Reader : IDisposable
    {
        private const uint AllStreams = 0xFFFFFFFE;
        private const uint FirstSound = 0xFFFFFFFD;
        private const uint Failed = 1, AtEnd = 2, TypeChanged = 0x20;

        private readonly SourceReader _reader;
        private readonly int _rate;

        /// <summary>One or two; more are mixed together when Windows can do it.</summary>
        public int Channels { get; }

        public Reader(string file, int rate)
        {
            Start();
            Check(MFCreateSourceReaderFromURL(Path.GetFullPath(file), 0, out var address), "Opening the sound");
            _reader = new SourceReader(address);
            _rate = rate;
            try
            {
                _reader.Select(AllStreams, false);
                _reader.Select(FirstSound, true);
                int native;
                using (var type = _reader.NativeType(FirstSound)) native = Math.Max(1, type.Channels);
                if (!TryUse(Math.Min(native, 2)) && !TryUse(2) && !TryUse(native))
                    throw new SoundException("The sound cannot be converted to PCM.");
                Channels = CurrentChannels();
            }
            catch
            {
                _reader.Dispose();
                throw;
            }
        }

        private bool TryUse(int channels)
        {
            using var type = MediaType.CreatePcm(channels, _rate);
            return _reader.TryUse(FirstSound, type);
        }

        private int CurrentChannels()
        {
            using var type = _reader.CurrentType(FirstSound);
            if (type.Rate != _rate || type.Bits != 16 || type.Channels < 1)
                throw new SoundException($"Unexpected format: {type.Rate} Hz, {type.Bits} bits, {type.Channels} channels.");
            return type.Channels;
        }

        /// <summary>The next part of the sound; null at the end.</summary>
        public byte[]? Next()
        {
            while (true)
            {
                using var sample = _reader.Read(FirstSound, out var flags);
                if ((flags & Failed) != 0) throw new SoundException("The sound is damaged.");
                if ((flags & TypeChanged) != 0 && CurrentChannels() != Channels)
                    throw new SoundException("The number of channels changes in the middle.");
                if (sample?.ToArray() is { Length: > 0 } data) return data;
                if ((flags & AtEnd) != 0) return null;
            }
        }

        public void Dispose() => _reader.Dispose();
    }

    private sealed class SourceReader(nint address) : ComObject(address)
    {
        public void Select(uint stream, bool selected) =>
            Check(((delegate* unmanaged[Stdcall]<nint, uint, int, int>)Method(4))(Address, stream, selected ? 1 : 0), "Finding the sound track");

        public MediaType NativeType(uint stream)
        {
            nint type;
            Check(((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, int>)Method(5))(Address, stream, 0, &type), "GetNativeMediaType");
            return new MediaType(type);
        }

        public MediaType CurrentType(uint stream)
        {
            nint type;
            Check(((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Method(6))(Address, stream, &type), "GetCurrentMediaType");
            return new MediaType(type);
        }

        public bool TryUse(uint stream, MediaType type) =>
            ((delegate* unmanaged[Stdcall]<nint, uint, uint*, nint, int>)Method(7))(Address, stream, null, type.Address) >= 0;

        public Sample? Read(uint stream, out uint flags)
        {
            uint index, state;
            long time;
            nint sample = 0;
            Check(((delegate* unmanaged[Stdcall]<nint, uint, uint, uint*, uint*, long*, nint*, int>)Method(9))(
                Address, stream, 0, &index, &state, &time, &sample), "Reading the sound");
            flags = state;
            return sample == 0 ? null : new Sample(sample);
        }
    }

    /// <summary>
    /// Makes an MP3 out of 16-bit PCM with the encoder that is a part of Windows (IMFSinkWriter). It puts an ID3 tag at
    /// the beginning.
    /// </summary>
    public sealed class Mp3Writer : IDisposable
    {
        private readonly SinkWriter _writer;
        private readonly int _channels, _rate;
        private readonly uint _stream;
        private long _frames;

        /// <param name="file">Has to end with .mp3.</param>
        /// <param name="bytesPerSecond">The nearest speed the encoder offers is used.</param>
        public Mp3Writer(string file, int channels, int rate, int bytesPerSecond)
        {
            Start();
            _channels = channels;
            _rate = rate;
            using var output = FindMp3Type(channels, rate, bytesPerSecond);
            using var input = MediaType.CreatePcm(channels, rate);
            Check(MFCreateSinkWriterFromURL(Path.GetFullPath(file), 0, 0, out var address), "Creating the MP3");
            _writer = new SinkWriter(address);
            try
            {
                _stream = _writer.Begin(output, input);
            }
            catch
            {
                _writer.Dispose();
                throw;
            }
        }

        /// <summary>Adds whole frames, each with a sample for every channel.</summary>
        public void Write(ReadOnlySpan<byte> pcm)
        {
            var frames = pcm.Length / (2 * _channels);
            using var sample = Sample.Create(pcm, Time(_frames), Time(_frames + frames) - Time(_frames));
            _writer.Write(_stream, sample);
            _frames += frames;
        }

        private TimeSpan Time(long frames) => TimeSpan.FromTicks(frames * TimeSpan.TicksPerSecond / _rate);

        /// <summary>
        /// The file is complete only after this. What the encoder still holds at the end gets lost, so that has to be
        /// silence: four frames of 1152 samples.
        /// </summary>
        public void Finish()
        {
            Write(new byte[4 * 1152 * 2 * _channels]);
            _writer.Finish();
        }

        public void Dispose() => _writer.Dispose();
    }

    private sealed class SinkWriter(nint address) : ComObject(address)
    {
        public uint Begin(MediaType output, MediaType input)
        {
            uint stream;
            Check(((delegate* unmanaged[Stdcall]<nint, nint, uint*, int>)Method(3))(Address, output.Address, &stream), "AddStream");
            Check(((delegate* unmanaged[Stdcall]<nint, uint, nint, nint, int>)Method(4))(Address, stream, input.Address, 0), "SetInputMediaType");
            Check(((delegate* unmanaged[Stdcall]<nint, int>)Method(5))(Address), "BeginWriting");
            return stream;
        }

        public void Write(uint stream, Sample sample) =>
            Check(((delegate* unmanaged[Stdcall]<nint, uint, nint, int>)Method(6))(Address, stream, sample.Address), "Writing the MP3");

        public void Finish() => Check(((delegate* unmanaged[Stdcall]<nint, int>)Method(11))(Address), "Finishing the MP3");
    }

    /// <summary>The encoder describes its formats itself; an MP3 needs more in the description than the few numbers.</summary>
    private static MediaType FindMp3Type(int channels, int rate, int bytesPerSecond)
    {
        Check(MFTranscodeGetAudioOutputAvailableTypes(in Mp3, UsableEncoders, 0, out var address), "Finding the MP3 encoder");
        using var types = new Collection(address);
        MediaType? best = null;
        for (uint i = 0; i < types.Count; i++)
        {
            var type = types.TypeAt(i);
            if (type.Channels == channels && type.Rate == rate
                && (best is null || Math.Abs(type.Speed - bytesPerSecond) < Math.Abs(best.Speed - bytesPerSecond)))
                (best, type) = (type, best);
            type?.Dispose();
        }
        return best ?? throw new SoundException($"There is no MP3 format for {rate} Hz and {channels} channels.");
    }

    /// <summary>IMFCollection.</summary>
    private sealed class Collection(nint address) : ComObject(address)
    {
        public uint Count
        {
            get
            {
                uint count;
                Check(((delegate* unmanaged[Stdcall]<nint, uint*, int>)Method(3))(Address, &count), "GetElementCount");
                return count;
            }
        }

        public MediaType TypeAt(uint index)
        {
            nint element, type;
            Check(((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Method(4))(Address, index, &element), "GetElement");
            using var unknown = new ComObject(element);
            var mediaType = new Guid("44ae0fa8-ea31-4109-8d2e-4cae4997c555");
            Check(Marshal.QueryInterface(element, in mediaType, out type), "QueryInterface");
            return new MediaType(type);
        }
    }

    [DllImport("mfplat.dll", ExactSpelling = true)]
    private static extern int MFStartup(uint version, uint flags);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    private static extern int MFCreateMediaType(out nint type);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    private static extern int MFCreateSample(out nint sample);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    private static extern int MFCreateMemoryBuffer(uint size, out nint buffer);

    [DllImport("mfreadwrite.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int MFCreateSourceReaderFromURL(string url, nint attributes, out nint reader);

    [DllImport("mfreadwrite.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int MFCreateSinkWriterFromURL(string url, nint stream, nint attributes, out nint writer);

    [DllImport("mf.dll", ExactSpelling = true)]
    private static extern int MFTranscodeGetAudioOutputAvailableTypes(in Guid subtype, uint flags, nint config, out nint types);
}
