using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Extensions.Logging.Abstractions;
using PenShelf.App.Services;
using PenShelf.Core;
using PenShelf.Core.Sounds;

namespace PenShelf.App.UnitTests;

/// <summary>
/// The system functions of Windows with real files. The computers of the CI have no speakers or microphone, so of those
/// only the failure is certain.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsSoundTests : IDisposable
{
    private const string Reason = "Uses the functions of Windows.";
    public static bool OnWindows => OperatingSystem.IsWindows();

    private readonly string _folder = Directory.CreateTempSubdirectory("penshelf-sound-").FullName;
    private readonly WindowsSoundTools _tools = new();

    // Windows may close the files of a sound a moment later.
    public void Dispose() => FileHashing.WhenFreeAsync(() => Directory.Delete(_folder, recursive: true)).GetAwaiter().GetResult();

    private static Task DeleteAsync(string file) => FileHashing.WhenFreeAsync(() => File.Delete(file));

    /// <summary>MMSYSERR_BADDEVICEID or NODRIVER; anything else would be a mistake in the call.</summary>
    private static void AssertNoDevice(string what, Exception error) =>
        Assert.Matches($@"^{what} failed \(error (2|6)\)\.$", error.Message);

    private string PathOf(string name) => Path.Combine(_folder, name);

    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Sounds", name);

    private string Tone(string name, int channels, int rate, double seconds)
    {
        var samples = new short[(int)(rate * seconds) * channels];
        for (var i = 0; i < samples.Length; i++)
            samples[i] = (short)(Math.Sin(2 * Math.PI * 440 * (i / channels) / rate) * 8000);
        using var file = File.Create(PathOf(name));
        WavFile.WriteHeader(file, channels, rate, samples.Length * 2);
        file.Write(MemoryMarshal.AsBytes(samples.AsSpan()));
        return PathOf(name);
    }

    /// <summary>Checks that it really is the tone, neither noise nor played at another speed.</summary>
    private static void AssertTone(string wav, int channels, double seconds)
    {
        var info = WavFile.TryReadInfo(wav)!;
        Assert.Equal((WavInfo.Pcm, channels, 44100, 16), (info.Format, info.Channels, info.SampleRate, info.BitsPerSample));
        Assert.InRange(info.Duration.TotalSeconds, seconds - 0.1, seconds + 0.15);
        var samples = MemoryMarshal.Cast<byte, short>(File.ReadAllBytes(wav).AsSpan((int)info.DataStart, (int)info.DataLength));
        // From the middle, away from the silence that encoders add at both ends.
        var from = samples.Length / channels / 4;
        int rising = 0, highest = 0;
        for (var i = from; i < 3 * from; i++)
        {
            var (before, now) = (samples[(i - 1) * channels], samples[i * channels]);
            if (before < 0 && now >= 0) rising++;
            highest = Math.Max(highest, Math.Abs((int)now));
        }
        Assert.InRange(rising / (2.0 * from / 44100), 430, 450);
        Assert.InRange(highest, 1000, 32767);
    }

    [Theory(Skip = Reason, SkipUnless = nameof(OnWindows))]
    [InlineData("tone.m4a")]
    [InlineData("tone.flac")]
    [InlineData("tone.mp3")]
    public async Task Decode_ReadsTheUsualFiles(string name)
    {
        await _tools.DecodeAsync(Fixture(name), PathOf("out.wav"), CancellationToken.None);
        AssertTone(PathOf("out.wav"), 1, 1);
    }

    [Theory(Skip = Reason, SkipUnless = nameof(OnWindows))]
    [InlineData(1, 8000)]
    [InlineData(1, 44100)]
    [InlineData(2, 48000)]
    public async Task Decode_ChangesTheRate_AndKeepsTheChannels(int channels, int rate)
    {
        var source = Tone("in.wav", channels, rate, 2);
        await _tools.DecodeAsync(source, PathOf("out.wav"), CancellationToken.None);
        AssertTone(PathOf("out.wav"), channels, 2);
        await DeleteAsync(source); // nothing holds it any more, so a pen could be ejected
    }

    [Fact(Skip = Reason, SkipUnless = nameof(OnWindows))]
    public async Task Decode_OfSomethingElse_FailsAndLeavesNothingBehind()
    {
        await File.WriteAllTextAsync(PathOf("in.m4a"), "not a sound");
        await Assert.ThrowsAsync<SoundException>(() =>
            _tools.DecodeAsync(PathOf("in.m4a"), PathOf("out.wav"), CancellationToken.None));
        await Assert.ThrowsAsync<SoundException>(() =>
            _tools.DecodeAsync(PathOf("missing.mp3"), PathOf("out.wav"), CancellationToken.None));
        Assert.False(File.Exists(PathOf("out.wav")));
        await DeleteAsync(PathOf("in.m4a"));
    }

    [Fact(Skip = Reason, SkipUnless = nameof(OnWindows))]
    public async Task Decode_CanBeCanceled()
    {
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            _tools.DecodeAsync(Tone("in.wav", 2, 44100, 5), PathOf("out.wav"), new CancellationToken(canceled: true)));
        Assert.False(File.Exists(PathOf("out.wav")));
    }

    [Fact(Skip = Reason, SkipUnless = nameof(OnWindows))]
    public async Task EncodeMp3_MakesAPlainFile_ThatCanBeReadAgain()
    {
        Assert.True(_tools.HasMedia && _tools.CanEncodeMp3);
        await _tools.EncodeMp3Async(Tone("in.wav", 2, 44100, 3), PathOf("out.mp3"), CancellationToken.None);

        var mp3 = File.ReadAllBytes(PathOf("out.mp3"));
        // Starts with a frame of MPEG-1 Layer III and not with ID3 tags, which some pens stumble over.
        Assert.Equal(0xFF, mp3[0]);
        Assert.Equal(0xFA, mp3[1] & 0xFE);
        Assert.InRange(mp3.Length, 3 * 16000 * 0.9, 3 * 16000 * 1.15); // 128 kbit/s

        await _tools.DecodeAsync(PathOf("out.mp3"), PathOf("again.wav"), CancellationToken.None);
        AssertTone(PathOf("again.wav"), 2, 3);

        // The tone reaches its end: nothing is cut off, and only a bit of silence follows.
        var again = File.ReadAllBytes(PathOf("again.wav")).AsSpan(44);
        var samples = MemoryMarshal.Cast<byte, short>(again);
        var last = samples.Length - 1;
        while (Math.Abs((int)samples[last]) < 2000) last--;
        Assert.InRange(last / 2 / 44100.0, 2.98, 3.08);
    }

    [Fact(Skip = Reason, SkipUnless = nameof(OnWindows))]
    public async Task Play_EndsWithTheSound_OrSaysThatThereAreNoSpeakers()
    {
        var file = Tone("in.wav", 1, 44100, 0.5);
        var playing = _tools.PlayAsync(file, CancellationToken.None);
        try
        {
            await playing.WaitAsync(TimeSpan.FromSeconds(20));
        }
        catch (SoundException ex)
        {
            AssertNoDevice("Opening the speakers", ex);
        }
        await DeleteAsync(file);
    }

    [Fact(Skip = Reason, SkipUnless = nameof(OnWindows))]
    public async Task Play_StopsSoonAfterACancellation()
    {
        var file = Tone("in.wav", 2, 44100, 60);
        using var stop = new CancellationTokenSource();
        var playing = _tools.PlayAsync(file, stop.Token);
        await Task.Delay(300);
        stop.Cancel();
        var error = await Record.ExceptionAsync(() => playing.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(error is OperationCanceledException or SoundException, error?.ToString() ?? "it played to the end");
        if (error is SoundException) AssertNoDevice("Opening the speakers", error);
        await DeleteAsync(file);
    }

    [Fact(Skip = Reason, SkipUnless = nameof(OnWindows))]
    public async Task Recording_IsAWholeFile_OrSaysThatThereIsNoMicrophone()
    {
        var recorder = new WindowsSoundRecorder();
        await recorder.RequestAccessAsync(CancellationToken.None);
        IRecording recording;
        try
        {
            recording = recorder.Start(PathOf("voice.wav"));
        }
        catch (SoundException ex)
        {
            AssertNoDevice("Opening the microphone", ex);
            Assert.False(File.Exists(PathOf("voice.wav")));
            return;
        }
        await Task.Delay(1000);
        recording.Stop();
        recording.Stop(); // the panel may close at the same moment
        var info = WavFile.TryReadInfo(PathOf("voice.wav"))!;
        Assert.Equal(recording.Length, info.Duration);
        Assert.InRange(info.Duration.TotalSeconds, 0, 2);
    }

    [Fact(Skip = Reason, SkipUnless = nameof(OnWindows))]
    public async Task Eject_OfADiskThatIsNotThere_Fails()
    {
        var ejector = new WindowsPenEjector(NullLogger.Instance);
        var free = Enumerable.Range('D', 23).Select(c => $@"{(char)c}:\").First(root => !DriveInfo.GetDrives().Any(d => d.Name == root));
        Assert.False(await ejector.EjectAsync(free));
        Assert.False(await ejector.EjectAsync(_folder.Replace(_folder[..2], @"\\server\share")));
    }
}
