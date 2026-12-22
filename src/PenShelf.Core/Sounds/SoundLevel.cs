using System.Runtime.InteropServices;

namespace PenShelf.Core.Sounds;

/// <summary>
/// Makes every sound about equally loud. A voice recorded on a phone is far too quiet for the small speaker of the pen
/// (about 20 dB), while music is usually loud enough.
/// </summary>
public static class SoundLevel
{
    /// <summary>Loudness of the result, close to the scale of ITU-R BS.1770 (LUFS) but without its frequency weighting.</summary>
    public const double Target = -15;

    private const double MaxGain = 30;
    private const double MinGain = -12;
    /// <summary>Quieter parts are silence, which must not count into the average.</summary>
    private const double SilenceGate = -70;
    /// <summary>Pauses between words: this much below the average they do not count either.</summary>
    private const double PauseGate = 10;
    /// <summary>Up to here the samples are only multiplied; above, the peaks are rounded off instead of cut.</summary>
    private const double Knee = 0.7;
    private const double Ceiling = 0.98;

    /// <summary>What is this much below the average counts as the silence around a recording.</summary>
    private const double EdgeGate = 20;
    /// <summary>A sound shorter than this is the click that started or ended the recording.</summary>
    private const double ShortestSound = 0.05;
    private const double SilenceBefore = 0.2;
    private const double SilenceAfter = 0.35;

    /// <summary>
    /// Writes a 16-bit PCM file as stereo with the right loudness; returns by how many decibels it changed. Stereo,
    /// because that is what the official instructions for the stickers ask for.
    /// </summary>
    /// <param name="trim">Cuts off the silence before and after the sound.</param>
    public static double Normalize(string source, string target, bool trim = false, CancellationToken ct = default)
    {
        var info = WavFile.TryReadInfo(source);
        if (info is not { Format: WavInfo.Pcm, BitsPerSample: 16 } || info.BlockAlign != info.Channels * 2)
            throw new InvalidDataException("Expected a 16-bit PCM file.");

        var loudness = Measure(source, info, ct);
        if (trim && !double.IsNaN(loudness)) info = Trim(source, info, loudness - EdgeGate, ct);
        var gain = Math.Clamp(Target - loudness, MinGain, MaxGain);
        if (double.IsNaN(gain)) gain = 0;
        var factor = Math.Pow(10, gain / 20);
        using var output = File.Create(target);
        WavFile.WriteHeader(output, 2, info.SampleRate, info.DataLength / info.BlockAlign * 4);
        var stereo = Array.Empty<short>();
        foreach (var part in Parts(source, info, 0.4))
        {
            ct.ThrowIfCancellationRequested();
            var frames = part.Length / info.Channels;
            if (stereo.Length != frames * 2) stereo = new short[frames * 2];
            for (var i = 0; i < frames; i++)
            {
                stereo[2 * i] = Amplify(part[i * info.Channels], factor);
                stereo[2 * i + 1] = info.Channels == 1 ? stereo[2 * i] : Amplify(part[i * info.Channels + 1], factor);
            }
            output.Write(MemoryMarshal.AsBytes(stereo.AsSpan()));
        }
        return gain;
    }

    private static short Amplify(short sample, double factor)
    {
        var value = sample / 32768.0 * factor;
        var size = Math.Abs(value);
        if (size > Knee) value = Math.Sign(value) * (Knee + (Ceiling - Knee) * Math.Tanh((size - Knee) / (Ceiling - Knee)));
        return (short)Math.Round(value * 32767);
    }

    /// <summary>Average loudness of the parts that are not silent; NaN when all of it is.</summary>
    private static double Measure(string source, WavInfo info, CancellationToken ct)
    {
        var powers = new List<double>();
        foreach (var part in Parts(source, info, 0.4))
        {
            ct.ThrowIfCancellationRequested();
            powers.Add(Power(part, info));
        }
        var heard = powers.Where(p => Loudness(p) > SilenceGate).ToList();
        if (heard.Count == 0) return double.NaN;
        var gate = Loudness(heard.Average()) - PauseGate;
        return Loudness(heard.Where(p => Loudness(p) > gate).Average());
    }

    /// <summary>The channels add up; a single one is going to be played by both.</summary>
    private static double Power(short[] part, WavInfo info)
    {
        double sum = 0;
        foreach (var sample in part) sum += (double)sample * sample;
        return sum / (32768.0 * 32768.0) / (part.Length / info.Channels) * (info.Channels == 1 ? 2 : 1);
    }

    /// <summary>The part of the file from the first to the last sound, with a bit of silence on both sides.</summary>
    private static WavInfo Trim(string source, WavInfo info, double gate, CancellationToken ct)
    {
        const double step = 0.01;
        var needed = (int)Math.Round(ShortestSound / step);
        int first = -1, last = -1, run = 0, index = 0;
        foreach (var part in Parts(source, info, step))
        {
            ct.ThrowIfCancellationRequested();
            run = Loudness(Power(part, info)) > gate ? run + 1 : 0;
            if (run >= needed)
            {
                if (first < 0) first = index - run + 1;
                last = index;
            }
            index++;
        }
        if (first < 0) return info;

        var frames = info.DataLength / info.BlockAlign;
        var from = Math.Max(0, (long)((first * step - SilenceBefore) * info.SampleRate));
        var to = Math.Min(frames, (long)(((last + 1) * step + SilenceAfter) * info.SampleRate));
        return info with { DataStart = info.DataStart + from * info.BlockAlign, DataLength = (to - from) * info.BlockAlign };
    }

    private static double Loudness(double power) => 10 * Math.Log10(power) - 0.691;

    /// <summary>The samples in parts of the given length; the last one is shorter.</summary>
    private static IEnumerable<short[]> Parts(string source, WavInfo info, double seconds)
    {
        using var input = File.OpenRead(source);
        input.Position = info.DataStart;
        var left = info.DataLength / info.BlockAlign;
        while (left > 0)
        {
            var frames = (int)Math.Min(left, Math.Max(1, info.SampleRate * seconds));
            var part = new short[frames * info.Channels];
            input.ReadExactly(MemoryMarshal.AsBytes(part.AsSpan()));
            left -= frames;
            yield return part;
        }
    }
}
