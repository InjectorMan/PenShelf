using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using PenShelf.App.Localization;

namespace PenShelf.App.Diagnostics;

/// <summary>What a problem report needs to know about the installation; no personal data.</summary>
public static class SystemInfo
{
    public static string AppVersion { get; } =
        typeof(SystemInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(SystemInfo).Assembly.GetName().Version?.ToString()
        ?? "?";

    /// <summary>The version without the commit after "+", e.g. "1.2.0".</summary>
    public static string ReleaseVersion { get; } = AppVersion.Split('+')[0] is { Length: > 0 } v and not "?" ? v : "0.0.0";

    public static IReadOnlyList<(string Name, string Value)> Items() =>
    [
        ("PenShelf", AppVersion),
        ("OS", $"{RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})"),
        ("Runtime", RuntimeInformation.FrameworkDescription),
        ("UI", Loc.Culture.Name),
    ];

    public static string OneLine() => string.Join(", ", Items().Select(i => $"{i.Name} {i.Value}"));
}
