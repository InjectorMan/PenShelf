using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using PenShelf.Core.Backups;
using PenShelf.Core.Catalog;
using PenShelf.Core.Library;
using PenShelf.Core.Pen;
using PenShelf.Core.Sounds;
using PenShelf.Core.Transfers;

namespace PenShelf.Core.Tests;

public sealed class SoundTests : IDisposable
{
    /// <summary>A short tone in the format the pen records in, made by ffmpeg.</summary>
    private const string PenRecording =
        "UklGRvQAAABXQVZFZm10IBQAAAARAAEAgD4AAA4hAABAAAQAAgB5AGZhY3QEAAAAQAEAAGRhdGHAAAAAAAAAAHd3dzeAiKm6vKy7upqIIjVFQzMk" +
        "IxKBqevby7usq6qIIEQ0RDM0MhIBqNvM27qsq5qJEENUMyVDIhIBmCMOKgDbvLy8u6yZiCE0RUMzJCMSgajMvL3Lu6uqiSFjNDVDMyMjAZnMzMus" +
        "u6ypiRBDYzMlQyISEZjKvL28y7rF8i8AmgggU0RDMyQjIgCp28y8y7urm4kgRERDJDMkIQCYyszLrLusqYlwJ4CAgICAgICAgICAgIAIgAgIgAiA";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "penshelf-sound-" + Guid.NewGuid().ToString("N"));
    private readonly AppPaths _paths;
    private readonly string _pen;

    public SoundTests()
    {
        _paths = new AppPaths(Path.Combine(_dir, "app"));
        _pen = Path.Combine(_dir, "pen");
        Directory.CreateDirectory(_pen);
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private PenDrive Pen => new(_pen, "ALBI", 1_000_000_000, 500_000_000);

    private string Local(string name, byte[] data)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, data);
        return path;
    }

    private string OnPen(string path, byte[] data)
    {
        var file = Path.Combine(_pen, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, data);
        return file;
    }

    /// <summary>A 16-bit PCM file with a tone, optionally followed by silence.</summary>
    private string Tone(string name, double amplitude, int channels = 1, double seconds = 1, double silence = 0, int rate = 44100)
    {
        var frames = (int)(seconds * rate);
        var data = new byte[(frames + (int)(silence * rate)) * channels * 2];
        for (var i = 0; i < frames; i++)
            for (var c = 0; c < channels; c++)
                BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan((i * channels + c) * 2),
                    (short)(Math.Sin(i * 2 * Math.PI * 440 / rate) * amplitude * 32767));
        var path = Path.Combine(_dir, name);
        using var file = File.Create(path);
        using var writer = new BinaryWriter(file);
        writer.Write("RIFF"u8); writer.Write(36 + data.Length); writer.Write("WAVEfmt "u8); writer.Write(16);
        writer.Write((short)1); writer.Write((short)channels); writer.Write(rate); writer.Write(rate * channels * 2);
        writer.Write((short)(channels * 2)); writer.Write((short)16); writer.Write("data"u8); writer.Write(data.Length);
        writer.Write(data);
        return path;
    }

    private static short[] Samples(string path)
    {
        var info = WavFile.TryReadInfo(path)!;
        var bytes = File.ReadAllBytes(path).AsSpan((int)info.DataStart, (int)info.DataLength);
        var samples = new short[bytes.Length / 2];
        for (var i = 0; i < samples.Length; i++) samples[i] = BinaryPrimitives.ReadInt16LittleEndian(bytes[(i * 2)..]);
        return samples;
    }

    // --- places on the pen -----------------------------------------------------------------------

    [Theory]
    [InlineData("Rec/Rec306.wav", true)]
    [InlineData("REC/REC306.WAV", true)]
    [InlineData("song.mp3", true)]
    [InlineData("Rec/Rec30.wav", false)]
    [InlineData("Rec/Rec3061.wav", false)]
    [InlineData("Rec/song.wav", false)]
    [InlineData("Rec/../Rec306.wav", false)]
    [InlineData("Rec\\Rec306.wav", false)]
    [InlineData("Rec306.wav", false)]
    [InlineData("Rec/song.mp3", false)]
    [InlineData("..\\song.mp3", false)]
    [InlineData("../song.mp3", false)]
    [InlineData("._song.mp3", false)]
    [InlineData("UpdateA.chp", false)]
    public void OnlyPlacesOfSounds_AreSafe(string path, bool safe)
    {
        Assert.Equal(safe, PenSounds.IsSafePath(path));
        Assert.Equal(safe, PenWriter.IsSafePenPath(path));
        Assert.False(PenWriter.IsSafePenFileName(path)); // the catalog must still offer books only
    }

    [Fact]
    public void StickerPath_AndItsNumber_BelongTogether()
    {
        Assert.Equal("Rec/Rec306.wav", PenSounds.StickerPath(306));
        Assert.Equal(306, PenSounds.StickerOf("Rec/Rec306.wav"));
        Assert.Equal(7, PenSounds.StickerOf(PenSounds.StickerPath(7)));
        Assert.Null(PenSounds.StickerOf("song.mp3"));
    }

    [Theory]
    [InlineData("Žluťoučký kůň", "Zlutoucky.mp3")]
    [InlineData("Dobrou noc", "Dobrou_noc.mp3")]
    [InlineData("Żółw", "Zolw.mp3")]
    [InlineData("a/b:c?", "abc.mp3")]
    [InlineData("🎵", "sound.mp3")]
    [InlineData("  ", "sound.mp3")]
    public void MusicName_IsShortAndPlain(string title, string expected)
    {
        Assert.Equal(expected, PenSounds.MusicName(title, []));
        Assert.True(PenSounds.IsSafePath(expected));
    }

    [Fact]
    public void CleanTitle_DropsHalvesOfCharacters()
    {
        Assert.Equal("Pes 🐶", PenSounds.CleanTitle("  Pes 🐶 "));
        Assert.Equal("Pes a kočka", PenSounds.CleanTitle("\tPes a\tkočka\r\n"));
        var cut = PenSounds.CleanTitle("Pes 🐶"[..^1]);
        Assert.Equal("Pes", cut);
        Assert.Equal("Pes.mp3", PenSounds.MusicName(cut, []));
    }

    [Fact]
    public void MusicName_AvoidsTheTakenOnes()
    {
        Assert.Equal("Kouzelnic2.mp3", PenSounds.MusicName("Kouzelníci", ["kouzelnici.mp3"]));
        Assert.Equal("sound3.mp3", PenSounds.MusicName("", ["sound.mp3", "sound2.mp3"]));
        Assert.Equal("Con2.mp3", PenSounds.MusicName("Con", [])); // Windows cannot make a file of that name
        Assert.Equal("Lpt12.mp3", PenSounds.MusicName("Lpt1", []));
    }

    [Fact]
    public void Reading_ListsStickersByNumber_AndSongsInTheOrderOfPlaying()
    {
        OnPen("Rec/Rec302.wav", Convert.FromBase64String(PenRecording));
        OnPen("Rec/Rec301.wav", [1, 2, 3]); // damaged: still listed, only without its length
        OnPen("Rec/note.wav", [1]);
        File.SetLastWriteTimeUtc(OnPen("a.mp3", [1, 2]), new DateTime(2026, 12, 22));
        File.SetLastWriteTimeUtc(OnPen("b.mp3", [1]), new DateTime(2026, 12, 21));
        OnPen("._b.mp3", [1]);
        OnPen("atlas_1978.bnl", [1]);

        var content = PenContentReader.Read(Pen);

        Assert.Equal(["Rec/Rec301.wav", "Rec/Rec302.wav", "b.mp3", "a.mp3"], content.Sounds.Select(s => s.Path));
        Assert.Equal([301, 302, null, null], content.Sounds.Select(s => s.Sticker));
        Assert.Null(content.Sounds[0].Duration);
        Assert.Equal(363 / 16000.0, content.Sounds[1].Duration!.Value.TotalSeconds, 4);
        Assert.Single(content.Files);
    }

    [Fact]
    public void Reading_APenWithoutTheFolder_IsFine() => Assert.Empty(PenContentReader.Read(Pen).Sounds);

    // --- recordings of the pen and loudness ----------------------------------------------------------

    [Fact]
    public void RecordingOfThePen_IsDecodedLikeFfmpegDoes()
    {
        var source = Local("rec.wav", Convert.FromBase64String(PenRecording));
        var target = Path.Combine(_dir, "pcm.wav");
        Assert.True(WavFile.IsPenRecording(source));

        WavFile.DecodeAdpcm(source, target);

        Assert.False(WavFile.IsPenRecording(target));
        var info = WavFile.TryReadInfo(target)!;
        Assert.Equal((WavInfo.Pcm, 1, 16000, 16), (info.Format, info.Channels, info.SampleRate, info.BitsPerSample));
        Assert.Equal("12ea155ad69e5f4efecdb29554fb5c2626a4616311646ab93110b1c5ed8dff56",
            Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(target).AsSpan((int)info.DataStart))));
    }

    [Theory]
    [InlineData(new byte[0])]
    [InlineData(new byte[] { 82, 73, 70, 70, 0, 0, 0, 0, 87, 65, 86, 69 })] // RIFF....WAVE and nothing else
    public void NonsenseIsNotAWavFile(byte[] data)
    {
        var path = Local("x.wav", data);
        Assert.Null(WavFile.TryReadInfo(path));
        Assert.False(WavFile.IsPenRecording(path));
        Assert.Throws<InvalidDataException>(() => WavFile.DecodeAdpcm(path, path + ".out"));
        Assert.Throws<InvalidDataException>(() => SoundLevel.Normalize(path, path + ".out"));
    }

    [Theory]
    [InlineData(0.02)]
    [InlineData(0.1)]
    [InlineData(0.6)]
    public void QuietAndLoudSounds_EndUpEquallyLoud(double amplitude)
    {
        var target = Path.Combine(_dir, "out.wav");
        // The silence at the end must not make it seem quieter than it is.
        var gain = SoundLevel.Normalize(Tone("in.wav", amplitude, seconds: 2, silence: 2), target);

        var info = WavFile.TryReadInfo(target)!;
        Assert.Equal((2, 44100), (info.Channels, info.SampleRate));
        Assert.Equal(4, info.Duration.TotalSeconds, 2);
        var samples = Samples(target).Take(2 * 44100 * 2).ToList();
        var loudness = 10 * Math.Log10(2 * samples.Average(s => s / 32768.0 * s / 32768.0)) - 0.691;
        Assert.InRange(loudness, SoundLevel.Target - 0.5, SoundLevel.Target + 0.5);
        Assert.Equal(amplitude < 0.3, gain > 0);
    }

    [Fact]
    public void Peaks_AreNeverCut()
    {
        // One loud knock in a quiet recording: the voice gets louder, the knock stays below the limit.
        var source = Tone("in.wav", 0.01, seconds: 5);
        var info = WavFile.TryReadInfo(source)!;
        using (var file = File.OpenWrite(source))
        {
            file.Position = info.DataStart + 1000;
            for (var i = 0; i < 20; i++) file.Write([0xFF, 0x7F]);
        }
        var target = Path.Combine(_dir, "out.wav");

        SoundLevel.Normalize(source, target);

        Assert.InRange(Samples(target).Max(s => Math.Abs((int)s)), 30000, 32200);
    }

    /// <summary>A tone after some silence, as if somebody took a breath first.</summary>
    private string Recording(double before, double sound, double after, Action<short[]>? change = null)
    {
        var samples = new short[(int)((before + sound + after) * 44100)];
        for (var i = 0; i < (int)(sound * 44100); i++)
            samples[(int)(before * 44100) + i] = (short)(Math.Sin(i * 0.06) * 3000);
        change?.Invoke(samples);
        var path = Path.Combine(_dir, "recording.wav");
        using var file = File.Create(path);
        WavFile.WriteHeader(file, 1, 44100, samples.Length * 2);
        file.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(samples.AsSpan()));
        return path;
    }

    private double LengthAfterTrimming(string source)
    {
        var target = Path.Combine(_dir, "out.wav");
        SoundLevel.Normalize(source, target, trim: true);
        return WavFile.TryReadInfo(target)!.Duration.TotalSeconds;
    }

    [Fact]
    public void Trimming_LeavesOnlyABitOfTheSilenceAround()
    {
        var source = Recording(before: 2, sound: 1, after: 3);
        Assert.InRange(LengthAfterTrimming(source), 1.5, 1.6); // 0.2 s before and 0.35 s after

        SoundLevel.Normalize(source, Path.Combine(_dir, "whole.wav"));
        Assert.Equal(6, WavFile.TryReadInfo(Path.Combine(_dir, "whole.wav"))!.Duration.TotalSeconds, 2);
    }

    [Fact]
    public void Trimming_DoesNotTakeAClickOfTheMouseForASound()
    {
        static void Click(short[] samples)
        {
            for (var i = 0; i < 900; i++) samples[1000 + i] = samples[^(1000 + i)] = (short)(i % 2 == 0 ? 9000 : -9000); // 20 ms
        }
        Assert.InRange(LengthAfterTrimming(Recording(2, 1, 2, Click)), 1.5, 1.6);
    }

    [Theory]
    [InlineData(0.001)]
    [InlineData(0.05)]
    [InlineData(0.19)]
    [InlineData(0.38)]
    public void AClickAtTheEnd_DoesNotMakeTheVoiceQuieter(double more)
    {
        // The voice is quiet, and somebody clicks right after the last word.
        static void Quiet(short[] samples)
        {
            for (var i = 0; i < samples.Length; i++) samples[i] = (short)(samples[i] / 10);
        }
        static void WithClick(short[] samples)
        {
            Quiet(samples);
            for (var i = 0; i < 900; i++) samples[^(200 + i)] = (short)(i % 2 == 0 ? 9000 : -9000); // 20 ms
        }
        var target = Path.Combine(_dir, "out.wav");
        var expected = SoundLevel.Normalize(Recording(0.3, 2 + more, 0.2, Quiet), target, trim: true);

        var gain = SoundLevel.Normalize(Recording(0.3, 2 + more, 0.2, WithClick), target, trim: true);

        Assert.InRange(gain, expected - 0.5, expected + 0.5);
        Assert.True(Samples(target).Skip(2 * 44100).Max(s => Math.Abs((int)s)) < 20_000, "the click is gone");
    }

    [Theory]
    [InlineData(0.05)]
    [InlineData(0.2)]
    [InlineData(0.4)]
    [InlineData(0.55)]
    [InlineData(0.62)]
    public void AWordInAShortRecording_IsAsLoudAsInALongOne(double before)
    {
        static void Noise(short[] samples)
        {
            for (var i = 0; i < samples.Length; i++) samples[i] += (short)(i % 7 * 10 - 30); // that of a quiet room
        }
        var target = Path.Combine(_dir, "out.wav");
        var expected = SoundLevel.Normalize(Recording(1, 0.35, 1, Noise), target, trim: true);

        var gain = SoundLevel.Normalize(Recording(before, 0.35, 0.65 - before, Noise), target, trim: true);

        Assert.InRange(gain, expected - 3, expected + 3);
    }

    /// <summary>They belong to the voice, which seems quieter with them than one long tone.</summary>
    [Fact]
    public void PausesBetweenSyllables_CountIntoTheLoudness()
    {
        static void Syllables(short[] samples)
        {
            for (var i = 0; i < samples.Length; i++)
                if (i / 4410 % 2 == 1) samples[i] = 0; // each has 0.1 s and so does the pause after it
        }
        var target = Path.Combine(_dir, "out.wav");
        var tone = SoundLevel.Normalize(Recording(0, 3, 0), target);

        Assert.Equal(tone + 3, SoundLevel.Normalize(Recording(0, 3, 0, Syllables), target), 1);
    }

    [Fact]
    public void Trimming_KeepsASoundWithoutAnySilence_AndSilenceItself()
    {
        Assert.Equal(1, LengthAfterTrimming(Recording(0, 1, 0)), 2);
        Assert.Equal(2, LengthAfterTrimming(Recording(1, 0, 1)), 2);
    }

    [Fact]
    public void Silence_StaysSilence()
    {
        var target = Path.Combine(_dir, "out.wav");
        Assert.Equal(0, SoundLevel.Normalize(Tone("in.wav", 0, channels: 2), target));
        Assert.All(Samples(target), s => Assert.Equal(0, s));
    }

    // --- names in the recordings -------------------------------------------------------------------

    private static byte[] AudioOf(string path)
    {
        var info = WavFile.TryReadInfo(path)!;
        return File.ReadAllBytes(path).AsSpan((int)info.DataStart, (int)info.DataLength).ToArray();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Name_IsWrittenBehindTheSound_WhichStaysTheSame(bool madeByThePen)
    {
        var path = madeByThePen ? Local("rec.wav", Convert.FromBase64String(PenRecording)) : Tone("in.wav", 0.1, channels: 2);
        var (audio, info) = (AudioOf(path), WavFile.TryReadInfo(path)!);
        Assert.Null(info.Title);

        // Longer, shorter and of an odd length: nothing of the one before may stay.
        foreach (var title in new[] { "Příšerka z ledničky, která nerada vstává", "Děda", "Žluťoučký kůň", "abc" })
        {
            WavFile.SetTitle(path, $" {title} ");
            Assert.Equal(info with { Title = title }, WavFile.TryReadInfo(path));
            Assert.Equal(audio, AudioOf(path));
            var bytes = File.ReadAllBytes(path);
            var size = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(4)) + 8;
            // The pen fills its files up to whole sectors; the header does not count that.
            Assert.Equal(madeByThePen ? (size + 511) / 512 * 512 : size, bytes.Length);
        }

        WavFile.SetTitle(path, "");
        Assert.Equal(info, WavFile.TryReadInfo(path));
        Assert.Equal(audio, AudioOf(path));
        Assert.Equal(madeByThePen, WavFile.IsPenRecording(path));
    }

    [Fact]
    public void Name_CountsOnlyWhenTheHeaderKnowsAboutIt()
    {
        var path = Tone("in.wav", 0.1);
        var size = File.ReadAllBytes(path).AsSpan(4, 4).ToArray();
        WavFile.SetTitle(path, "Lednice");
        using (var file = File.OpenWrite(path)) // interrupted before the last step
        {
            file.Position = 4;
            file.Write(size);
        }
        Assert.Null(WavFile.TryReadInfo(path)!.Title);
        Assert.Equal(1, WavFile.TryReadInfo(path)!.Duration.TotalSeconds, 3);
    }

    [Fact]
    public void Name_WrittenByAnotherProgramBeforeTheSound_IsReadToo()
    {
        var bytes = File.ReadAllBytes(Tone("in.wav", 0.1)).ToList();
        bytes.InsertRange(36, [.. "LIST"u8, 24, 0, 0, 0, .. "INFOISFT"u8, 4, 0, 0, 0, 1, 2, 3, 0, .. "INAM"u8, 0, 0, 0, 0]);
        Assert.Null(WavFile.TryReadInfo(Local("empty.wav", [.. bytes]))!.Title);

        bytes = File.ReadAllBytes(Tone("in.wav", 0.1)).ToList();
        bytes.InsertRange(36, [.. "LIST"u8, 16, 0, 0, 0, .. "INFOINAM"u8, 4, 0, 0, 0, .. "Pes\0"u8]);
        var path = Local("named.wav", [.. bytes]);
        Assert.Equal("Pes", WavFile.TryReadInfo(path)!.Title);
        var audio = AudioOf(path);
        WavFile.SetTitle(path, "Kočka");
        Assert.Equal("Kočka", WavFile.TryReadInfo(path)!.Title);
        WavFile.SetTitle(path, "");
        Assert.Null(WavFile.TryReadInfo(path)!.Title); // the old one does not come back
        Assert.Equal(audio, AudioOf(path));
    }

    [Theory]
    [InlineData(0u)] // the battery ran out before the length was written
    [InlineData(0xFFFFFFFFu)] // written by a program that did not know it yet
    public void Name_InARecordingWithAWrongLength_DoesNotTouchTheSound(uint length)
    {
        var path = Tone("in.wav", 0.1);
        var (audio, info) = (AudioOf(path), WavFile.TryReadInfo(path)!);
        using (var file = File.OpenWrite(path))
        {
            file.Position = info.DataStart - 4;
            file.Write(BitConverter.GetBytes(length));
        }
        Assert.Equal(info, WavFile.TryReadInfo(path));

        foreach (var title in new[] { "Lednice", "Děda" })
        {
            WavFile.SetTitle(path, title);
            Assert.Equal(info with { Title = title }, WavFile.TryReadInfo(path));
            Assert.Equal(audio, AudioOf(path));
        }
    }

    [Fact]
    public void Name_IsRefused_WhenTheSoundGoesOnBehindItsEnd()
    {
        var path = Tone("in.wav", 0.1);
        var info = WavFile.TryReadInfo(path)!;
        using (var file = File.OpenWrite(path))
        {
            file.Position = info.DataStart - 4;
            file.Write(BitConverter.GetBytes((int)info.DataLength / 2));
        }
        var before = File.ReadAllBytes(path);

        Assert.Throws<InvalidDataException>(() => WavFile.SetTitle(path, "Lednice"));
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public void AnEmptySound_IsNotTakenForACutOne()
    {
        var path = Tone("in.wav", 0.1, seconds: 0);
        WavFile.SetTitle(path, "Ticho");
        Assert.Equal((0, "Ticho"), (WavFile.TryReadInfo(path)!.DataLength, WavFile.TryReadInfo(path)!.Title));
    }

    [Fact]
    public void Name_CannotBeWrittenIntoSomethingElse() =>
        Assert.Throws<InvalidDataException>(() => WavFile.SetTitle(Local("x.wav", [1, 2, 3]), "Lednice"));

    [Fact]
    public async Task NamingOnThePen_ChangesOnlyTheName_AndLeavesNoBackup()
    {
        var backups = new BackupStore(_paths);
        await using var queue = new TransferQueue(new NoDownloads(), new PenWriter(), backups);
        var file = OnPen("Rec/Rec301.wav", Convert.FromBase64String(PenRecording));
        var audio = AudioOf(file);
        var recording = new PenFileRef("Rec/Rec301.wav", "REC301");

        var job = await FinishAsync(queue.EnqueueName(Pen, recording, "Babička", "REC301 · Babička", 252));

        Assert.Equal((TransferState.Done, false), (job.State, job.CanUndo));
        Assert.Equal("Babička", Assert.Single(PenContentReader.Read(Pen).Sounds).Title);
        Assert.Equal(audio, AudioOf(file));
        Assert.Empty(backups.List());
        Assert.Empty(Directory.GetFiles(_paths.BackupsDirectory, "*.bnl"));
    }

    [Fact]
    public async Task Naming_WaitsForAMoment_UntilNobodyReadsTheRecording()
    {
        var file = OnPen("Rec/Rec301.wav", Convert.FromBase64String(PenRecording));
        var reader = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        var naming = Task.Run(() => new PenWriter().NameSoundAsync(_pen, "Rec/Rec301.wav", "Babička", CancellationToken.None));
        await Task.Delay(300);
        await reader.DisposeAsync();
        await naming.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("Babička", WavFile.TryReadInfo(file)!.Title);
    }

    private static byte[] Id3(int size, byte flags = 0) =>
        [.. "ID3"u8, 3, 0, flags, (byte)(size >> 21 & 0x7F), (byte)(size >> 14 & 0x7F), (byte)(size >> 7 & 0x7F), (byte)(size & 0x7F),
            .. new byte[size], .. (flags & 0x10) != 0 ? new byte[10] : []];

    [Fact]
    public void TagsOfAnMp3_AreRemoved_AndTheSoundStays()
    {
        byte[] sound = [0xFF, 0xFB, 0x90, 0x64, 1, 2, 3, 4, 5];
        foreach (var tags in new byte[][] { [], Id3(0), Id3(421), Id3(300, flags: 0x10), [.. Id3(5), .. Id3(200)] })
        {
            var file = Local("a.mp3", [.. tags, .. sound]);
            Mp3File.RemoveTags(file);
            Assert.Equal(sound, File.ReadAllBytes(file));
        }
        Assert.Equal(["a.mp3"], Directory.GetFiles(_dir).Select(Path.GetFileName));
    }

    [Fact]
    public void TagsOfSomethingElse_AreLeftAlone()
    {
        foreach (var data in new byte[][] { [], [1, 2, 3], Id3(20), [.. Id3(5), 1, 2, 3, 4], Id3(900)[..500] })
        {
            var file = Local("a.mp3", data);
            Assert.Throws<InvalidDataException>(() => Mp3File.RemoveTags(file));
            Assert.Equal(data, File.ReadAllBytes(file));
        }
    }

    /// <summary>Only there an open file cannot be deleted.</summary>
    public static bool OnWindows => OperatingSystem.IsWindows();

    [Fact(Skip = "Needs the file sharing of Windows.", SkipUnless = nameof(OnWindows))]
    public async Task Deleting_WaitsForAMoment_UntilNobodyReadsTheFile()
    {
        var file = OnPen("song.mp3", [1, 2, 3]);
        var reader = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        var deleting = Task.Run(() => new PenWriter().DeleteAsync(_pen, "song.mp3", CancellationToken.None));
        await Task.Delay(300);
        await reader.DisposeAsync();
        await deleting.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(File.Exists(file));
    }

    /// <summary>An antivirus or a preview allows the deletion, but on Windows the name is taken until it is done.</summary>
    [Fact]
    public async Task Replacing_WorksAlsoWhileSomebodyStillReadsTheOldSound()
    {
        var old = OnPen("Rec/Rec306.wav", File.ReadAllBytes(Tone("old.wav", 0.1)));
        var sound = Tone("new.wav", 0.2);
        var content = File.ReadAllBytes(sound);
        await using var queue = new TransferQueue(new NoDownloads(), new PenWriter(), new BackupStore(_paths));
        var reader = new FileStream(old, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var done = Task.Delay(500).ContinueWith(_ => reader.Dispose());

        var job = await FinishAsync(queue.EnqueueSound(Pen, new SoundFile(sound, "Rec/Rec306.wav"), "REC306", new PenFileRef("Rec/Rec306.wav", "REC306")));

        Assert.Equal((TransferState.Done, TransferError.None), (job.State, job.Error));
        Assert.Equal(content, File.ReadAllBytes(old));
        await done;
    }

    [Fact]
    public async Task NamesOfSounds_StayOutOfTheLog()
    {
        OnPen("Rec/Rec301.wav", Convert.FromBase64String(PenRecording));
        OnPen("Babicka.mp3", [1, 2, 3]);
        OnPen("doprava.bnl", [1, 2, 3]);
        var log = new Lines();
        await using var queue = new TransferQueue(new NoDownloads(), new PenWriter(), new BackupStore(_paths), log);

        await FinishAsync(queue.EnqueueName(Pen, new PenFileRef("Rec/Rec301.wav", "REC301"), "Babička", "REC301 · Babička", 252));
        await FinishAsync(queue.EnqueueSound(Pen, new SoundFile(Local("b.wav", [1]), "Rec/Rec302.wav"), "REC302 · Babička"));
        var deleted = await FinishAsync(queue.EnqueueDelete(Pen, new PenFileRef("Rec/Rec301.wav", "REC301 · Babička"), 252));
        await FinishAsync(queue.EnqueueRestore(Pen, deleted.Backups.Single()));
        await FinishAsync(queue.EnqueueDelete(Pen, new PenFileRef("Babicka.mp3", "Babička"), 3));
        await FinishAsync(queue.EnqueueDelete(Pen, new PenFileRef("missing.mp3", "Babička"), 3)); // fails
        await FinishAsync(queue.EnqueueDelete(Pen, new PenFileRef("doprava.bnl", "Doprava"), 3));

        var text = string.Join('\n', log.All);
        Assert.DoesNotContain("Babi", text);
        Assert.Contains("Rec/Rec301.wav", text);
        Assert.Contains("Doprava", text); // books are not a secret
    }

    private sealed class Lines : ILogger
    {
        public ConcurrentQueue<string> All { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => All.Enqueue(formatter(state, exception));
    }

    [Fact]
    public async Task WhenNamingFails_TheCopyStaysInTheBackups()
    {
        var backups = new BackupStore(_paths);
        await using var queue = new TransferQueue(new NoDownloads(), new BrokenWriter(new PenWriter(), ""), backups);
        OnPen("Rec/Rec301.wav", [9, 9]);

        var job = await FinishAsync(queue.EnqueueName(Pen, new PenFileRef("Rec/Rec301.wav", "REC301"), "Babička", "REC301 · Babička", 2));

        Assert.Equal(TransferState.Failed, job.State);
        Assert.Equal([9, 9], File.ReadAllBytes(backups.PathOf(Assert.Single(backups.List()))));
    }

    [Theory]
    [InlineData("song.mp3")]
    [InlineData("atlas_1978.bnl")]
    [InlineData("Rec/../x.wav")]
    public async Task OnlyRecordingsAreNamed(string path) =>
        await Assert.ThrowsAsync<InvalidDataException>(() => new PenWriter().NameSoundAsync(_pen, path, "x", CancellationToken.None));

    // --- names of the songs -------------------------------------------------------------------------

    [Fact]
    public void Names_SurviveARestart_AndBelongToOneRecording()
    {
        var sound = new PenSound("Rec/Rec306.wav", 1000, default);
        new SoundNotes(_paths).Save(new SoundNote(sound.Path, sound.Size, " Lednice ", TimeSpan.FromSeconds(3)));

        var notes = new SoundNotes(_paths);
        Assert.Equal(("Lednice", TimeSpan.FromSeconds(3)), (notes.Find(sound)!.Title, notes.Find(sound)!.Duration));
        // The pen recorded something else for the same sticker.
        Assert.Null(notes.Find(sound with { Size = 2000 }));

        notes.Save(new SoundNote(sound.Path, sound.Size, ""));
        Assert.Null(new SoundNotes(_paths).Find(sound));
    }

    [Fact]
    public void DamagedNames_AreForgotten_NotFatal()
    {
        Directory.CreateDirectory(_paths.Root);
        File.WriteAllText(_paths.SoundNotesFile, "{ nonsense");
        var notes = new SoundNotes(_paths);
        Assert.Null(notes.Find(new PenSound("song.mp3", 1, default)));
        notes.Save(new SoundNote("song.mp3", 1, "Song"));
        Assert.NotNull(new SoundNotes(_paths).Find(new PenSound("song.mp3", 1, default)));
    }

    // --- transfers ----------------------------------------------------------------------------------

    private sealed class NoDownloads : IBookDownloader
    {
        public Task<string> GetAsync(BookFile file, IProgress<long>? progress, CancellationToken ct) =>
            throw new InvalidOperationException("A sound must not download anything.");
    }

    private sealed class BrokenWriter(PenWriter inner, string failsFor) : IPenFileWriter
    {
        public Task<WriteOutcome> WriteAsync(string penRoot, string sourcePath, string fileName, IProgress<long>? progress,
            Action? onVerifying, CancellationToken ct, Func<Task>? makeWay = null, long? reserve = PenWriter.SpaceReserve) =>
            sourcePath == failsFor
                ? throw new ChecksumMismatchException("broken")
                : inner.WriteAsync(penRoot, sourcePath, fileName, progress, onVerifying, ct, makeWay, reserve);

        public Task NameSoundAsync(string penRoot, string path, string name, CancellationToken ct) =>
            throw new ChecksumMismatchException("broken");

        public Task DeleteAsync(string penRoot, string fileName, CancellationToken ct) => inner.DeleteAsync(penRoot, fileName, ct);

        public long? FreeSpace(string penRoot) => inner.FreeSpace(penRoot);
    }

    private static async Task<TransferJob> FinishAsync(TransferJob? job)
    {
        Assert.NotNull(job);
        for (var i = 0; !job.IsFinished && i < 500; i++) await Task.Delay(10);
        Assert.True(job.IsFinished);
        return job;
    }

    [Fact]
    public async Task Sound_IsWrittenToItsPlace_EvenWithoutTheFolder()
    {
        await using var queue = new TransferQueue(new NoDownloads(), new PenWriter(), new BackupStore(_paths));
        var local = Local("a.wav", [1, 2, 3]);

        var job = await FinishAsync(queue.EnqueueSound(Pen, new SoundFile(local, "Rec/Rec306.wav"), "Lednice"));

        Assert.Equal((TransferState.Done, false), (job.State, job.CanUndo));
        Assert.Equal([1, 2, 3], File.ReadAllBytes(Path.Combine(_pen, "Rec/Rec306.wav")));
        Assert.Equal(["Rec306.wav"], Directory.GetFiles(Path.Combine(_pen, "Rec")).Select(Path.GetFileName));
    }

    [Fact]
    public async Task ReplacedSound_IsBackedUp_AndCanBePutBack()
    {
        var backups = new BackupStore(_paths);
        await using var queue = new TransferQueue(new NoDownloads(), new PenWriter(), backups);
        var file = OnPen("Rec/Rec306.wav", [9, 9]);
        var old = new PenFileRef("Rec/Rec306.wav", "Stará");

        var job = await FinishAsync(queue.EnqueueSound(Pen, new SoundFile(Local("a.wav", [1, 2, 3]), old.FileName), "Nová", old));

        Assert.Equal((TransferState.Done, true), (job.State, job.CanUndo));
        Assert.Equal([1, 2, 3], File.ReadAllBytes(file));
        var backup = Assert.Single(backups.List());
        Assert.Equal(("Stará", "Rec/Rec306.wav", BackupReason.Replaced), (backup.Title, backup.FileName, backup.Reason));

        await FinishAsync(queue.EnqueueDelete(Pen, new PenFileRef("Rec/Rec306.wav", "Nová"), 3));
        await FinishAsync(queue.EnqueueRestore(Pen, backup));
        Assert.Equal([9, 9], File.ReadAllBytes(file));
    }

    [Fact]
    public async Task WhenTheNewSoundFails_TheOldOneComesBack()
    {
        var local = Local("a.wav", [1, 2, 3]);
        await using var queue = new TransferQueue(new NoDownloads(), new BrokenWriter(new PenWriter(), local), new BackupStore(_paths));
        var file = OnPen("Rec/Rec306.wav", [9, 9]);

        var job = await FinishAsync(queue.EnqueueSound(Pen, new SoundFile(local, "Rec/Rec306.wav"), "Nová",
            new PenFileRef("Rec/Rec306.wav", "Stará")));

        Assert.Equal(TransferState.Failed, job.State);
        Assert.Equal([9, 9], File.ReadAllBytes(file));
    }

    [Fact]
    public async Task ASoundThatDoesNotFit_LeavesTheOldOneAlone()
    {
        var backups = new BackupStore(_paths);
        await using var queue = new TransferQueue(new NoDownloads(), new PenWriter(_ => PenWriter.SpaceReserve), backups);
        var file = OnPen("Rec/Rec306.wav", [9, 9]);

        var job = await FinishAsync(queue.EnqueueSound(Pen, new SoundFile(Local("a.wav", [1, 2, 3]), "Rec/Rec306.wav"), "Nová",
            new PenFileRef("Rec/Rec306.wav", "Stará")));

        Assert.Equal(TransferError.NoSpaceOnPen, job.Error);
        Assert.Equal([9, 9], File.ReadAllBytes(file));
        Assert.Empty(backups.List());
    }

    [Fact]
    public async Task AnUnexpectedSound_IsNeverOverwritten()
    {
        await using var queue = new TransferQueue(new NoDownloads(), new PenWriter(), new BackupStore(_paths));
        var file = OnPen("Rec/Rec306.wav", [9, 9]); // recorded since the app last looked

        var job = await FinishAsync(queue.EnqueueSound(Pen, new SoundFile(Local("a.wav", [1, 2, 3]), "Rec/Rec306.wav"), "Nová"));

        Assert.Equal(TransferError.NameConflict, job.Error);
        Assert.Equal([9, 9], File.ReadAllBytes(file));
    }
}
