using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace PenShelf.Core.Pen;

/// <summary>
/// Polls mounted drives and reports when Albi pens are connected or disconnected. Every connection gets a number
/// (<see cref="PenDrive.Connection"/>), so that nobody mistakes another pen in the same place for the one that was there.
/// </summary>
public sealed class PenWatcher(IDriveProvider drives, TimeSpan interval, ILogger? logger = null) : IAsyncDisposable
{
    private readonly ILogger _log = logger ?? NullLogger.Instance;
    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _checkLock = new(1, 1);
    private Task? _loop;
    private long _lastConnection;
    /// <summary>Connections that have ended, with the number of the last pen that was there with it or before it.</summary>
    private readonly ConcurrentDictionary<long, long> _ended = new();

    /// <summary>A drive that is busy may not answer; it gets another chance after this time.</summary>
    public static TimeSpan BusyTime { get; set; } = TimeSpan.FromMilliseconds(500);

    /// <summary>Raised on a background thread whenever the set of connected pens changes.</summary>
    public event EventHandler<IReadOnlyList<PenDrive>>? PensChanged;

    public IReadOnlyList<PenDrive> Current { get; private set; } = [];

    // Run off the caller's (UI) synchronization context so that disposing from the UI thread cannot deadlock.
    public void Start() => _loop ??= Task.Run(() => RunAsync(_cts.Token));

    /// <summary>Checks the drives right away (e.g. after a read failed because the pen disappeared).</summary>
    public async Task CheckNowAsync()
    {
        await _checkLock.WaitAsync().ConfigureAwait(false);
        try
        {
            var found = await LookAsync().ConfigureAwait(false);
            if (found.Select(p => p.Key).SequenceEqual(Current.Select(p => p.Key))) return;
            _log.LogInformation("Pens changed: {Pens}",
                // The name of a renamed pen may be that of a child. The quotation marks tell where it ends, so that it can be hidden.
                found.Count == 0 ? "none" : string.Join(", ", found.Select(p => p.Label == PenDetector.PenLabel ? $"'{p.Root}'" : $"'{p.Root}' (renamed)")));
            Current = found;
            PensChanged?.Invoke(this, found);
        }
        finally
        {
            _checkLock.Release();
        }
    }

    private async Task<IReadOnlyList<PenDrive>> LookAsync()
    {
        // DriveInfo calls can block on slow or disappearing devices, so keep them off the caller's thread.
        var there = await Task.Run(drives.GetDrives).ConfigureAwait(false);
        if (Current.Any(p => there.Any(d => d.Root == p.Root && !d.IsReady)))
        {
            // Everything that waits for the pen would end with it.
            await Task.Delay(BusyTime).ConfigureAwait(false);
            there = await Task.Run(drives.GetDrives).ConfigureAwait(false);
        }
        var found = PenDetector.Detect(there)
            .Select(p => p with { Connection = Current.FirstOrDefault(c => c.Root == p.Root && c.TotalBytes == p.TotalBytes)?.Connection ?? 0 }).ToList();
        foreach (var gone in Current.Where(c => found.All(p => p.Connection != c.Connection))) _ended[gone.Connection] = _lastConnection;
        return found.Select(p => p.Connection > 0 ? p : p with { Connection = ++_lastConnection }).ToList();
    }

    /// <summary>
    /// The pen as it is connected now. One that was unplugged may have come back in another place: that is a pen of the same
    /// size connected since then. One that was there at the same time is another pen, however much it looks like it.
    /// </summary>
    /// <returns>Null when it is not connected.</returns>
    public PenDrive? Find(PenDrive pen)
    {
        var pens = Current;
        if (pens.FirstOrDefault(p => p.Connection == pen.Connection) is { } same) return same;
        if (!_ended.TryGetValue(pen.Connection, out var last)) return null;
        var since = pens.Where(p => p.Connection > last && p.TotalBytes == pen.TotalBytes).ToList();
        return since.Find(p => p.Root == pen.Root) ?? since.FirstOrDefault();
    }

    private async Task RunAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(interval);
        do
        {
            try
            {
                await CheckNowAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Transient device errors: try again on the next tick.
                _log.LogDebug(ex, "Drive check failed");
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                // Anything else (e.g. a failing PensChanged handler) must not stop the watching for good.
                _log.LogError(ex, "Drive check failed unexpectedly");
            }
        } while (await WaitAsync(timer, ct).ConfigureAwait(false));
    }

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken ct)
    {
        try
        {
            return await timer.WaitForNextTickAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync().ConfigureAwait(false);
        if (_loop is not null) await _loop.ConfigureAwait(false);
        _cts.Dispose();
        _checkLock.Dispose();
    }
}
