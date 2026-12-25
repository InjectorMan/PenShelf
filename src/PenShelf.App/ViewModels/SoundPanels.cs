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
public sealed record SoundTarget(int? Number, string? Replaced = null)
{
    public string Text => Number is not { } n ? Loc.Get("SoundTargetMusic")
        : Replaced is null ? Loc.Format("SoundTargetFree", SoundItemViewModel.LabelOf(n))
        : Loc.Format("SoundTargetUsed", SoundItemViewModel.LabelOf(n), Replaced);

    public override string ToString() => Text;
}

/// <summary>Panel for a new sound: gets the file ready, and lets the user name it, listen to it and choose its place.</summary>
public sealed partial class SoundEditorViewModel : ObservableObject, IRecordingPanel, ILocalizedPanel
{
    private readonly SoundsViewModel _owner;
    private readonly CancellationTokenSource _canceled = new();
    private readonly (int Position, int Count) _files;
    private readonly string? _warningKey;
    /// <summary>The list of the places is being replaced, so a change of the target is not a choice of the user.</summary>
    private bool _isRefreshing;
    /// <summary>The last place that was chosen. The pen may be away for a while, or something may be happening to the place.</summary>
    private SoundTarget? _wanted;

    /// <param name="isTargetChosen">See <see cref="IsTargetChosen"/>.</param>
    /// <param name="warningKey">Text about something that went wrong with the recording, which may still be of use.</param>
    public SoundEditorViewModel(SoundsViewModel owner, string source, IReadOnlyList<SoundTarget> targets,
        SoundTarget? target, bool isTargetChosen, int position, int count, bool isRecording = false, string? warningKey = null)
    {
        _owner = owner;
        Source = source;
        Targets = targets;
        Target = target;
        IsTargetChosen = isTargetChosen;
        _files = (position, count);
        IsRecording = isRecording;
        _warningKey = warningKey;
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

    /// <summary>The recording this one was made instead of. It is kept until it is clear that the new one is better.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(KeptNote), nameof(HasKeptNote))]
    public partial ObservableObject? Behind { get; internal set; }

    /// <summary>Something is wrong with the new recording: says that the one before it is still here.</summary>
    public string? KeptNote => Behind is not null && (HasWarning || IsUnreadable) ? Loc.Get("RecordingFirstKept") : null;
    public bool HasKeptNote => KeptNote is not null;

    public string? Warning => _warningKey is { } key ? Loc.Format(key, (int)SoundRecorderViewModel.Longest.TotalMinutes) : null;
    public bool HasWarning => _warningKey is not null;
    public bool IsMp3 => Path.GetExtension(Source).Equals(".mp3", StringComparison.OrdinalIgnoreCase);

    public string Heading => _files.Count > 1 ? Loc.Format("SoundNewOfMany", _files.Position, _files.Count) : Loc.Get("SoundNew");
    internal CancellationToken Canceled => _canceled.Token;

    public void RefreshTexts()
    {
        ShowTargets([.. Targets]); // another list, so that the picker says the places again
        OnPropertyChanged(string.Empty);
    }

    [ObservableProperty]
    public partial IReadOnlyList<SoundTarget> Targets { get; private set; }

    /// <summary>The user wants this place. Otherwise it is only the first free one, and may be another one later.</summary>
    internal bool IsTargetChosen { get; private set; }

    /// <summary>This one was made instead of another recording: it has the same name and goes to the same place, or still to none.</summary>
    internal void TakePlaceOf(SoundEditorViewModel first, IReadOnlyList<SoundTarget> targets)
    {
        Behind = first;
        Title = first.Title;
        _isRefreshing = true;
        (Targets, Target) = (first.Targets, first.Target);
        _isRefreshing = false;
        (IsTargetChosen, _wanted) = (first.IsTargetChosen, first._wanted);
        ShowTargets(targets);
    }

    /// <summary>
    /// The pen, or what is on it, has changed. The chosen place stays, unless something is happening to it. One that was only
    /// offered must be free: without the pen nobody knew that there is something on it.
    /// </summary>
    internal void Refresh(IReadOnlyList<SoundTarget> targets)
    {
        if (!targets.SequenceEqual(Targets)) ShowTargets(targets);
        OnPropertyChanged(nameof(Problem));
        OnPropertyChanged(nameof(HasProblem));
        UploadCommand.NotifyCanExecuteChanged();
    }

    private void ShowTargets(IReadOnlyList<SoundTarget> targets)
    {
        var target = Target;
        _isRefreshing = true;
        Targets = targets; // the picker forgets the choice with that
        Target = target is null ? null : targets.FirstOrDefault(t => t.Number == target.Number);
        // Only when there is the same sound as before, or still none.
        if (IsTargetChosen) Target ??= targets.FirstOrDefault(t => t == _wanted);
        if (!IsTargetChosen && Target is null or { Replaced: not null }) Target = _owner.FirstFree(targets);
        _isRefreshing = false;
    }

    [ObservableProperty]
    public partial string Title { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Notice), nameof(HasNotice), nameof(Problem), nameof(HasProblem), nameof(Info), nameof(PlayText))]
    [NotifyCanExecuteChangedFor(nameof(UploadCommand))]
    public partial SoundTarget? Target { get; set; }

    partial void OnTargetChanged(SoundTarget? value)
    {
        HasTargetError = false;
        if (_isRefreshing) return;
        IsTargetChosen = true;
        _wanted = value;
    }

    /// <summary>The sound as it will be on a sticker; null until it is ready.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPreparing), nameof(Info))]
    [NotifyCanExecuteChangedFor(nameof(UploadCommand), nameof(PlayCommand))]
    public partial PreparedSound? Prepared { get; internal set; }

    /// <summary>The file cannot be read or converted.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPreparing), nameof(Problem), nameof(HasProblem), nameof(Info), nameof(CanPrepareAgain), nameof(KeptNote), nameof(HasKeptNote))]
    [NotifyCanExecuteChangedFor(nameof(UploadCommand))]
    public partial bool IsUnreadable { get; internal set; }

    /// <summary>The recording itself is fine, only something was in the way, most likely a full disk.</summary>
    public bool CanPrepareAgain => IsUnreadable && IsRecording;

    /// <summary>The file for the chosen place could not be made; another attempt or another place may still do.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Problem), nameof(HasProblem))]
    public partial bool HasTargetError { get; internal set; }

    /// <summary>The file for the pen is being made.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPreparing), nameof(Info))]
    [NotifyCanExecuteChangedFor(nameof(UploadCommand))]
    public partial bool IsFinishing { get; internal set; }

    /// <summary>The sound is on its way to the queue with the name and the place it has now.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEdit))]
    [NotifyCanExecuteChangedFor(nameof(UploadCommand))]
    public partial bool IsSending { get; internal set; }

    public bool CanEdit => !IsSending;

    public bool IsPreparing => (Prepared is null || IsFinishing) && !IsUnreadable;

    /// <summary>Length and what was done with the loudness. An MP3 file goes to the pen as it is.</summary>
    public string Info
    {
        get
        {
            if (IsUnreadable) return "";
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

    /// <summary>What has to change before the sound can be sent.</summary>
    private string? Obstacle => (CanPrepareAgain ? Loc.Get("RecordingNotPrepared") : null)
        ?? (IsRecording ? null : _owner.MediaProblem) // a recording needs nothing from the system
        ?? (IsUnreadable ? Loc.Get("SoundUnreadable") : null)
        ?? (Target is { Number: null } && !IsMp3 && !_owner.CanMakeMp3 ? _owner.MediaProblem ?? Loc.Get("SoundNoEncoder") : null)
        ?? (_owner.HasPen ? null : Loc.Get("SoundWaitsForPen"))
        ?? (Target is null ? Loc.Get("SoundNoTarget") : null);

    public string? Problem => Obstacle ?? (HasTargetError ? Loc.Get("SoundNotMade") : null);
    public bool HasProblem => Problem is not null;

    /// <summary>What the pen is going to play. An MP3 among the songs is not made louder.</summary>
    private string? Preview => Prepared is null ? null : Target is { Number: null } && IsMp3 ? Source : Prepared.File;

    public string PlayText => Loc.Get(Preview is { } file && _owner.Player.Playing == file ? "SoundStop" : "SoundPlay");

    [RelayCommand(CanExecute = nameof(CanPlay), AllowConcurrentExecutions = true)]
    private Task PlayAsync() => _owner.Player.ToggleAsync(Preview!);

    private bool CanPlay() => Prepared is not null;

    [RelayCommand(CanExecute = nameof(CanUpload))]
    private Task UploadAsync() => _owner.UploadAsync(this);

    private bool CanUpload() => Prepared is not null && !IsSending && Target is not null && Obstacle is null;

    [RelayCommand]
    private Task PrepareAgainAsync() => _owner.PrepareAgainAsync(this);

    [RelayCommand]
    private Task CancelAsync() => _owner.LeavePanelAsync();

    [RelayCommand]
    private Task RecordAgainAsync() => _owner.RecordAgainAsync(this);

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
