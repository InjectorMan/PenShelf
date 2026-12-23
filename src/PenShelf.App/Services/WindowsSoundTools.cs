using System.Runtime.Versioning;
using PenShelf.Core;
using PenShelf.Core.Sounds;
using static PenShelf.App.Services.WaveAudio;

namespace PenShelf.App.Services;

/// <summary>Uses what is a part of Windows 10 and 11, the MP3 encoder included, so nothing has to be installed.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsSoundTools : ISoundTools
{
    private const int Rate = 44100;
    private const int Mp3BytesPerSecond = 128_000 / 8;

    public bool HasMedia => MediaFoundation.IsAvailable;

    public bool CanEncodeMp3 => HasMedia;

    public Task DecodeAsync(string source, string wav, CancellationToken ct) => RunAsync(() => Decode(source, wav, ct), wav);

    public Task EncodeMp3Async(string wav, string mp3, CancellationToken ct) => RunAsync(() => EncodeMp3(wav, mp3, ct), mp3);

    public Task PlayAsync(string file, CancellationToken ct) => RunAsync(() => Play(file, ct), null);

    private static void Decode(string source, string wav, CancellationToken ct)
    {
        using var reader = new MediaFoundation.Reader(source, Rate);
        using var output = File.Create(wav);
        WavFile.WriteHeader(output, reader.Channels, Rate, 0);
        long length = 0;
        while (reader.Next() is { } part)
        {
            ct.ThrowIfCancellationRequested();
            output.Write(part);
            length += part.Length;
        }
        output.Position = 0;
        WavFile.WriteHeader(output, reader.Channels, Rate, length);
    }

    private static void EncodeMp3(string wav, string mp3, CancellationToken ct)
    {
        if (WavFile.TryReadInfo(wav) is not { Format: WavInfo.Pcm, BitsPerSample: 16 } info)
            throw new SoundException("Expected a 16-bit PCM file.");
        using var input = File.OpenRead(wav);
        input.Position = info.DataStart;
        using (var writer = new MediaFoundation.Mp3Writer(mp3, info.Channels, info.SampleRate, Mp3BytesPerSecond))
        {
            var part = new byte[info.SampleRate / 2 * info.BlockAlign];
            for (var left = info.DataLength / info.BlockAlign * info.BlockAlign; left > 0;)
            {
                ct.ThrowIfCancellationRequested();
                var size = (int)Math.Min(left, part.Length);
                input.ReadExactly(part, 0, size);
                writer.Write(part.AsSpan(0, size));
                left -= size;
            }
            writer.Finish();
        }
        // Windows closes the file on a thread of its own, so it may take a moment. This thread is ours and may wait.
        FileHashing.WhenFreeAsync(() => Mp3File.RemoveTags(mp3)).GetAwaiter().GetResult();
    }

    private static void Play(string file, CancellationToken ct)
    {
        using var reader = new MediaFoundation.Reader(file, Rate);
        using var done = new AutoResetEvent(false);
        var ahead = Rate * reader.Channels * 2; // one second, so that a slow pen does not make gaps
        Check(waveOutOpen(out var device, DefaultDevice, Format.Pcm16(reader.Channels, Rate),
            done.SafeWaitHandle.DangerousGetHandle(), 0, CallbackEvent), "Opening the speakers");
        var playing = new Queue<WaveAudio.Buffer>();
        var waiting = 0;

        void Release()
        {
            var buffer = playing.Dequeue();
            waiting -= buffer.Length;
            if (waveOutUnprepareHeader(device, buffer.Header, WaveAudio.Buffer.HeaderSize) == 0) buffer.Dispose();
        }

        // Until less than the given number of bytes waits to be played.
        void WaitFor(int rest)
        {
            while (waiting > rest)
            {
                ct.ThrowIfCancellationRequested();
                if (playing.Peek().IsDone) Release();
                else WaitHandle.WaitAny([done, ct.WaitHandle]);
            }
        }

        try
        {
            while (reader.Next() is { } part)
            {
                WaitFor(ahead);
                ct.ThrowIfCancellationRequested();
                var buffer = new WaveAudio.Buffer(part);
                playing.Enqueue(buffer);
                waiting += buffer.Length;
                Check(waveOutPrepareHeader(device, buffer.Header, WaveAudio.Buffer.HeaderSize), "Preparing the sound");
                Check(waveOutWrite(device, buffer.Header, WaveAudio.Buffer.HeaderSize), "Playing the sound");
            }
            WaitFor(0);
        }
        finally
        {
            _ = waveOutReset(device); // gives back everything that has not been played
            while (playing.Count > 0) Release();
            _ = waveOutClose(device);
        }
    }

    /// <summary>On a thread of its own, because the system functions block and need the threading model of COM.</summary>
    private static async Task RunAsync(Action work, string? result)
    {
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                work();
                ended.SetResult();
            }
            catch (Exception ex)
            {
                ended.SetException(ex);
            }
        })
        { IsBackground = true, Name = "Sound" };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
        try
        {
            await ended.Task.ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            if (result is not null) FileHashing.TryDelete(result);
            if (ex is DllNotFoundException or EntryPointNotFoundException)
                throw new SoundException("This Windows comes without the media functions.", ex);
            if (ex is InvalidDataException) throw new SoundException("Windows made something unexpected of the sound.", ex);
            throw;
        }
    }
}
