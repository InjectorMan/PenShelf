using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;

namespace PenShelf.App.Services;

/// <summary>
/// Avalonia ends with an error when it starts on a Mac whose display sleeps, e.g. when the system opens the app again
/// after a restart at night. The app would then say that it quit unexpectedly the last time.
/// </summary>
[SupportedOSPlatform("macos")]
public static class MacDisplay
{
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(500);

    /// <summary>Returns once there is a display to show a window on; most often at once.</summary>
    public static void WaitUntilOn(ILogger log)
    {
        if (IsOn()) return;
        log.LogInformation("All displays sleep; waiting for one to wake up");
        while (!IsOn()) Thread.Sleep(Interval);
        log.LogInformation("A display is on");
    }

    /// <summary>True also when the system cannot tell: waiting for ever would be worse.</summary>
    public static bool IsOn() => CGGetActiveDisplayList(0, 0, out var count) != 0 || count > 0;

    /// <summary>Displays that can be drawn on, i.e. neither asleep nor disconnected.</summary>
    [DllImport("/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics")]
    private static extern int CGGetActiveDisplayList(uint most, nint displays, out uint count);
}
