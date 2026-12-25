namespace PenShelf.App.Services;

/// <summary>Finds and installs new versions of the app itself (not of the books).</summary>
public interface IAppUpdater
{
    /// <summary>False on a system for which no installer is published, so there is nothing to look for.</summary>
    bool IsSupported { get; }

    /// <summary>The newer published version, e.g. "1.2.0", or null when there is none or the app cannot update itself.</summary>
    Task<string?> CheckAsync(CancellationToken ct);

    /// <summary>
    /// False when the app cannot update itself because it was not installed by the installer, e.g. it runs from
    /// source. Known once <see cref="CheckAsync"/> has finished.
    /// </summary>
    bool IsInstalled { get; }

    /// <summary>Downloads the version found by <see cref="CheckAsync"/>; a finished download is not repeated.</summary>
    /// <param name="progress">Gets 0 to 100.</param>
    Task DownloadAsync(IProgress<int> progress, CancellationToken ct);

    /// <summary>
    /// True when the app runs more than once. Installing closes every running copy by force, and another one may be
    /// writing to the pen.
    /// </summary>
    bool IsOtherInstanceRunning { get; }

    /// <summary>Installs the downloaded version once this process has ended, and starts it. The caller then exits.</summary>
    void InstallAfterExit();
}

/// <summary>For tests and hosts without updates: never finds anything.</summary>
public sealed class NoAppUpdater : IAppUpdater
{
    public bool IsSupported => false;
    public Task<string?> CheckAsync(CancellationToken ct) => Task.FromResult<string?>(null);
    public bool IsInstalled => false;
    public Task DownloadAsync(IProgress<int> progress, CancellationToken ct) => throw new InvalidOperationException("No update was found.");
    public bool IsOtherInstanceRunning => false;
    public void InstallAfterExit() => throw new InvalidOperationException("No update was downloaded.");
}
