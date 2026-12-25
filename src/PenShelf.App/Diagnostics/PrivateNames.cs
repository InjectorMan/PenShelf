using System.Text.RegularExpressions;
using Serilog.Events;
using Serilog.Formatting;

namespace PenShelf.App.Diagnostics;

/// <summary>
/// Hides what people call their own things. The log may be sent with a problem report, and error messages of the system
/// contain whole paths: a song on the pen is named after its title, a recording may lie in a folder called after a child,
/// and so may be a pen.
/// </summary>
public static partial class PrivateNames
{
    private const string Sound = @"\.(?<type>mp3|m4a|m4b|mp4|wav|aac|aiff?|caf|flac|wma|ogg|opus)\b";
    private const string Hidden = "(hidden)";

    /// <summary>Anything but the end of a name; an apostrophe inside a word is a part of it ("Don't worry").</summary>
    private const string InName = @"(?:[^'""\r\n]|'(?=\w))";

    /// <summary>
    /// A disk with the original name of a pen, whatever number the system gave to it. The name has to end there: "ALBI ANEZKA"
    /// is what somebody calls it.
    /// </summary>
    private const string NotAPen = @"(?!ALBI(?: ?\d+)?(?:$|[/'"",.)]))";

    /// <summary>A name or a path in quotation marks, a path without them up to its end, or a single word.</summary>
    [GeneratedRegex(@"(?:(?<=(?:^|[\s(:])['""])[^\r\n]*?" + Sound + @"(?=(?:\.\w+)?['""])|(?:[^\s'""\\/]+)?[\\/]" + InName + "*?" + Sound
        + @"|[^\s'""\\/]+" + Sound + ")", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex SoundFile();

    /// <summary>
    /// A sticker on the pen has only a number, and the files the app works with have no names at all. Other recorders call
    /// their files REC001, too, and those lie in a folder of the user.
    /// </summary>
    [GeneratedRegex(@"^((/Volumes/[^/]+|/(run/)?media/[^/]+/[^/]+|[a-z]:)?[\\/]?Rec[\\/]|)Rec\d{3}\.\w+$|(^|[\\/])(play-)?[0-9a-f]{32}\.\w+$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WithoutName();

    /// <summary>Disks are mounted under their names; on Linux also in a folder of the user.</summary>
    [GeneratedRegex("(?<=/Volumes/|/media/)" + NotAPen + @"(?:[^/'""\r\n]|'(?=\w))+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex DiskOrUser();

    [GeneratedRegex(@"(?<=/media/\(hidden\)/)" + NotAPen + @"(?:[^/'""\r\n]|'(?=\w))+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex DiskOfUser();

    public static string Hide(string text)
    {
        text = SoundFile().Replace(text, m => WithoutName().IsMatch(m.Value) ? m.Value : $"{Hidden}.{m.Groups["type"].Value}");
        text = DiskOrUser().Replace(text, Hidden);
        return DiskOfUser().Replace(text, Hidden);
    }

    /// <summary>Writes the lines of the log without those names and that of the user, wherever in a message or an error they are.</summary>
    public sealed class Formatter(ITextFormatter inner, string userProfile) : ITextFormatter
    {
        public void Format(LogEvent logEvent, TextWriter output)
        {
            using var line = new StringWriter();
            inner.Format(logEvent, line);
            output.Write(ProblemReport.Redact(line.ToString(), userProfile));
        }
    }
}
