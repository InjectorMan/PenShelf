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
    private const string Sounds = @"\.(?<type>mp3|m4a|m4b|mp4|wav|aac|aiff?|caf|flac|wma|ogg|opus)\b";
    private const string Hidden = "(hidden)";

    /// <summary>A path up to its end, a name in quotation marks, or a single word.</summary>
    [GeneratedRegex(@"((?:[a-z]:)?[\\/][^'""\r\n]*?|(?<=')[^'\r\n]+?|[^\s'""\\/]+)" + Sounds, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SoundFile();

    /// <summary>The stickers have only numbers, and the files the app works with have no names at all.</summary>
    [GeneratedRegex(@"(^|[\\/])(Rec\d{3}|(play-)?[0-9a-f]{32})\.\w+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WithoutName();

    /// <summary>Disks are mounted under their names; on Linux also in a folder of the user.</summary>
    [GeneratedRegex(@"(?<=/Volumes/|/media/)(?!ALBI( ?\d+)?($|[/'"",.\s)]))[^/'""\r\n]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DiskOrUser();

    [GeneratedRegex(@"(?<=/media/\(hidden\)/)(?!ALBI( ?\d+)?($|[/'"",.\s)]))[^/'""\r\n]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DiskOfUser();

    public static string Hide(string text)
    {
        text = SoundFile().Replace(text, m => WithoutName().IsMatch(m.Value) ? m.Value : $"{Hidden}.{m.Groups["type"].Value}");
        text = DiskOrUser().Replace(text, Hidden);
        return DiskOfUser().Replace(text, Hidden);
    }

    /// <summary>Writes the lines of the log without those names, wherever in a message or an error they are.</summary>
    public sealed class Formatter(ITextFormatter inner) : ITextFormatter
    {
        public void Format(LogEvent logEvent, TextWriter output)
        {
            using var line = new StringWriter();
            inner.Format(logEvent, line);
            output.Write(Hide(line.ToString()));
        }
    }
}
