using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PenShelf.Core;
using Serilog;
using Serilog.Events;
using Serilog.Extensions.Logging;
using Serilog.Formatting.Display;

namespace PenShelf.App.Diagnostics;

/// <summary>
/// The application log: daily files in <see cref="AppPaths.LogsDirectory"/>, kept for a week. Nothing is sent
/// anywhere; the user attaches the log to a problem report when they choose to.
/// </summary>
public static class AppLog
{
    public const string FilePrefix = "penshelf-";
    public const string OutputTemplate =
        "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}";
    private const long MaxFileBytes = 5 * 1024 * 1024;

    /// <summary>Loggers for the app and the core; a null factory until <see cref="Start"/> runs (previewer, tests).</summary>
    public static ILoggerFactory Factory { get; private set; } = NullLoggerFactory.Instance;

    /// <summary>The folder with the logs, or null when logging is not running.</summary>
    public static string? Directory { get; private set; }

    /// <summary>"--verbose" also writes debug messages (e.g. every failed cover download).</summary>
    public static void Start(AppPaths paths, string[] args)
    {
        var dir = paths.LogsDirectory;
        try
        {
            System.IO.Directory.CreateDirectory(dir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return; // the app works without a log
        }

        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Is(args.Contains("--verbose") ? LogEventLevel.Debug : LogEventLevel.Information)
            .MinimumLevel.Override("System.Net.Http", LogEventLevel.Warning)
            .WriteTo.File(
                new PrivateNames.Formatter(new MessageTemplateTextFormatter(OutputTemplate), ProblemReport.UserProfile),
                Path.Combine(dir, FilePrefix + ".log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 7,
                fileSizeLimitBytes: MaxFileBytes,
                rollOnFileSizeLimit: true,
                // A second running instance must not fail on the locked file.
                shared: true)
            .CreateLogger();

        Directory = dir;
        Factory = new SerilogLoggerFactory(Log.Logger);
        Factory.CreateLogger("PenShelf").LogInformation("Started. {System}", SystemInfo.OneLine());
    }

    public static Microsoft.Extensions.Logging.ILogger For(string category) => Factory.CreateLogger(category);

    /// <summary>Writes out everything buffered; call before the process ends.</summary>
    public static void Stop() => Log.CloseAndFlush();
}
