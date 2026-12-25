using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PenShelf.App.Localization;

namespace PenShelf.App.ViewModels;

/// <summary>Panel of one sound on the pen: its name, and playing, replacing and deleting it.</summary>
public sealed partial class SoundDetailViewModel(SoundItemViewModel item, SoundsViewModel owner, Action close) : ObservableObject
{
    public SoundItemViewModel Item { get; } = item;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial string Title { get; set; } = item.GivenTitle ?? "";

    /// <summary>Saves the name; for a recording that means writing to the pen.</summary>
    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        await owner.RenameAsync(Item, Title.Trim());
        close();
    }

    private bool CanSave() => Title.Trim() != (Item.GivenTitle ?? "") && !Item.IsBusy;

    public bool CanReplace => Item.Number is not null;

    [RelayCommand]
    private Task ReplaceAsync() => owner.NewAsync(Item.Number);

    [RelayCommand]
    private async Task DeleteAsync()
    {
        if (await owner.DeleteAsync(Item)) close();
    }

    [RelayCommand]
    private void Close() => close();
}

/// <summary>Where a new sound can go.</summary>
/// <param name="Number">Number of the sticker; null for a song.</param>
/// <param name="Replaced">Name of the sound that is there now.</param>
public sealed record SoundTarget(int? Number, string Text, string? Replaced = null)
{
    public override string ToString() => Text;
}

/// <summary>Panel for a new sound: gets the file ready, and lets the user name it, listen to it and choose its place.</summary>
public sealed partial class SoundEditorViewModel : ObservableObject, IRecordingPanel
{
    private readonly SoundsViewModel _owner;
    private readonly CancellationTokenSource _canceled = new();

    public SoundEditorViewModel(SoundsViewModel owner, string source, IReadOnlyList<SoundTarget> targets,
        SoundTarget? target, int position, int count, bool isRecording = false, string? warning = null)
    {
        _owner = owner;
        Source = source;
        Targets = targets;
        Target = target;
        Heading = count > 1 ? Loc.Format("SoundNewOfMany", position, count) : Loc.Get("SoundNew");
        IsRecording = isRecording;
        Warning = warning;
        Title = isRecording ? "" : Path.GetFileNameWithoutExtension(source);
        _owner.Player.PropertyChanged += OnPlayerChanged;
    }

    private void OnPlayerChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) =>
        OnPropertyChanged(nameof(PlayText));

    /// <summary>The file the user chose.</summary>
    public string Source { get; }
    /// <summary>Recorded here, so the source is a temporary file without a name.</summary>
    public bool IsRecording { get; }
    public bool HasUnsavedRecording => IsRecording;
    /// <summary>Something went wrong with the recording, but it may still be of use.</summary>
    public string? Warning { get; }
    public bool HasWarning => Warning is not null;
    public bool IsMp3 => Path.GetExtension(Source).Equals(".mp3", StringComparison.OrdinalIgnoreCase);

    public string Heading { get; }
    internal CancellationToken Canceled => _canceled.Token;

    [ObservableProperty]
    public partial IReadOnlyList<SoundTarget> Targets { get; private set; }

    /// <summary>The pen, or what is on it, has changed. The chosen place stays, unless something is happening to it.</summary>
    internal void Refresh(IReadOnlyList<SoundTarget> targets)
    {
        if (!targets.SequenceEqual(Targets))
        {
            var chosen = Target;
            Targets = targets; // the picker forgets the choice with that
            Target = chosen is null ? null : targets.FirstOrDefault(t => t.Number == chosen.Number);
        }
        OnPropertyChanged(nameof(Problem));
        OnPropertyChanged(nameof(HasProblem));
        UploadCommand.NotifyCanExecuteChanged();
    }

    [ObservableProperty]
    public partial string Title { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Notice), nameof(HasNotice), nameof(Problem), nameof(HasProblem), nameof(Info), nameof(PlayText))]
    [NotifyCanExecuteChangedFor(nameof(UploadCommand))]
    public partial SoundTarget? Target { get; set; }

    partial void OnTargetChanged(SoundTarget? value) => TargetError = null;

    /// <summary>The sound as it will be on a sticker; null until it is ready.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPreparing), nameof(Info))]
    [NotifyCanExecuteChangedFor(nameof(UploadCommand), nameof(PlayCommand))]
    public partial PreparedSound? Prepared { get; internal set; }

    /// <summary>The file cannot be read or converted.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPreparing), nameof(Problem), nameof(HasProblem), nameof(Info))]
    [NotifyCanExecuteChangedFor(nameof(UploadCommand))]
    public partial string? Error { get; internal set; }

    /// <summary>The file for the chosen place could not be made; another place may still do.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Problem), nameof(HasProblem))]
    [NotifyCanExecuteChangedFor(nameof(UploadCommand))]
    public partial string? TargetError { get; internal set; }

    /// <summary>The file for the pen is being made.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPreparing), nameof(Info))]
    [NotifyCanExecuteChangedFor(nameof(UploadCommand))]
    public partial bool IsFinishing { get; internal set; }

    public bool IsPreparing => (Prepared is null || IsFinishing) && Error is null;

    /// <summary>Length and what was done with the loudness. An MP3 file goes to the pen as it is.</summary>
    public string Info
    {
        get
        {
            if (Error is not null) return "";
            if (Prepared is not { } sound || IsFinishing) return Loc.Get("SoundPreparing");
            var length = SoundItemViewModel.Format(sound.Duration);
            var change = (int)Math.Round(sound.Gain);
            if (change == 0 || Target?.Number is null && IsMp3) return length;
            return $"{length} · {Loc.Format(change > 0 ? "SoundLouder" : "SoundQuieter", Math.Abs(change))}";
        }
    }

    public string? Notice => Target?.Replaced is { } replaced
        ? Loc.Format("SoundReplaces", SoundItemViewModel.LabelOf(Target.Number!.Value), replaced) : null;
    public bool HasNotice => Notice is not null;

    public string? Problem => Error ?? TargetError
        ?? (IsRecording ? null : _owner.MediaProblem) // a recording needs nothing from the system
        ?? (Target is { Number: null } && !IsMp3 && !_owner.CanMakeMp3 ? Loc.Get("SoundNoEncoder") : null)
        ?? (_owner.HasPen ? null : Loc.Get("SoundWaitsForPen"));
    public bool HasProblem => Problem is not null;

    /// <summary>What the pen is going to play. An MP3 among the songs is not made louder.</summary>
    private string? Preview => Prepared is null ? null : Target is { Number: null } && IsMp3 ? Source : Prepared.File;

    public string PlayText => Loc.Get(Preview is { } file && _owner.Player.Playing == file ? "SoundStop" : "SoundPlay");

    [RelayCommand(CanExecute = nameof(CanPlay), AllowConcurrentExecutions = true)]
    private Task PlayAsync() => _owner.Player.ToggleAsync(Preview!);

    private bool CanPlay() => Prepared is not null;

    [RelayCommand(CanExecute = nameof(CanUpload))]
    private Task UploadAsync() => _owner.UploadAsync(this);

    private bool CanUpload() => Prepared is not null && !IsFinishing && Target is not null && !HasProblem;

    [RelayCommand]
    private Task CancelAsync() => _owner.LeavePanelAsync();

    [RelayCommand]
    private Task RecordAgainAsync() => _owner.NewAsync(Target?.Number);

    /// <summary>The panel is gone, whichever way: stops the work on the file.</summary>
    internal void Abandon()
    {
        _canceled.Cancel();
        _owner.Player.PropertyChanged -= OnPlayerChanged;
    }
}

/// <summary>A sound converted for a sticker, in a file of the app.</summary>
/// <param name="Gain">Change of the loudness in decibels.</param>
public sealed record PreparedSound(string File, TimeSpan Duration, double Gain);
