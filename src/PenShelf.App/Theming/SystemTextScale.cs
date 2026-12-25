using Microsoft.Win32;

namespace PenShelf.App.Theming;

/// <summary>
/// The "Text size" accessibility setting of Windows (100–225 %). Avalonia does not apply it, so the app starts
/// at the matching zoom level instead, until the user picks another one (MainWindowViewModel.Zoom).
/// </summary>
public static class SystemTextScale
{
    /// <summary>The system text scale, 1.0 when unknown or on other systems.</summary>
    public static double Read()
    {
        if (!OperatingSystem.IsWindows())
            return 1.0;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Accessibility");
            return key?.GetValue("TextScaleFactor") is int percent and >= 100 and <= 225 ? percent / 100.0 : 1.0;
        }
        catch (Exception e) when (e is System.Security.SecurityException or IOException or UnauthorizedAccessException)
        {
            return 1.0;
        }
    }
}
