using System.Globalization;
using System.Text;
using PenShelf.App.Localization;

namespace PenShelf.App.Diagnostics;

/// <summary>
/// Builds the text a user can copy or send when something goes wrong: version, system, the error and the end of the
/// log. Paths inside the user's profile are shortened so that the user name does not leave the computer, and neither do
/// the names of their sounds (<see cref="PrivateNames"/>).
/// </summary>
public static class ProblemReport
{
    public static string NewIssueUrl { get; } = AppLinks.Issues + "/new";

    /// <summary>Browsers and GitHub cope with this much; longer links get cut off or refused.</summary>
    public const int MaxIssueUrlLength = 6000;

    public const int LogTailLines = 200;

    public static string Build(Exception? error, IEnumerable<string> logTail, DateTimeOffset now,
        string? userProfile = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine("PenShelf problem report");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Created: {now:yyyy-MM-dd HH:mm:ss zzz}");
        foreach (var (name, value) in SystemInfo.Items())
            sb.AppendLine(CultureInfo.InvariantCulture, $"{name}: {value}");

        if (error is not null)
        {
            sb.AppendLine();
            sb.AppendLine("== Error ==");
            sb.AppendLine(error.ToString());
        }

        var lines = logTail.ToList();
        if (lines.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine(CultureInfo.InvariantCulture, $"== Log (last {lines.Count} lines) ==");
            foreach (var line in lines) sb.AppendLine(line);
        }
        return Redact(sb.ToString(), userProfile ?? DefaultUserProfile());
    }

    /// <summary>
    /// A pre-filled "new issue" page in the UI language (<paramref name="culture"/>, by default the current one).
    /// The full report does not fit; the user pastes or attaches it.
    /// </summary>
    public static string IssueUrl(Exception? error, string? userProfile = null, int maxLength = MaxIssueUrlLength,
        CultureInfo? culture = null)
    {
        culture ??= Loc.Culture;
        var profile = userProfile ?? DefaultUserProfile();
        var title = error is null
            ? ""
            : Redact($"Crash: {error.GetType().Name}: {FirstLine(error.Message)}", profile);
        if (title.Length > 120) title = title[..117] + "...";

        var details = error is null ? "" : Redact(error.ToString(), profile);
        while (true)
        {
            var url = $"{NewIssueUrl}?title={Uri.EscapeDataString(title)}&body={Uri.EscapeDataString(Body(details, culture))}";
            if (url.Length <= maxLength || details.Length == 0) return url;
            // Keep the top of the stack trace: that is where the error happened.
            details = details.Length > 200 ? details[..(details.Length * 3 / 4)] + "\n..." : "";
        }
    }

    private static string Body(string details, CultureInfo culture)
    {
        var sb = new StringBuilder();
        sb.AppendLine(CultureInfo.InvariantCulture, $"**{Loc.Get("IssueWhatHappened", culture)}**");
        sb.AppendLine();
        // GitHub hides HTML comments in the rendered issue; it only guides the person writing it.
        sb.AppendLine(CultureInfo.InvariantCulture, $"<!-- {Loc.Get("IssueHint", culture)} -->");
        sb.AppendLine();
        sb.AppendLine(CultureInfo.InvariantCulture, $"**{Loc.Get("IssueSystem", culture)}**");
        foreach (var (name, value) in SystemInfo.Items())
            sb.AppendLine(CultureInfo.InvariantCulture, $"- {name}: {value}");
        if (details.Length > 0)
        {
            sb.AppendLine();
            sb.AppendLine(CultureInfo.InvariantCulture, $"**{Loc.Get("IssueError", culture)}**");
            sb.AppendLine("```");
            sb.AppendLine(details);
            sb.AppendLine("```");
        }
        sb.AppendLine();
        sb.AppendLine(CultureInfo.InvariantCulture, $"_{Loc.Get("IssueFooter", culture)}_");
        return sb.ToString();
    }

    /// <summary>The last lines of the newest log file; empty when there is none.</summary>
    public static IReadOnlyList<string> ReadLogTail(string? logsDirectory, int lines = LogTailLines)
    {
        if (logsDirectory is null || !Directory.Exists(logsDirectory)) return [];
        try
        {
            var newest = new DirectoryInfo(logsDirectory).EnumerateFiles(AppLog.FilePrefix + "*.log")
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .FirstOrDefault();
            if (newest is null) return [];

            // The logger keeps the file open for writing.
            using var stream = new FileStream(newest.FullName, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            var tail = new Queue<string>(lines);
            while (reader.ReadLine() is { } line)
            {
                if (tail.Count == lines) tail.Dequeue();
                tail.Enqueue(line);
            }
            return tail.ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>Replaces the user's profile folder (which contains their user name) with a placeholder.</summary>
    public static string Redact(string text, string? userProfile)
    {
        text = PrivateNames.Hide(text);
        if (string.IsNullOrEmpty(userProfile) || userProfile.Length < 4) return text;
        var trimmed = userProfile.TrimEnd('\\', '/');
        text = text.Replace(trimmed, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
        // The same path written with the other kind of slash (e.g. in a URI or a .NET message).
        var other = trimmed.Contains('\\') ? trimmed.Replace('\\', '/') : trimmed.Replace('/', '\\');
        return text.Replace(other, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
    }

    private static string DefaultUserProfile() =>
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    private static string FirstLine(string text)
    {
        var i = text.IndexOfAny(['\r', '\n']);
        return i < 0 ? text : text[..i];
    }
}
