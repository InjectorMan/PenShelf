using System.Text;
using System.Text.RegularExpressions;

namespace PenShelf.Core.Matching;

/// <summary>
/// Normalizes book file names and titles so that an old file on the pen ("Atlas_sveta.bnl") can be paired with
/// a catalog book ("Atlas světa", "atlas_sveta_1978.bnl"). Matching on the resulting keys is exact, not fuzzy:
/// fuzzy scoring produced wrong pairs on a real pen. The only wildcard is <see cref="LostLetterPattern"/>: a fixed
/// rule for letters that the tool which wrote the pen could not encode and replaced with "_".
/// </summary>
public static partial class FileNameKey
{
    [GeneratedRegex(@"(\.bnl)+$", RegexOptions.IgnoreCase)]
    private static partial Regex Extension();

    // The time of the upload, before the name or behind it: "1784196189-4088_globus-junior", "_3328-20220222-123801",
    // "_2495-2025-11-20".
    [GeneratedRegex(@"^(\d{10}-)+|-(\d{8}-\d{6}|\d{4}-\d{2}-\d{2})$")]
    private static partial Regex UploadTime();

    // "_3571", " 3571", "-3571", and what an upload may leave behind it: "_3021-1", "_3273-".
    [GeneratedRegex(@"[ _-](?<number>\d{3,5})(-\d{1,2}){0,2}[ _-]*$")]
    private static partial Regex NumberBehind();

    // The Polish edition has it in front: "4088_globus-junior".
    [GeneratedRegex(@"^(?<number>\d{4})[ _-]+(?=\D)")]
    private static partial Regex NumberInFront();

    [GeneratedRegex(@"[^a-z0-9]+")]
    private static partial Regex NonAlphanumeric();

    /// <summary>The number of the book, if the name has one, and the name without it.</summary>
    private static (string? Number, string Name) Split(string fileNameOrTitle)
    {
        var s = UploadTime().Replace(Extension().Replace(fileNameOrTitle.Trim(), ""), "");
        var match = NumberBehind().Match(s);
        if (!match.Success) match = NumberInFront().Match(s);
        return match.Success ? (match.Groups["number"].Value, s.Remove(match.Index, match.Length)) : (null, s);
    }

    public static string Key(string fileNameOrTitle) =>
        NonAlphanumeric().Replace(SearchText.Normalize(Split(fileNameOrTitle).Name), " ").Trim();

    /// <summary>
    /// Pattern for names whose "_" may stand for a letter the writing tool could not encode ("Ka_párkova hudebka"
    /// for "Kašpárkova hudebka", "Starověké _ecko" for "Starověké Řecko"). Each "_" matches one letter, a space or
    /// nothing; the pattern must match a whole <see cref="Key"/>. Null when the name has no "_", and when so little is left
    /// of it that it would fit all kinds of titles.
    /// </summary>
    public static Regex? LostLetterPattern(string fileName)
    {
        var s = Split(fileName).Name;
        var lost = s.Count(c => c == '_');
        if (lost == 0 || s.Count(char.IsLetterOrDigit) < Math.Max(4, 2 * lost)) return null;

        var parts = SearchText.Normalize(s).Split('_').Select(p => NonAlphanumeric().Replace(p, " ")).ToArray();
        parts[0] = parts[0].TrimStart();
        parts[^1] = parts[^1].TrimEnd();
        var sb = new StringBuilder("^");
        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            // "a _ b": the "_" is a plain separator, keep a single space around it.
            if (i > 0 && part.StartsWith(' ') && parts[i - 1].EndsWith(' ')) part = part[1..];
            if (i > 0) sb.Append("[a-z ]?");
            sb.Append(Regex.Escape(part));
        }
        return new Regex(sb.Append('$').ToString(), RegexOptions.CultureInvariant);
    }

    /// <summary>Book number from the file name ("…_3571.bnl", "4088_….bnl"), or null.</summary>
    public static string? Number(string fileName) => Split(fileName).Number;
}
