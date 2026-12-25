using System.Buffers.Binary;
using PenShelf.App.Services;

namespace PenShelf.App.UiTests.Fakes;

/// <summary>"Converts" sounds without any program of the system and only remembers what should be playing.</summary>
public sealed class FakeSoundTools : ISoundTools
{
    /// <summary>A file with this content cannot be read as a sound.</summary>
    public const string Unreadable = "not a sound";

    /// <summary>What is made of a sound ends with this; the rest is the sound, so that the tests recognize it.</summary>
    public static byte[] EncodedMp3 => "encoded mp3"u8.ToArray();

    public bool CanEncodeMp3 { get; set; } = true;
    /// <summary>The program for that is there, but broken.</summary>
    public bool FailsToEncode { get; set; }
    public bool HasMedia { get; set; } = true;

    /// <summary>The file being played now.</summary>
    public string? Playing { get; private set; }
    public List<string> Played { get; } = [];
    /// <summary>A sound was stopped before its end.</summary>
    public bool WasSilenced { get; private set; }
    private TaskCompletionSource _end = new();

    /// <summary>How long it takes to let go of the file after it is stopped.</summary>
    public TimeSpan TimeToStop { get; set; }
    /// <summary>A sound that was stopped is not silent until this completes.</summary>
    public Task Silence { get; set; } = Task.CompletedTask;

    /// <summary>The sound that is playing reaches its end.</summary>
    public void EndOfSound() => _end.TrySetResult();

    public async Task DecodeAsync(string source, string wav, CancellationToken ct)
    {
        if (await File.ReadAllTextAsync(source, ct) == Unreadable) throw new SoundException(Unreadable);
        await File.WriteAllBytesAsync(wav, Tone(TimeSpan.FromSeconds(4), 0.02), ct);
    }

    /// <summary>Making of an MP3 takes until this completes.</summary>
    public Task Encoding { get; set; } = Task.CompletedTask;

    public async Task EncodeMp3Async(string wav, string mp3, CancellationToken ct)
    {
        if (FailsToEncode) throw new SoundException("broken");
        await Encoding.WaitAsync(ct);
        await File.WriteAllBytesAsync(mp3, [.. await File.ReadAllBytesAsync(wav, ct), .. EncodedMp3], ct);
    }

    public async Task PlayAsync(string file, CancellationToken ct)
    {
        if (!File.Exists(file)) throw new SoundException("The file is gone."); // the cable has come loose right after the click
        Playing = file;
        Played.Add(file);
        _end = new TaskCompletionSource();
        await using var silenced = ct.Register(() => WasSilenced = true);
        try
        {
            await _end.Task.WaitAsync(ct);
        }
        finally
        {
            await Silence;
            if (TimeToStop > TimeSpan.Zero) await Task.Delay(TimeToStop, CancellationToken.None);
            Playing = null;
        }
    }

    /// <summary>A mono 16-bit PCM file at 8 kHz.</summary>
    public static byte[] Tone(TimeSpan length, double amplitude)
    {
        var samples = (int)(length.TotalSeconds * 8000);
        var file = new byte[44 + samples * 2];
        "RIFF"u8.CopyTo(file);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(4), file.Length - 8);
        "WAVEfmt "u8.CopyTo(file.AsSpan(8));
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(16), 16);
        BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(20), 1);
        BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(22), 1);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(24), 8000);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(28), 16000);
        BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(32), 2);
        BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(34), 16);
        "data"u8.CopyTo(file.AsSpan(36));
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(40), samples * 2);
        for (var i = 0; i < samples; i++)
            BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(44 + i * 2), (short)(Math.Sin(i * 0.3) * amplitude * 32767));
        return file;
    }
}
