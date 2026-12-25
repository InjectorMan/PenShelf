using System.Diagnostics;
using PenShelf.Core;
using PenShelf.Core.Sounds;

namespace PenShelf.App.Services;

/// <summary>A sound file that no program here can open or make.</summary>
public sealed class SoundException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>What the app needs from the system to work with sounds; there is no such library in .NET.</summary>
public interface ISoundTools
{
    /// <summary>Converts any sound file to 16-bit PCM at 44.1 kHz.</summary>
    /// <exception cref="SoundException">The file cannot be read as a sound.</exception>
    Task DecodeAsync(string source, string wav, CancellationToken ct);

    /// <summary>False when nothing here can work, because the system comes without media functions.</summary>
    bool HasMedia => true;

    /// <summary>Whether <see cref="EncodeMp3Async"/> can work on this computer.</summary>
    bool CanEncodeMp3 { get; }

    Task EncodeMp3Async(string wav, string mp3, CancellationToken ct);

    /// <summary>Plays the file on this computer; completes when it ends, or soon after a cancellation.</summary>
    Task PlayAsync(string file, CancellationToken ct);
}

/// <summary>
/// Uses the programs every Mac has: afconvert and afplay. They cannot make an MP3, for that ffmpeg has to be installed.
/// </summary>
public sealed class MacSoundTools : ISoundTools
{
    // An app started from Finder does not get the PATH of the shell.
    private static readonly string? Ffmpeg =
        new[] { "/opt/homebrew/bin/ffmpeg", "/usr/local/bin/ffmpeg" }.FirstOrDefault(File.Exists);

    public bool CanEncodeMp3 => Ffmpeg is not null;

    public async Task DecodeAsync(string source, string wav, CancellationToken ct)
    {
        await RunAsync("/usr/bin/afconvert", ["-f", "WAVE", "-d", "LEI16@44100", source, wav], wav, ct);
        // Of the six channels of a film the voice has one of its own, so all of them have to be mixed. Not always: some files
        // with one or two channels end with an error then.
        if (WavFile.TryReadInfo(wav) is { Channels: > 2 })
            await RunAsync("/usr/bin/afconvert", ["-f", "WAVE", "-d", "LEI16@44100", "-c", "2", "--mix", source, wav], wav, ct);
    }

    // No tags: some pens stumble over them.
    public Task EncodeMp3Async(string wav, string mp3, CancellationToken ct) =>
        RunAsync(Ffmpeg ?? throw new SoundException("ffmpeg is not installed."),
            ["-hide_banner", "-v", "error", "-y", "-i", wav, "-map_metadata", "-1", "-id3v2_version", "0",
                "-write_xing", "0", "-codec:a", "libmp3lame", "-b:a", "128k", mp3], mp3, ct);

    public Task PlayAsync(string file, CancellationToken ct) => RunAsync("/usr/bin/afplay", [file], null, ct);

    private static void Kill(Process process)
    {
        try
        {
            process.Kill();
        }
        catch (InvalidOperationException)
        {
            // It has just ended by itself.
        }
    }

    private static async Task RunAsync(string program, string[] arguments, string? result, CancellationToken ct)
    {
        var start = new ProcessStartInfo(program) { RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        var done = false;
        try
        {
            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
            var error = process.StandardError.ReadToEndAsync(CancellationToken.None);
            // At once, on the thread that cancels: when the app is closing, no other gets a turn any more.
            await using (ct.Register(() => Kill(process)))
                await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false); // only then it lets go of the file
            ct.ThrowIfCancellationRequested();
            if (process.ExitCode != 0)
                throw new SoundException($"{Path.GetFileName(program)} failed: {(await error.ConfigureAwait(false) + await output.ConfigureAwait(false)).Trim()}");
            done = true;
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new SoundException($"{program} cannot be started.", ex);
        }
        finally
        {
            if (!done && result is not null) FileHashing.TryDelete(result);
        }
    }
}
