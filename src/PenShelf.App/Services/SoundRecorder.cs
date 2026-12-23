using System.Diagnostics;
using System.Runtime.InteropServices;
using PenShelf.Core;
using PenShelf.Core.Sounds;

namespace PenShelf.App.Services;

/// <summary>Records with the microphone of this computer.</summary>
public interface ISoundRecorder
{
    /// <summary>Whether the app may use the microphone; the first time the system asks the user.</summary>
    Task<bool> RequestAccessAsync(CancellationToken ct);

    /// <summary>Starts recording to a 16-bit PCM file.</summary>
    /// <exception cref="SoundException">There is no microphone, or it does not work.</exception>
    IRecording Start(string wav);

    /// <summary>Opens the place in the system settings where the user can allow the microphone.</summary>
    void OpenSettings();
}

/// <summary>A recording in progress. The microphone is on only until <see cref="Stop"/>.</summary>
public interface IRecording
{
    TimeSpan Length { get; }

    /// <summary>The highest sample of the last moment, 0 to 1.</summary>
    double Level { get; }

    /// <summary>The highest sample so far, 0 to 1; stays at zero when the microphone hears nothing at all.</summary>
    double Peak { get; }

    /// <summary>Turns the microphone off; the file is complete then.</summary>
    void Stop();
}

/// <summary>The file of a recording, which has to be usable also when the disk gets full.</summary>
internal static class RecordingFile
{
    /// <summary>Without a buffer, whose rest could not be written later either and would fail where nobody expects it.</summary>
    public static FileStream CreateUnbuffered(string wav) => new(wav, FileMode.Create, FileAccess.Write, FileShare.Read, bufferSize: 0);

    /// <summary>Writes the length into the mono file and closes it.</summary>
    public static void FinishFile(FileStream file, int rate, long bytes)
    {
        using (file)
        {
            try
            {
                file.Position = 0;
                WavFile.WriteHeader(file, 1, rate, bytes);
            }
            catch (IOException)
            {
                // Then the sound cannot be read, and the panel says so.
            }
        }
    }
}

/// <summary>Uses the Audio Queue Services of macOS, so nothing has to be installed.</summary>
public sealed class MacSoundRecorder : ISoundRecorder
{
    private const long NotDetermined = 0;
    private const long Authorized = 3;

    public async Task<bool> RequestAccessAsync(CancellationToken ct)
    {
        if (Native.MicrophoneAccess() == NotDetermined)
        {
            Native.RequestMicrophone();
            while (Native.MicrophoneAccess() == NotDetermined) await Task.Delay(100, ct);
        }
        return Native.MicrophoneAccess() == Authorized;
    }

    public IRecording Start(string wav) => new Recording(wav);

    public void OpenSettings() =>
        Process.Start("/usr/bin/open", "x-apple.systempreferences:com.apple.preference.security?Privacy_Microphone")?.Dispose();

    private sealed class Recording : IRecording
    {
        private const int Rate = 44100;
        private const int BufferBytes = Rate * 2 / 20; // 50 ms
        private const int Buffers = 4;

        private readonly Lock _lock = new();
        private readonly FileStream _file;
        private readonly byte[] _data = new byte[BufferBytes];
        /// <summary>Kept here, because the system only has a pointer to it.</summary>
        private readonly Native.InputCallback _callback;
        private readonly nint _queue;
        private long _bytes;
        private double _level, _peak;
        private bool _stopped;

        public Recording(string wav)
        {
            _file = RecordingFile.CreateUnbuffered(wav);
            _callback = OnBuffer;
            try
            {
                WavFile.WriteHeader(_file, 1, Rate, 0);
                var format = Native.StreamFormat.Pcm16(Rate);
                Check(Native.AudioQueueNewInput(ref format, _callback, 0, 0, 0, 0, out _queue));
                for (var i = 0; i < Buffers; i++)
                {
                    Check(Native.AudioQueueAllocateBuffer(_queue, BufferBytes, out var buffer));
                    Check(Native.AudioQueueEnqueueBuffer(_queue, buffer, 0, 0));
                }
                Check(Native.AudioQueueStart(_queue, 0));
            }
            catch
            {
                if (_queue != 0) Native.AudioQueueDispose(_queue, true);
                _file.Dispose();
                FileHashing.TryDelete(wav);
                throw;
            }
        }

        public TimeSpan Length
        {
            get { lock (_lock) return TimeSpan.FromSeconds(_bytes / 2.0 / Rate); }
        }

        public double Level
        {
            get { lock (_lock) return _level; }
        }

        public double Peak
        {
            get { lock (_lock) return _peak; }
        }

        public void Stop()
        {
            lock (_lock)
            {
                if (_stopped) return;
            }
            // Outside of the lock: the last buffers are still delivered while it stops.
            _ = Native.AudioQueueStop(_queue, true);
            lock (_lock)
            {
                if (_stopped) return;
                _stopped = true;
                RecordingFile.FinishFile(_file, Rate, _bytes);
            }
            _ = Native.AudioQueueDispose(_queue, true);
        }

        /// <summary>Called by the system on a thread of its own; no exception may get out of here.</summary>
        private void OnBuffer(nint user, nint queue, nint buffer, nint startTime, uint packets, nint descriptions)
        {
            lock (_lock)
            {
                if (_stopped) return;
                try
                {
                    var (data, size) = Native.ContentOf(buffer);
                    size = Math.Min(size, _data.Length);
                    Marshal.Copy(data, _data, 0, size);
                    _file.Write(_data, 0, size);
                    _bytes += size;
                    var highest = 0;
                    foreach (var sample in MemoryMarshal.Cast<byte, short>(_data.AsSpan(0, size)))
                        highest = Math.Max(highest, Math.Abs((int)sample));
                    _level = highest / 32768.0;
                    _peak = Math.Max(_peak, _level);
                }
                catch (IOException)
                {
                    return; // the disk is full: what is there so far stays, and nothing more is recorded
                }
            }
            _ = Native.AudioQueueEnqueueBuffer(queue, buffer, 0, 0);
        }

        private static void Check(int status)
        {
            if (status != 0) throw new SoundException($"The microphone cannot be used (error {status}).");
        }
    }

    private static class Native
    {
        private const string AudioToolbox = "/System/Library/Frameworks/AudioToolbox.framework/AudioToolbox";
        private const string AvFoundation = "/System/Library/Frameworks/AVFoundation.framework/AVFoundation";
        private const string ObjC = "/usr/lib/libobjc.A.dylib";
        private const string LibSystem = "/usr/lib/libSystem.B.dylib";

        /// <summary>AudioStreamBasicDescription.</summary>
        [StructLayout(LayoutKind.Sequential)]
        public struct StreamFormat
        {
            public double SampleRate;
            public uint FormatId, FormatFlags, BytesPerPacket, FramesPerPacket, BytesPerFrame, Channels, BitsPerChannel, Reserved;

            public static StreamFormat Pcm16(double rate) => new()
            {
                SampleRate = rate,
                FormatId = 0x6C70636D, // 'lpcm'
                FormatFlags = 4 | 8, // signed integers, packed
                BytesPerPacket = 2,
                FramesPerPacket = 1,
                BytesPerFrame = 2,
                Channels = 1,
                BitsPerChannel = 16,
            };
        }

        public delegate void InputCallback(nint user, nint queue, nint buffer, nint startTime, uint packets, nint descriptions);

        [DllImport(AudioToolbox)]
        public static extern int AudioQueueNewInput(ref StreamFormat format, InputCallback callback, nint user, nint runLoop,
            nint runLoopMode, uint flags, out nint queue);

        [DllImport(AudioToolbox)]
        public static extern int AudioQueueAllocateBuffer(nint queue, uint size, out nint buffer);

        [DllImport(AudioToolbox)]
        public static extern int AudioQueueEnqueueBuffer(nint queue, nint buffer, uint packets, nint descriptions);

        [DllImport(AudioToolbox)]
        public static extern int AudioQueueStart(nint queue, nint startTime);

        [DllImport(AudioToolbox)]
        public static extern int AudioQueueStop(nint queue, [MarshalAs(UnmanagedType.U1)] bool immediate);

        [DllImport(AudioToolbox)]
        public static extern int AudioQueueDispose(nint queue, [MarshalAs(UnmanagedType.U1)] bool immediate);

        /// <summary>mAudioData and mAudioDataByteSize of an AudioQueueBuffer, after its 32-bit capacity.</summary>
        public static (nint Data, int Size) ContentOf(nint buffer) =>
            (Marshal.ReadIntPtr(buffer, 8), Marshal.ReadInt32(buffer, 16));

        [DllImport(ObjC)]
        private static extern nint objc_getClass(string name);

        [DllImport(ObjC)]
        private static extern nint sel_registerName(string name);

        [DllImport(ObjC, EntryPoint = "objc_msgSend")]
        private static extern nint Send(nint receiver, nint selector, string text);

        [DllImport(ObjC, EntryPoint = "objc_msgSend")]
        private static extern long SendForStatus(nint receiver, nint selector, nint argument);

        [DllImport(ObjC, EntryPoint = "objc_msgSend")]
        private static extern void Send(nint receiver, nint selector, nint first, nint second);

        private static readonly Lazy<nint> CaptureDevice = new(() =>
        {
            NativeLibrary.Load(AvFoundation);
            return objc_getClass("AVCaptureDevice");
        });

        // AVMediaTypeAudio
        private static readonly Lazy<nint> Audio =
            new(() => Send(objc_getClass("NSString"), sel_registerName("stringWithUTF8String:"), "soun") is var text
                ? Retain(text) : 0);

        private static nint Retain(nint text)
        {
            Send(text, sel_registerName("retain"), 0, 0);
            return text;
        }

        public static long MicrophoneAccess() =>
            SendForStatus(CaptureDevice.Value, sel_registerName("authorizationStatusForMediaType:"), Audio.Value);

        private delegate void AccessAnswered(nint block, byte granted);

        private static readonly AccessAnswered IgnoreAnswer = (_, _) => { }; // the status is asked for instead

        private static readonly Lazy<nint> AnswerBlock = new(MakeBlock);

        /// <summary>Shows the question of the system.</summary>
        public static void RequestMicrophone() =>
            Send(CaptureDevice.Value, sel_registerName("requestAccessForMediaType:completionHandler:"), Audio.Value, AnswerBlock.Value);

        /// <summary>An Objective-C block without any variables: a constant structure with a pointer to the function.</summary>
        private static nint MakeBlock()
        {
            const int isGlobal = 1 << 28;
            const int size = 32;
            var descriptor = Marshal.AllocHGlobal(16);
            Marshal.WriteInt64(descriptor, 0, 0);
            Marshal.WriteInt64(descriptor, 8, size);
            var block = Marshal.AllocHGlobal(size);
            Marshal.WriteIntPtr(block, 0, NativeLibrary.GetExport(NativeLibrary.Load(LibSystem), "_NSConcreteGlobalBlock"));
            Marshal.WriteInt32(block, 8, isGlobal);
            Marshal.WriteInt32(block, 12, 0);
            Marshal.WriteIntPtr(block, 16, Marshal.GetFunctionPointerForDelegate(IgnoreAnswer));
            Marshal.WriteIntPtr(block, 24, descriptor);
            return block;
        }
    }
}
