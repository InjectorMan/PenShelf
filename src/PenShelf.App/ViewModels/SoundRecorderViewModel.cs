using System.Diagnostics;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PenShelf.App.Localization;
using PenShelf.App.Services;
using PenShelf.Core;

namespace PenShelf.App.ViewModels;

/// <summary>
/// Panel where a new sound begins: records it with the microphone, or lets the user choose a file instead. The
/// microphone is on only between the two clicks on the button.
/// </summary>
public sealed partial class SoundRecorderViewModel : ObservableObject, IRecordingPanel, ILocalizedPanel
{
    /// <summary>Longer recordings are most likely forgotten ones; a fairy tale read aloud should fit in.</summary>
    public static readonly TimeSpan Longest = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan Shortest = TimeSpan.FromSeconds(0.4);
    /// <summary>
    /// The microphone gives something every 50 ms. This long without anything means that it was unplugged or that the disk is
    /// full; one that has just been turned on may need a while.
    /// </summary>
    private static readonly TimeSpan Standstill = TimeSpan.FromSeconds(3);
    /// <summary>-60 dB: less than any working microphone hears in a quiet room.</summary>
    private const double Nothing = 0.001;

    private readonly SoundsViewModel _owner;
    private readonly ISoundRecorder _microphone;
    private readonly int? _sticker;
    private readonly DispatcherTimer _timer;
    private readonly CancellationTokenSource _closed = new();
    private IRecording? _recording;
    private bool _isPicking;
    private string _file = "";
    /// <summary>Length of the recording when it grew the last time.</summary>
    private (TimeSpan Length, long At) _last;

    /// <param name="behind">An earlier recording that comes back when there is no better one.</param>
    public SoundRecorderViewModel(SoundsViewModel owner, ISoundRecorder microphone, int? sticker, SoundEditorViewModel? behind = null)
    {
        Behind = behind;
        _owner = owner;
        _microphone = microphone;
        _sticker = sticker;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
        _timer.Tick += (_, _) => Refresh();
    }

    public string Heading => _sticker is { } n ? SoundItemViewModel.LabelOf(n) : Loc.Get("SoundNew");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Hint), nameof(ButtonName))]
    [NotifyCanExecuteChangedFor(nameof(PickCommand))]
    public partial bool IsRecording { get; private set; }

    partial void OnIsRecordingChanged(bool value) => _owner.IsMicrophoneOn = value;

    public bool HasUnsavedRecording => IsRecording;
    public ObservableObject? Behind { get; }

    [ObservableProperty]
    public partial string TimeText { get; private set; } = "0:00";

    /// <summary>How loud it is right now, 0 to 100.</summary>
    [ObservableProperty]
    public partial double Level { get; private set; }

    /// <summary>Key of the text that says what went wrong.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Problem), nameof(HasProblem))]
    private partial string? ProblemKey { get; set; }

    public string? Problem => ProblemKey is { } key ? Loc.Get(key) : null;
    public bool HasProblem => ProblemKey is not null;

    public void RefreshTexts() => OnPropertyChanged(string.Empty);

    /// <summary>The user has to allow the microphone in the system settings.</summary>
    [ObservableProperty]
    public partial bool IsDenied { get; private set; }

    public string Hint => Loc.Get(IsRecording ? "SoundRecording" : "SoundRecordHint");
    public string ButtonName => Loc.Get(IsRecording ? "SoundRecordStop" : "SoundRecord");

    /// <summary>Starts recording, and ends it with the next click.</summary>
    [RelayCommand]
    private async Task ToggleAsync()
    {
        if (IsRecording)
        {
            Finish();
            return;
        }
        ProblemKey = null;
        IsDenied = false;
        try
        {
            if (!await _microphone.RequestAccessAsync(_closed.Token))
            {
                IsDenied = true;
                ProblemKey = OperatingSystem.IsWindows() ? "SoundNotAllowedWindows" : "SoundNotAllowed";
                return;
            }
            _closed.Token.ThrowIfCancellationRequested();
            _file = _owner.WorkFile(".wav");
            _recording = _microphone.Start(_file);
        }
        catch (OperationCanceledException)
        {
            return; // the panel was closed while the system was asking
        }
        catch (Exception ex) when (ex is SoundException or IOException or UnauthorizedAccessException)
        {
            ProblemKey = "SoundNoMicrophone";
            return;
        }
        IsRecording = true;
        _last = (TimeSpan.Zero, Stopwatch.GetTimestamp());
        Refresh();
        _timer.Start();
    }

    private void Refresh()
    {
        if (_recording is not { } recording) return;
        var length = recording.Length;
        TimeText = $"{(int)length.TotalMinutes}:{length.Seconds:00}";
        // -50 dB to 0 dB; the ear does not hear in a straight line either.
        Level = Math.Clamp(100 + 40 * Math.Log10(Math.Max(recording.Level, 1e-6)), 0, 100);
        if (length > _last.Length) _last = (length, Stopwatch.GetTimestamp());
        if (length >= Longest) Finish("SoundTooLong");
        else if (Stopwatch.GetElapsedTime(_last.At) > Standstill) Finish("SoundInterrupted", "SoundNoMicrophone");
    }

    /// <param name="warningKey">The recording has ended by itself, although the user may still be talking.</param>
    /// <param name="problemKey">What to say when there is nothing in it.</param>
    private void Finish(string? warningKey = null, string? problemKey = null)
    {
        if (StopRecording() is not { } recording) return;
        if (recording.Length < Shortest || recording.Peak < Nothing)
        {
            ProblemKey = problemKey ?? (recording.Length < Shortest ? "SoundTooShort"
                : OperatingSystem.IsWindows() ? "SoundNotHeardWindows" : "SoundNotHeard");
            FileHashing.TryDelete(_file);
            return;
        }
        _owner.UseRecording(_file, _sticker, warningKey);
    }

    private IRecording? StopRecording()
    {
        var recording = _recording;
        _recording = null;
        _timer.Stop();
        recording?.Stop();
        IsRecording = false;
        Level = 0;
        TimeText = "0:00";
        return recording;
    }

    /// <summary>The button stays enabled while the files are shown, so that it keeps the focus.</summary>
    [RelayCommand(CanExecute = nameof(CanPick), AllowConcurrentExecutions = true)]
    private async Task PickAsync()
    {
        if (_isPicking) return;
        _isPicking = true;
        try
        {
            await _owner.PickAsync(_sticker);
        }
        finally
        {
            _isPicking = false;
        }
    }

    private bool CanPick() => !IsRecording && OffersFile;

    /// <summary>"Record again" is about a recording; that one would have to make way for the file.</summary>
    public bool OffersFile => Behind is null;

    [RelayCommand]
    private void OpenSettings() => _microphone.OpenSettings();

    [RelayCommand]
    private Task CancelAsync() => _owner.LeavePanelAsync();

    /// <summary>The panel is gone, whichever way; an unfinished recording is thrown away.</summary>
    internal void Abandon()
    {
        _closed.Cancel();
        if (StopRecording() is not null) FileHashing.TryDelete(_file);
    }
}
