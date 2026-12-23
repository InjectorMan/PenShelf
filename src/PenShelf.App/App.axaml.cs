using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Microsoft.Extensions.Logging;
using PenShelf.App.Diagnostics;
using PenShelf.App.Theming;
using PenShelf.App.ViewModels;
using PenShelf.App.Views;

namespace PenShelf.App;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        PlaceholderContrast.Install();
    }

    public override void OnFrameworkInitializationCompleted()
    {
        ContrastTheme.Follow(this);

        // Headless UI tests have no desktop lifetime; they create their own AppHost and window.
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            CrashHandler.InstallUiHandler(desktop);
            var host = AppHost.Create(AppHostOptions.Production() with { Exit = () => desktop.Shutdown() },
                ()  => desktop.MainWindow);
            host.MainViewModel.Zoom = MainWindowViewModel.SnapZoom(SystemTextScale.Read());
            var window = new MainWindow { DataContext = host.MainViewModel };
            window.FitToScreen();
            desktop.MainWindow = window;
            if (OperatingSystem.IsWindows()) SingleInstance.Current?.OnNextStart(() => Dispatcher.UIThread.Post(window.Return));
            if (OperatingSystem.IsMacOS()) MacMenu.Install(this, window, host.MainViewModel);
            // Lets a running upload be cancelled and its partial file removed, but never keeps the process alive.
            desktop.Exit += (_, _) =>
            {
                // From now on a new start has to open a new window, although this process may need a while to end.
                if (OperatingSystem.IsWindows()) SingleInstance.Current?.Dispose();
                host.Shutdown(TimeSpan.FromSeconds(30));
            };
            window.Opened += (_, _) =>
            {
                if (CrashHandler.TakePendingReport() is { } report)
                    host.ShowProblemReport(ProblemReportKind.PreviousCrash, report);
            };
            _ = host.StartAsync().ContinueWith(
                t => AppLog.For("PenShelf").LogError(t.Exception, "Start-up failed"),
                CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        }

        base.OnFrameworkInitializationCompleted();
    }
}
