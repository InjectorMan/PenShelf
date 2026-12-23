using System.Reflection;

namespace PenShelf.App;

/// <summary>Web pages of the project.</summary>
public static class AppLinks
{
    public const string Author = "https://github.com/TomOndrej";
    public const string Project = Author + "/PenShelf";
    /// <summary>All releases with their changes; a build from source has no page of its own.</summary>
    public const string Releases = Project + "/releases";

    /// <summary>
    /// Where problems are reported. Somebody who gives out their own build sets their page with -p:IssuesUrl=..., so that
    /// the author of the project does not get reports about changes made by somebody else.
    /// </summary>
    public static string Issues { get; } = typeof(AppLinks).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(a => a.Key == "IssuesUrl")?.Value ?? Project + "/issues";

    /// <summary>The app says so in the About panel, next to the author of the project.</summary>
    public static bool IsModified => !Issues.StartsWith(Project + "/", StringComparison.OrdinalIgnoreCase);
}
