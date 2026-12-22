using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PenShelf.App.Localization;
using PenShelf.Core;
using PenShelf.Core.Sounds;

namespace PenShelf.App.ViewModels;

/// <summary>A sticker, with a sound or free, or a song on the pen.</summary>
public sealed partial class SoundItemViewModel(SoundsViewModel owner, int? number) : ObservableObject
{
    private SoundNote? _note;

    /// <summary>Number of the sticker; null for a song.</summary>
    public int? Number { get; } = number;

    /// <summary>What is on the pen; null for a free sticker.</summary>
    public PenSound? Sound { get; private set; }

    /// <summary>Printed on the sticker: "REC306". Of a song its file.</summary>
    public string Label => Number is { } n ? LabelOf(n) : Sound?.Path ?? "";

    public static string LabelOf(int number) => $"REC{number:000}";

    public bool IsFree => Sound is null;
    public bool HasSound => Sound is not null;

    /// <summary>A name that waits to be written to the pen.</summary>
    private string? _newTitle;

    /// <summary>The name the user gave it, if any. A recording has it inside, a song in the notes on this computer.</summary>
    public string? GivenTitle => _newTitle is not null ? (_newTitle.Length > 0 ? _newTitle : null) : Sound?.Title ?? _note?.Title;

    /// <summary>Shows the name before it is on the pen; null when it got there, or did not.</summary>
    public void ExpectTitle(string? title)
    {
        if (_newTitle == title) return;
        _newTitle = title;
        RefreshTexts();
    }

    public string Title =>
        Sound is null ? Loc.Get("SoundFree")
        : GivenTitle ?? (Number is null ? Path.GetFileNameWithoutExtension(Sound.Path) : Loc.Get("SoundUnnamed"));

    /// <summary>What the transfers and the backups call it.</summary>
    public string FullTitle => TitleOf(Number, Title);

    public static string TitleOf(int? number, string title) => number is { } n ? $"{LabelOf(n)} · {title}" : title;

    public string LengthText => (Sound?.Duration ?? _note?.Duration) is { } length ? Format(length) : "";

    public string Details => Sound is null ? "" : string.Join(" · ",
        new[] { LengthText, SizeFormat.Rounded(Sound.Size, Loc.Culture), Number is null ? Sound.Path : "" }.Where(t => t.Length > 0));

    public static string Format(TimeSpan length)
    {
        var seconds = Math.Max(1, (int)Math.Round(length.TotalSeconds));
        return $"{seconds / 60}:{seconds % 60:00}";
    }

    /// <summary>A transfer for this place waits or runs: "Queued", "Uploading 40 %"; null otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy), nameof(AccessibleName), nameof(ShowsPlay))]
    [NotifyCanExecuteChangedFor(nameof(OpenCommand), nameof(PlayCommand), nameof(DeleteCommand))]
    public partial string? BusyText { get; set; }

    public bool IsBusy => BusyText is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlayName), nameof(PlayTip))]
    public partial bool IsPlaying { get; set; }

    public bool ShowsPlay => HasSound && !IsBusy;
    public string PlayTip => Loc.Get(IsPlaying ? "SoundStop" : owner.IsPenBusy ? "SoundsBusyHint" : "SoundPlay");
    public string PlayName => Loc.Format(IsPlaying ? "A11ySoundStop" : "A11ySoundPlay", FullTitle);
    public string DeleteName => Loc.Format("A11yDeleteBook", FullTitle);
    public string AccessibleName => AccessibleText.Join(Number is null ? "" : Label, Title, BusyText ?? LengthText);

    public void Apply(PenSound? sound, SoundNote? note)
    {
        if (Sound == sound && _note == note) return;
        Sound = sound;
        _note = note;
        RefreshTexts();
        RefreshActions();
    }

    public void RefreshTexts() => OnPropertyChanged(string.Empty);

    public void RefreshActions()
    {
        OnPropertyChanged(nameof(PlayTip));
        OpenCommand.NotifyCanExecuteChanged();
        PlayCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Shows the sound and what can be done with it; on a free sticker asks for a file to put there.</summary>
    [RelayCommand(CanExecute = nameof(CanOpen))]
    private Task OpenAsync() => owner.OpenAsync(this);

    private bool CanOpen() => !IsBusy && owner.HasPen;

    [RelayCommand(CanExecute = nameof(CanPlay), AllowConcurrentExecutions = true)]
    private Task PlayAsync() => owner.PlayAsync(this);

    private bool CanPlay() => ShowsPlay && owner.CanReadPen;

    [RelayCommand(CanExecute = nameof(CanDelete))]
    private Task DeleteAsync() => owner.DeleteAsync(this);

    private bool CanDelete() => ShowsPlay && owner.HasPen;
}
