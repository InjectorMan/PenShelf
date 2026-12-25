using System.Globalization;
using Avalonia;
using PenShelf.App.Diagnostics;
using PenShelf.App.Localization;
using PenShelf.App.Services;
using PenShelf.Core;
using PenShelf.Core.Settings;
using Velopack;

namespace PenShelf.App;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        // Must stay first: the installer starts the app with its own arguments and expects it to handle them and exit.
        VelopackApp.Build().Run();
        if (OperatingSystem.IsWindows() && !SingleInstance.TryStart()) return;
        AppLog.Start(AppPaths.Default, args);
        var saved = new UserSettingsStore(AppPaths.Default, AppLog.For("Settings")).Load();
        // Read before SetLanguage changes it: on the first start the app follows the OS language if it has it, else English.
        Loc.SetLanguage(Loc.ResolveLanguage(args, saved.Language, CultureInfo.CurrentUICulture));
        CrashHandler.InstallProcessHandlers();
        try
        {
            if (OperatingSystem.IsMacOS()) MacDisplay.WaitUntilOn(AppLog.For("Display"));
            BuildAvaloniaApp()
                .AfterSetup(_ => AvaloniaLogSink.Install())
                .StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            AppLog.Stop();
        }
    }

    // Also used by the Avalonia previewer.
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();
}
