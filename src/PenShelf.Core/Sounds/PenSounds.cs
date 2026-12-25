using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using PenShelf.Core.Pen;

namespace PenShelf.Core.Sounds;

/// <summary>The user's own sound on the pen: a recording for a sticker, or a song.</summary>
/// <param name="Path">Relative to the pen's root, always with '/': "Rec/Rec306.wav" or "song.mp3".</param>
/// <param name="Duration">Known for WAV files only.</param>
/// <param name="Title">Name written in the WAV file itself, so it travels with the pen and ends with the sound.</param>
public sealed record PenSound(string Path, long Size, DateTimeOffset LastWriteTime, TimeSpan? Duration = null,
    string? Title = null)
{
    /// <summary>Number of the sticker that plays the sound; null for a song.</summary>
    public int? Sticker => PenSounds.StickerOf(Path);
}

/// <summary>
/// Where the pen keeps the user's own sounds. A sticker REC306 plays "Rec/Rec306.wav", whatever the book; the pen
/// records its own there too. MP3 files in the root are played one after another with the power button.
/// </summary>
public static partial class PenSounds
{
    public const string StickerFolder = "Rec";

    /// <summary>The stickers sold for recording ("Kouzelné samolepky 2"): REC301 to REC408.</summary>
    public const int FirstSticker = 301;
    public const int LastSticker = 408;

    /// <summary>The pen shows no names, but it is known to have trouble with long ones.</summary>
    private const int MusicNameLength = 10;

    /// <summary>Windows keeps these names for devices, whatever the type of the file.</summary>
    private static readonly string[] NotForFiles =
        [.. new[] { "con", "prn", "aux", "nul" }.Concat(Enumerable.Range(1, 9).SelectMany(n => new[] { $"com{n}", $"lpt{n}" })).Select(n => n + ".mp3")];

    private static readonly EnumerationOptions FilesOnly = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = true,
        MatchCasing = MatchCasing.CaseInsensitive,
        MatchType = MatchType.Simple,
        AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
    };

    [GeneratedRegex(@"^Rec/Rec(?<number>\d{3})\.wav$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex StickerPattern { get; }

    public static string StickerPath(int number) =>
        string.Create(CultureInfo.InvariantCulture, $"{StickerFolder}/Rec{number:000}.wav");

    public static int? StickerOf(string path) =>
        StickerPattern.Match(path) is { Success: true } match
            ? int.Parse(match.Groups["number"].ValueSpan, CultureInfo.InvariantCulture)
            : null;

    /// <summary>A path this app may write to or delete on the pen: exactly a sticker's file, or a song in the root.</summary>
    public static bool IsSafePath(string path) => StickerOf(path) is not null || IsMusicName(path);

    private static bool IsMusicName(string name) =>
        name.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase) && !name.StartsWith('.') && PenWriter.IsFatName(name);

    /// <summary>Lists the sounds; of a WAV file only the beginning and the end are read, for its length and name.</summary>
    public static IReadOnlyList<PenSound> Read(string penRoot)
    {
        var sounds = new List<PenSound>();
        var folder = new DirectoryInfo(Path.Combine(penRoot, StickerFolder));
        if (folder.Exists)
            sounds.AddRange(folder.EnumerateFiles("*.wav", FilesOnly)
                .Where(f => StickerOf($"{StickerFolder}/{f.Name}") is not null)
                .Select(f => Describe(f, $"{StickerFolder}/{f.Name}", WavFile.TryReadInfo(f.FullName)))
                .OrderBy(s => s.Sticker));
        // The pen plays songs in the order they were copied.
        sounds.AddRange(new DirectoryInfo(penRoot).EnumerateFiles("*.mp3", FilesOnly)
            .Where(f => IsMusicName(f.Name))
            .Select(f => Describe(f, f.Name, null))
            .OrderBy(s => s.LastWriteTime).ThenBy(s => s.Path, StringComparer.OrdinalIgnoreCase));
        return sounds;
    }

    private static PenSound Describe(FileInfo file, string path, WavInfo? info) =>
        new(path, file.Length, new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero), info?.Duration, info?.Title);

    /// <summary>
    /// What the user typed as a name, without spaces around it. The text box counts halves of characters, so an emoji at its
    /// limit is cut in two, and a half cannot be written anywhere. A pasted tab or end of a line becomes a space.
    /// </summary>
    public static string CleanTitle(string title) =>
        string.Concat(title.EnumerateRunes().Where(r => r != Rune.ReplacementChar).Select(r => Rune.IsControl(r) ? " " : r.ToString())).Trim();

    /// <summary>A short name without diacritics for a song, different from all <paramref name="taken"/> paths.</summary>
    public static string MusicName(string title, IEnumerable<string> taken)
    {
        var plain = new StringBuilder();
        foreach (var c in title.Normalize(NormalizationForm.FormD))
        {
            if (char.IsAsciiLetterOrDigit(c) || c is '-' or '_') plain.Append(c);
            else if (c is 'ł' or 'Ł') plain.Append(c == 'ł' ? 'l' : 'L');
            else if (char.IsWhiteSpace(c) && plain.Length > 0 && plain[^1] != '_') plain.Append('_');
        }
        var name = plain.ToString().Trim('_', '-');
        if (name.Length == 0) name = "sound";
        if (name.Length > MusicNameLength) name = name[..MusicNameLength].TrimEnd('_', '-');

        var used = taken.Concat(NotForFiles).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var candidate = name + ".mp3";
        for (var i = 2; used.Contains(candidate); i++)
        {
            var suffix = i.ToString(CultureInfo.InvariantCulture);
            candidate = name[..Math.Min(name.Length, MusicNameLength - suffix.Length)] + suffix + ".mp3";
        }
        return candidate;
    }
}
