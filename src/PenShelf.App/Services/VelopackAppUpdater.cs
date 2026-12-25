using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Velopack;
using Velopack.Sources;

namespace PenShelf.App.Services;

/// <summary>Updates the installed app from the published (not draft, not pre-release) GitHub releases.</summary>
public sealed class VelopackAppUpdater(ILogger log) : IAppUpdater
{
    /// <summary>Replaces GitHub with another address or a local folder with packages, to try an update before publishing it.</summary>
    public const string SourceVariable = "PENSHELF_UPDATE_URL";

    public bool IsSupported => OperatingSystem.IsWindows();

    private UpdateManager? _manager;
    private UpdateInfo? _update;

    public async Task<string?> CheckAsync(CancellationToken ct)
    {
        _manager ??= Environment.GetEnvironmentVariable(SourceVariable) is { Length: > 0 } source
            ? new UpdateManager(source)
            : new UpdateManager(new GithubSource(AppLinks.Project, accessToken: null, prerelease: false));
        if (!_manager.IsInstalled)
        {
            log.LogInformation("Not installed by the installer; updates are off");
            return null;
        }
        _update = await _manager.CheckForUpdatesAsync().WaitAsync(ct).ConfigureAwait(false);
        var version = _update?.TargetFullRelease.Version.ToString();
        log.LogInformation("Newer version: {Version}", version ?? "none");
        return version;
    }

    public bool IsInstalled => _manager?.IsInstalled == true;

    public Task DownloadAsync(IProgress<int> progress, CancellationToken ct)
    {
        if (_manager is null || _update is null) throw new InvalidOperationException("No update was found.");
        return _manager.DownloadUpdatesAsync(_update, progress.Report, ct);
    }

    public bool IsOtherInstanceRunning
    {
        get
        {
            using var current = Process.GetCurrentProcess();
            var all = Process.GetProcessesByName(current.ProcessName);
            foreach (var process in all) process.Dispose();
            return all.Length > 1;
        }
    }

    public void InstallAfterExit()
    {
        if (_manager is null || _update is null) throw new InvalidOperationException("No update was downloaded.");
        // Waits up to 60 s for this process to end; AppHost.Shutdown takes at most 30 s.
        _manager.WaitExitThenApplyUpdates(_update.TargetFullRelease, silent: false, restart: true);
    }
}
