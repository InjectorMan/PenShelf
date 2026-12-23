using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;
using PenShelf.Core;
using PenShelf.Core.Sounds;
using static PenShelf.App.Services.RecordingFile;
using static PenShelf.App.Services.WaveAudio;

namespace PenShelf.App.Services;

/// <summary>Records with the microphone chosen in the Windows settings.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsSoundRecorder : ISoundRecorder
{
    private const string Consent = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone";

    /// <summary>
    /// Windows does not ask for desktop apps. There are only switches for all of them together, and when one is off,
    /// the microphone just stays silent.
    /// </summary>
    public Task<bool> RequestAccessAsync(CancellationToken ct) =>
        Task.FromResult(!IsDenied(Registry.LocalMachine, Consent) && !IsDenied(Registry.CurrentUser, Consent)
            && !IsDenied(Registry.CurrentUser, Consent + @"\NonPackaged"));

    private static bool IsDenied(RegistryKey root, string path)
    {
        try
        {
            using var key = root.OpenSubKey(path);
            return key?.GetValue("Value") is "Deny";
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or IOException or UnauthorizedAccessException)
        {
            return false; // not known: the recording itself will show
        }
    }

    public IRecording Start(string wav) => new Recording(wav);

    public void OpenSettings() =>
        Process.Start(new ProcessStartInfo("ms-settings:privacy-microphone") { UseShellExecute = true })?.Dispose();

    private sealed class Recording : IRecording
    {
        private const int Rate = 44100;
        private const int BufferBytes = Rate * 2 / 20; // 50 ms
        private const int Buffers = 8;

        private readonly Lock _lock = new();
        private readonly FileStream _file;
        private readonly byte[] _data = new byte[BufferBytes];
        private readonly AutoResetEvent _ready = new(false);
        /// <summary>In the order in which the device fills them.</summary>
        private readonly Queue<WaveAudio.Buffer> _buffers = new();
        private readonly nint _device;
        private readonly Thread _thread;
        private long _bytes;
        private double _level, _peak;
        private volatile bool _stopping;
        private bool _stopped;

        public Recording(string wav)
        {
            _file = CreateUnbuffered(wav);
            try
            {
                WavFile.WriteHeader(_file, 1, Rate, 0);
                Check(waveInOpen(out _device, DefaultDevice, Format.Pcm16(1, Rate),
                    _ready.SafeWaitHandle.DangerousGetHandle(), 0, CallbackEvent), "Opening the microphone");
                for (var i = 0; i < Buffers; i++)
                {
                    var buffer = new WaveAudio.Buffer(BufferBytes);
                    _buffers.Enqueue(buffer);
                    Check(waveInPrepareHeader(_device, buffer.Header, WaveAudio.Buffer.HeaderSize), "Preparing the microphone");
                    Check(waveInAddBuffer(_device, buffer.Header, WaveAudio.Buffer.HeaderSize), "Preparing the microphone");
                }
                Check(waveInStart(_device), "Starting the microphone");
            }
            catch
            {
                Close();
                _file.Dispose();
                FileHashing.TryDelete(wav);
                throw;
            }
            _thread = new Thread(Collect) { IsBackground = true, Name = "Microphone" };
            _thread.Start();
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
            if (_stopped) return;
            _stopped = true;
            _stopping = true;
            _ready.Set();
            _thread.Join();
            _ = waveInReset(_device); // gives back also the buffer that is not full yet
            while (_buffers.TryPeek(out var buffer) && buffer.IsDone && Save(buffer)) Free(_buffers.Dequeue());
            Close();
            FinishFile(_file, Rate, _bytes);
        }

        /// <summary>Saves the full buffers and gives them to the device again.</summary>
        private void Collect()
        {
            while (!_stopping)
            {
                _ready.WaitOne();
                while (!_stopping && _buffers.Peek().IsDone)
                {
                    // When the disk is full or the microphone unplugged, what is there so far stays.
                    if (!Save(_buffers.Peek())) return;
                    var buffer = _buffers.Dequeue();
                    if (waveInAddBuffer(_device, buffer.Header, WaveAudio.Buffer.HeaderSize) != 0)
                    {
                        Free(buffer);
                        if (_buffers.Count == 0) return;
                        continue;
                    }
                    _buffers.Enqueue(buffer);
                }
            }
        }

        private bool Save(WaveAudio.Buffer buffer)
        {
            lock (_lock)
            {
                try
                {
                    var size = buffer.CopyTo(_data);
                    _file.Write(_data, 0, size);
                    _bytes += size;
                    var highest = 0;
                    foreach (var sample in MemoryMarshal.Cast<byte, short>(_data.AsSpan(0, size)))
                        highest = Math.Max(highest, Math.Abs((int)sample));
                    _level = highest / 32768.0;
                    _peak = Math.Max(_peak, _level);
                    return true;
                }
                catch (IOException)
                {
                    return false;
                }
            }
        }

        private void Free(WaveAudio.Buffer buffer)
        {
            if (waveInUnprepareHeader(_device, buffer.Header, WaveAudio.Buffer.HeaderSize) == 0) buffer.Dispose();
        }

        private void Close()
        {
            if (_device != 0) _ = waveInReset(_device);
            while (_buffers.Count > 0) Free(_buffers.Dequeue());
            // A device that did not close may still use the event.
            if (_device == 0 || waveInClose(_device) == 0) _ready.Dispose();
        }
    }
}
