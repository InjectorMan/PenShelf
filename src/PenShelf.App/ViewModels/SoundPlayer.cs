using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using PenShelf.App.Services;
using PenShelf.Core;
using PenShelf.Core.Sounds;

namespace PenShelf.App.ViewModels;

/// <summary>Plays one sound at a time on this computer. Used on the UI thread only.</summary>
public sealed partial class SoundPlayer(ISoundTools tools, string workDirectory, ILogger log) : ObservableObject, IDisposable
{
    private CancellationTokenSource? _stop;
    private Task _running = Task.CompletedTask;
    /// <summary>Counts the clicks, so that only the last one of several quick ones starts a sound.</summary>
    private int _turn;

    /// <summary>File that is being played; null when it is quiet.</summary>
    [ObservableProperty]
    public partial string? Playing { get; private set; }

    /// <summary>Plays the file, or stops it when it is the one playing.</summary>
    public async Task ToggleAsync(string file)
    {
        var again = Playing == file;
        var stopping = StopAsync();
        var turn = _turn;
        await stopping;
        if (again || turn != _turn) return;
        var stop = _stop = new CancellationTokenSource();
        Playing = file;
        await (_running = RunAsync(file, stop));
    }

    /// <summary>Completes when nothing holds the file any more, so the pen can be ejected.</summary>
    public Task StopAsync()
    {
        _turn++;
        _stop?.Cancel();
        _stop = null;
        Playing = null;
        return _running;
    }

    /// <summary>The app is closing: only silence it, because the UI thread waits and nothing else would get done.</summary>
    public void Dispose() => _stop?.Cancel();

    private async Task RunAsync(string file, CancellationTokenSource stop)
    {
        string? decoded = null;
        try
        {
            if (await Task.Run(() => WavFile.IsPenRecording(file)))
            {
                Directory.CreateDirectory(workDirectory);
                decoded = Path.Combine(workDirectory, $"play-{Guid.NewGuid():N}.wav");
                await Task.Run(() => WavFile.DecodeAdpcm(file, decoded));
            }
            stop.Token.ThrowIfCancellationRequested();
            await tools.PlayAsync(decoded ?? file, stop.Token);
        }
        catch (OperationCanceledException)
        {
            // Stopped by the user, by another sound or because the pen is needed.
        }
        catch (Exception ex) when (ex is SoundException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            log.LogWarning(ex, "A sound could not be played");
        }
        finally
        {
            if (decoded is not null) FileHashing.TryDelete(decoded);
            if (_stop == stop)
            {
                _stop = null;
                Playing = null;
            }
        }
    }
}
