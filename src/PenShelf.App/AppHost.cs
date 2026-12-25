using Avalonia.Controls;
using Avalonia.Threading;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PenShelf.App.Diagnostics;
using PenShelf.App.Localization;
using PenShelf.App.Services;
using PenShelf.App.Theming;
using PenShelf.App.ViewModels;
using PenShelf.Core;
using PenShelf.Core.Backups;
using PenShelf.Core.Catalog;
using PenShelf.Core.Images;
using PenShelf.Core.Library;
using PenShelf.Core.Matching;
using PenShelf.Core.Pen;
using PenShelf.Core.Settings;
using PenShelf.Core.Sounds;
using PenShelf.Core.Transfers;

namespace PenShelf.App;

/// <summary>Everything the composition root depends on; tests replace the network, the disk and the drives.</summary>
public sealed record AppHostOptions(
    HttpMessageHandler? HttpHandler,
    AppPaths Paths,
    IDriveProvider Drives,
    IReadOnlyList<CatalogSource> Catalogs,
    TimeSpan PenPollInterval)
{
    public static AppHostOptions Production() => new(
        HttpHandler: null,
        AppPaths.Default,
        new SystemDriveProvider(),
        CatalogSource.Resolve(),
        TimeSpan.FromSeconds(2))
    {
        LoggerFactory = AppLog.Factory,
        Updater = new VelopackAppUpdater(AppLog.For("Updates")),
        Sounds = OperatingSystem.IsWindows() ? new WindowsSoundTools()
            : OperatingSystem.IsMacOS() ? new MacSoundTools() : null,
        Recorder = OperatingSystem.IsWindows() ? new WindowsSoundRecorder()
            : OperatingSystem.IsMacOS() ? new MacSoundRecorder() : null,
        Ejector = OperatingSystem.IsWindows() ? new WindowsPenEjector(AppLog.For("Eject"))
            : OperatingSystem.IsMacOS() ? new MacPenEjector(AppLog.For("Eject")) : null,
        TextScale = SystemTextScale.Read(),
    };

    /// <summary>Clock for the backup retention; tests move it forward.</summary>
    public TimeProvider Time { get; init; } = TimeProvider.System;

    /// <summary>Text size set in the system, 1 is 100 %.</summary>
    public double TextScale { get; init; } = 1;

    /// <summary>Writes to the pen; tests make it wait or fail.</summary>
    public IPenFileWriter Writer { get; init; } = new PenWriter();

    /// <summary>Opens book pages; null uses the system browser through the main window.</summary>
    public IUrlLauncher? UrlLauncher { get; init; }

    /// <summary>Clipboard and file manager; null uses those of the main window.</summary>
    public IDesktopShell? Shell { get; init; }

    /// <summary>Finds new versions of the app; none by default.</summary>
    public IAppUpdater Updater { get; init; } = new NoAppUpdater();

    /// <summary>Unmounts a pen; null hides the eject button (the system offers its own way).</summary>
    public IPenEjector? Ejector { get; init; }

    /// <summary>Converts and plays sounds; null hides the page with the user's own sounds.</summary>
    public ISoundTools? Sounds { get; init; }

    /// <summary>The microphone; without it new sounds come from files only.</summary>
    public ISoundRecorder? Recorder { get; init; }

    /// <summary>Closes the app, so that a downloaded new version can be installed.</summary>
    public Action Exit { get; init; } = () => { };

    /// <summary>Where the services write their log; nowhere by default.</summary>
    public ILoggerFactory LoggerFactory { get; init; } = NullLoggerFactory.Instance;
}

/// <summary>Composition root: builds the view models and the background services they share.</summary>
public sealed class AppHost : IAsyncDisposable
{
    private readonly HttpClient _http;
    private readonly BookStore _books;
    private readonly TransferQueue _transfers;
    private readonly ILogger _log;
    private readonly AppPaths _paths;
    private readonly OverlayHost _overlay;
    private readonly IUrlLauncher _launcher;
    private readonly IDesktopShell _shell;
    private readonly EventHandler _languageChanged;
    private int _disposed;

    private AppHost(AppHostOptions options, Func<TopLevel?> mainWindow)
    {
        _http = options.HttpHandler is { } handler ? new HttpClient(handler) : new HttpClient();
        _http.Timeout = TimeSpan.FromSeconds(30);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("PenShelf/" + SystemInfo.ReleaseVersion);

        _paths = options.Paths;
        var logs = options.LoggerFactory;
        _log = logs.CreateLogger<AppHost>();
        var covers = new CoverCache(_http, options.Paths, logger: logs.CreateLogger<CoverCache>());
        var launcher = _launcher = options.UrlLauncher ?? new AvaloniaUrlLauncher(mainWindow);
        _shell = options.Shell ?? new TopLevelShell(mainWindow);
        Backups = new BackupStore(options.Paths, options.Time, logger: logs.CreateLogger<BackupStore>());
        _books = new BookStore(_http, options.Paths, logger: logs.CreateLogger<BookStore>(), time: options.Time);
        _transfers = new TransferQueue(_books, options.Writer, Backups, logs.CreateLogger<TransferQueue>());

        var settings = new UserSettingsStore(options.Paths, logs.CreateLogger<UserSettingsStore>());

        // The catalog offers "Upload to pen", the pen panel decides; the proxy breaks the construction cycle.
        var uploadTarget = new UploadTargetProxy();
        Catalog = new CatalogViewModel(
            options.Catalogs
                .Select(c => new CatalogClient(_http, options.Paths, c, logs.CreateLogger<CatalogClient>())).ToList(),
            CatalogSource.FindOrDefault(options.Catalogs, settings.Load().Catalog),
            covers, launcher, uploadTarget);

        Watcher = new PenWatcher(options.Drives, options.PenPollInterval, logs.CreateLogger<PenWatcher>());
        var overlay = _overlay = new OverlayHost();
        Pen = new PenViewModel(Watcher, Catalog, covers, _transfers, Backups, overlay, options.Ejector,
            new FilePrefixReader(logs.CreateLogger<FilePrefixReader>()));
        uploadTarget.Inner = Pen;
        // The user is looking at the shown pen, so a question is about that one first.
        var failed = Failed = new FailedJobs(_transfers, pen => Watcher.Find(pen).OrderByDescending(Pen.IsShown).ToList());
        Pen.ContentRead += (pen, content) =>
        {
            _transfers.Pens.Remember(pen, content);
            _ = failed.LookForLostAsync(pen, content);
        };
        if (options.Sounds is { } tools)
            Sounds = new SoundsViewModel(Pen, _transfers, failed, overlay,
                new SoundNotes(options.Paths, logs.CreateLogger<SoundNotes>()), tools, options.Recorder, _shell,
                options.Paths.SoundsDirectory, logs.CreateLogger<SoundsViewModel>());

        var leaving = new LeavingViewModel(_transfers, failed, overlay);
        var update = new UpdateViewModel(options.Updater, _transfers, overlay, leaving, options.Exit,
            logs.CreateLogger<UpdateViewModel>());
        var language = new LanguageViewModel(settings);
        var transferBar = new TransferBarViewModel(_transfers, failed, overlay, Backups);
        Watcher.PensChanged += (_, pens) =>
        {
            _transfers.EndWithoutPen(pens);
            Dispatcher.UIThread.Post(() => transferBar.ShowPens(pens));
        };
        transferBar.ProgressChanged += transfers =>
        {
            Catalog.ShowProgress(Pen.ByBook(transfers));
            Pen.ShowProgress(transfers);
            Sounds?.ShowProgress(transfers);
        };
        var picker = Catalog.Picker = new CatalogPickerViewModel(Catalog, settings);
        MainViewModel = new MainWindowViewModel(Catalog, Pen, transferBar, overlay, language, picker, update, ShowAbout,
            leaving, Sounds, settings, options.TextScale);

        // The event is process-wide; the handler is removed on dispose so a closed host is not kept alive.
        _languageChanged = (_, _) => MainViewModel.RefreshTexts();
        Loc.LanguageChanged += _languageChanged;
    }

    public CatalogViewModel Catalog { get; }
    public PenViewModel Pen { get; }
    public SoundsViewModel? Sounds { get; }
    public PenWatcher Watcher { get; }
    public BackupStore Backups { get; }
    public FailedJobs Failed { get; }
    public MainWindowViewModel MainViewModel { get; }

    /// <param name="mainWindow">Resolved lazily: the window is usually created after the host.</param>
    public static AppHost Create(AppHostOptions options, Func<TopLevel?> mainWindow) => new(options, mainWindow);

    private void ShowAbout()
    {
        if (_overlay.IsOpen) return; // it could be a recording that is not saved yet
        _overlay.ShowPanel(new AboutViewModel(MainViewModel.Update, _paths.Root, _launcher, _shell,
            () => ShowProblemReport(ProblemReportKind.UserReport), _overlay.ClosePanel));
    }

    /// <summary>Shows the problem report as a panel over the main window; a fresh report unless one is given.</summary>
    public void ShowProblemReport(ProblemReportKind kind, string? report = null) =>
        _overlay.ShowPanel(new ProblemReportViewModel(kind, report ?? CrashHandler.BuildReport(null),
            ProblemReport.IssueUrl(null), AppLog.Directory, _launcher, _shell, _overlay.ClosePanel));

    /// <summary>Loads the catalog and starts watching for pens.</summary>
    public Task StartAsync()
    {
        // Retention cleanup off the UI thread; a damaged folder must not stop the app from starting.
        _ = Task.Run(() =>
        {
            CleanUp(Backups.Prune, "Backup");
            CleanUp(_books.Prune, "Download");
        });
        CatalogClient.MoveLegacyCache(_paths, _log);
        Watcher.Start();
        _ = MainViewModel.Update.CheckAsync();
        return Catalog.InitializeAsync();
    }

    private void CleanUp(Action prune, string what)
    {
        try
        {
            prune();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.LogWarning(ex, "{What} cleanup failed", what);
        }
    }

    /// <summary>
    /// Stops the host from the UI thread when the app exits, which must block until it is done.
    /// Returns false when the pen or something else did not answer for <paramref name="patience"/>; the process exits anyway.
    /// </summary>
    public bool Shutdown(TimeSpan patience)
    {
        // Waiting on DisposeAsync here would deadlock: the UI thread is blocked, and an await resuming
        // on its synchronization context never runs. Off that thread nothing needs it.
        var stopping = Task.Run(async () =>
        {
            if (!await _transfers.StopAsync(patience)) return false;
            var disposing = DisposeAsync().AsTask();
            if (await Task.WhenAny(disposing, Task.Delay(patience)) != disposing) return false;
            await disposing; // it may have failed
            return true;
        });
        try
        {
            if (stopping.GetAwaiter().GetResult())
            {
                _log.LogInformation("Stopped");
                return true;
            }
            _log.LogWarning("Stopping did not go on for {Patience}; exiting anyway", patience);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Stopping failed");
        }
        return false;
    }

    public async ValueTask DisposeAsync()
    {
        // Shutdown and a test's own cleanup may both dispose; the watcher's token cannot be cancelled twice.
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        Loc.LanguageChanged -= _languageChanged;
        MainViewModel.Update.Dispose();
        Sounds?.Player.Dispose();
        // Cancels a running upload; the writer removes its partial file from the pen.
        await _transfers.DisposeAsync().ConfigureAwait(false);
        await Watcher.DisposeAsync().ConfigureAwait(false);
        _http.Dispose();
    }
}
