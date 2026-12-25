using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace PenShelf.App.Services;

/// <summary>Unmounts a pen so that it can be unplugged without losing data.</summary>
public interface IPenEjector
{
    /// <returns>False when the pen is still in use.</returns>
    Task<bool> EjectAsync(string root);
}

/// <summary>Ejects with the system's diskutil, the same as the eject button in Finder.</summary>
public sealed class MacPenEjector(ILogger log) : IPenEjector
{
    private const int Attempts = 3;

    public async Task<bool> EjectAsync(string root)
    {
        for (var attempt = 1; attempt <= Attempts; attempt++)
        {
            // Finder or Spotlight may hold the disk for a moment.
            if (attempt > 1) await Task.Delay(TimeSpan.FromSeconds(1));
            // It may be unmounted although the program complains, e.g. that it could not turn off the power as well.
            if (await RunAsync(root) || !Directory.Exists(root)) return true;
        }
        return false;
    }

    private async Task<bool> RunAsync(string root)
    {
        try
        {
            var start = new ProcessStartInfo("/usr/sbin/diskutil")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            start.ArgumentList.Add("eject");
            start.ArgumentList.Add(root);
            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            if (process.ExitCode == 0) return true;
            // It says why, but calls the pen by its name, and that may be the name of a child.
            var why = (await output + await error).Trim().Replace(Path.GetFileName(root.TrimEnd('/')), "(pen)");
            log.LogWarning("Ejecting '{Root}' failed: {Output}", root, why);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            log.LogWarning(ex, "Ejecting '{Root}' failed", root);
        }
        return false;
    }
}
