using System.Diagnostics;

namespace PenShelf.Tests;

/// <summary>
/// Plugs and unplugs folders that stand for pens, also in the middle of a write. Mostly it is enough to rename such a folder. Windows
/// does not rename one with an open file in it, so there the pen is only a link (a junction) to a folder that stays where it is.
/// </summary>
internal static class Cable
{
    /// <param name="home">The folder with the files of the pen while it is not connected.</param>
    /// <param name="place">Where the app sees it.</param>
    public static void PlugIn(string home, string place)
    {
        if (!OperatingSystem.IsWindows())
        {
            Directory.Move(home, place);
            return;
        }
        using var link = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{place}\" \"{home}\"")
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
        })!;
        var problem = link.StandardError.ReadToEnd();
        link.WaitForExit();
        if (link.ExitCode != 0) throw new IOException($"'{place}' could not be made: {problem}");
    }

    public static void Unplug(string place, string home)
    {
        if (OperatingSystem.IsWindows()) Directory.Delete(place); // only the link; a folder with files would refuse that
        else Directory.Move(place, home);
    }
}
