using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using PenShelf.App.Localization;
using PenShelf.App.Services;
using PenShelf.Core;
using PenShelf.Core.Backups;
using PenShelf.Core.Pen;
using PenShelf.Core.Sounds;
using PenShelf.Core.Transfers;

namespace PenShelf.App.ViewModels;

/// <summary>
/// The user's own sounds on the pen: recordings for the stickers REC301 to REC408 and songs. New ones are made as loud
/// as the others, converted and sent through the same queue as the books, because the pen can only do one thing at a time.
/// </summary>
public sealed partial class SoundsViewModel : ObservableObject
{
    /// <summary>What the file picker offers; the system decides in the end whether it can read the file.</summary>
    public static IReadOnlyList<string> Extensions { get; } = OperatingSystem.IsWindows()
        ? [".m4a", ".mp3", ".wav", ".aac", ".wma", ".flac", ".mp4"]
        : [".m4a", ".mp3", ".wav", ".aac", ".aif", ".aiff", ".caf", ".flac", ".mp4", ".m4b"];

    private readonly PenViewModel _pen;
    private readonly TransferQueue _transfers;
    private readonly FailedJobs _failed;
    private readonly OverlayHost _overlay;
    private readonly SoundNotes _notes;
    private readonly ISoundTools _tools;
    private readonly ISoundRecorder? _microphone;
    private readonly IDesktopShell _shell;
    private readonly string _workDirectory;
    private readonly ILogger _log;
    private readonly List<SoundItemViewModel> _sheet;
    private SoundEditorViewModel? _editor;
    private SoundRecorderViewModel? _recorder;
    /// <summary>More files were given at once; each gets the panel in turn.</summary>
    private readonly Queue<string> _waitingFiles = new();
    private int _fileCount;

    public SoundsViewModel(PenViewModel pen, TransferQueue transfers, FailedJobs failed, OverlayHost overlay, SoundNotes notes,
        ISoundTools tools, ISoundRecorder? microphone, IDesktopShell shell, string workDirectory, ILogger log)
    {
        _pen = pen;
        _transfers = transfers;
        _failed = failed;
        _overlay = overlay;
        _notes = notes;
        _tools = tools;
        _microphone = microphone;
        _shell = shell;
        _workDirectory = workDirectory;
        _log = log;
        Player = new SoundPlayer(tools, workDirectory, log);
        _sheet = Enumerable.Range(PenSounds.FirstSticker, PenSounds.LastSticker - PenSounds.FirstSticker + 1)
            .Select(n => new SoundItemViewModel(this, n)).ToList();
        Stickers = _sheet;

        // What an earlier run left behind when it was closed in the middle of the work. Newer files may belong to another
        // PenShelf that is just recording: a Mac can be made to run two of them. And after a crash somebody may still want to
        // look for a recording there.
        if (Directory.Exists(workDirectory))
            foreach (var file in new DirectoryInfo(workDirectory).EnumerateFiles().Where(f => f.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-7)))
                FileHashing.TryDelete(file.FullName);

        _pen.ContentChanged += (_, _) => Reload();
        _pen.Changed += (_, _) => RefreshBusy();
        _pen.BeforeEject = Player.StopAsync;
        _pen.TitleOfSound = sound => Stickers.Concat(Music).FirstOrDefault(i => i.Sound == sound)?.FullTitle ?? sound.Path;
        _pen.NewNameOfSong = NewNameOf;
        _pen.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PenViewModel.IsMatching)) RefreshActions();
            if (e.PropertyName == nameof(PenViewModel.Message)) OnPropertyChanged(nameof(Message));
        };
        _transfers.JobChanged += (_, job) =>
        {
            if (job.State == TransferState.Queued) Dispatcher.UIThread.Post(StopPlayingFromPen);
            // Otherwise it is needed for another attempt.
            if (job.State == TransferState.Done) ForgetFile(job);
        };
        failed.GivenUp += ForgetFile;
        Player.PropertyChanged += (_, _) =>
        {
            foreach (var item in Stickers.Concat(Music)) item.IsPlaying = item.HasSound && Player.Playing == FileOf(item);
        };
        _overlay.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(OverlayHost.Panel)) return;
            if (_editor is not null && _overlay.Panel != _editor) LeaveEditor();
            if (_recorder is not null && _overlay.Panel != _recorder) LeaveRecorder();
        };
        Reload();
    }

    public SoundPlayer Player { get; }
    public bool CanMakeMp3 => _tools.CanEncodeMp3;

    /// <summary>What to do when this system cannot work with sounds at all; null when it can.</summary>
    internal string? MediaProblem => _tools.HasMedia ? null : Loc.Get("SoundNoMedia");

    [ObservableProperty]
    public partial IReadOnlyList<SoundItemViewModel> Stickers { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoMusic), nameof(ShowsSongs))]
    public partial IReadOnlyList<SoundItemViewModel> Music { get; private set; } = [];

    /// <summary>The item selected in the lists; target of the keys.</summary>
    [ObservableProperty]
    public partial SoundItemViewModel? Selected { get; set; }

    /// <summary>The songs are shown instead of the stickers.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsStickers), nameof(ShowsMusic), nameof(HasNoMusic), nameof(Hint),
        nameof(ShowsSheet), nameof(ShowsSongs))]
    public partial bool IsMusicTab { get; set; }

    // Two-way for the radio buttons: the one being unchecked must not change anything.
    public bool ShowsStickers
    {
        get => !IsMusicTab;
        set { if (value) IsMusicTab = false; }
    }

    public bool ShowsMusic
    {
        get => IsMusicTab;
        set { if (value) IsMusicTab = true; }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoMusic), nameof(HasMessage), nameof(ShowsSheet), nameof(ShowsSongs))]
    [NotifyCanExecuteChangedFor(nameof(AddCommand), nameof(AddFileCommand))]
    public partial bool HasPen { get; private set; }

    /// <summary>Everything that can be heard gets into the recording.</summary>
    [ObservableProperty]
    public partial bool IsMicrophoneOn { get; internal set; }

    /// <summary>Two reads at the same time make the pen stall, so playing waits for everything else.</summary>
    public bool CanReadPen => HasPen && !_pen.IsMatching && _transfers.Pending.Count == 0;

    public bool ShowsSheet => HasPen && !IsMusicTab;
    public bool ShowsSongs => HasPen && IsMusicTab && Music.Count > 0;
    public bool HasNoMusic => HasPen && IsMusicTab && Music.Count == 0;
    public bool HasMessage => !HasPen;
    public string Message => _pen.Message ?? Loc.Get("PenLoading");

    /// <summary>The pen writes or reads something else, so nothing can be played for the moment.</summary>
    public bool IsPenBusy => HasPen && _transfers.Pending.Count > 0;

    public string Hint => Loc.Get(IsPenBusy ? "SoundsBusyHint" : IsMusicTab ? "SoundsMusicHint" : "SoundsStickersHint");

    private int UsedStickers => Stickers.Count(s => s.HasSound);
    public string StickersTab => HasPen ? $"{Loc.Get("SoundsStickers")} {UsedStickers.ToString(Loc.Culture)}" : Loc.Get("SoundsStickers");
    public string MusicTab => HasPen ? $"{Loc.Get("SoundsMusic")} {Music.Count.ToString(Loc.Culture)}" : Loc.Get("SoundsMusic");

    /// <summary>Number of the sounds, for the sidebar; empty without any.</summary>
    public string CountText => UsedStickers + Music.Count is > 0 and var count ? count.ToString(Loc.Culture) : "";

    public string StatusText => HasPen
        ? Loc.Format("SoundsSummary", UsedStickers, Stickers.Count, Music.Count,
            SizeFormat.Auto(_pen.Sounds.Sum(s => s.Size), Loc.Culture))
        : "";

    [RelayCommand]
    private Task RefreshAsync() =>
        _pen.RefreshCommand.CanExecute(null) ? _pen.RefreshCommand.ExecuteAsync(null) : Task.CompletedTask;

    private string? FileOf(SoundItemViewModel item) =>
        _pen.SelectedPen is { } pen && item.Sound is { } sound ? Path.Combine(pen.Root, sound.Path) : null;

    private void Reload()
    {
        HasPen = _pen.HasContent;
        var sounds = _pen.Sounds;
        var stickers = sounds.Where(s => s.Sticker is not null).GroupBy(s => s.Sticker!.Value)
            .ToDictionary(g => g.Key, g => g.First());

        // Stickers of another set are shown only when the pen has a sound for them.
        var others = stickers.Keys.Where(n => n is < PenSounds.FirstSticker or > PenSounds.LastSticker).Order().ToList();
        if (!Stickers.Select(s => s.Number!.Value).SequenceEqual(_sheet.Select(s => s.Number!.Value).Concat(others)))
            Stickers = [.. _sheet, .. others.Select(n => new SoundItemViewModel(this, n))];
        foreach (var item in Stickers)
        {
            var sound = stickers.GetValueOrDefault(item.Number!.Value);
            item.Apply(sound, null);
        }

        var known = Music.ToDictionary(m => m.Sound!.Path, StringComparer.OrdinalIgnoreCase);
        var music = sounds.Where(s => s.Sticker is null).Select(s =>
        {
            var item = known.GetValueOrDefault(s.Path) ?? new SoundItemViewModel(this, null);
            item.Apply(s, _notes.Find(s));
            return item;
        }).ToList();
        if (!music.SequenceEqual(Music)) Music = music;

        // A new sound does not need the pen before it is finished; it would be a pity to lose it with a loose cable.
        if (!HasPen && _overlay.Panel is SoundDetailViewModel) _overlay.ClosePanel();
        RefreshBusy();
        RefreshSummary();
    }

    private void RefreshSummary()
    {
        OnPropertyChanged(nameof(StickersTab));
        OnPropertyChanged(nameof(MusicTab));
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(HasNoMusic));
        OnPropertyChanged(nameof(Message));
    }

    /// <summary>Rebuilds the composed texts after a language change.</summary>
    public void RefreshTexts()
    {
        foreach (var item in Stickers.Concat(Music))
        {
            item.BusyText = null; // said again in a moment, see RefreshBusy
            item.RefreshTexts();
        }
        OnPropertyChanged(nameof(Hint));
        RefreshBusy();
        RefreshSummary();
    }

    // ---- transfers ----

    private static string PathOf(SoundItemViewModel item) => item.Sound?.Path ?? PenSounds.StickerPath(item.Number!.Value);

    private void RefreshBusy()
    {
        var paths = _pen.BusyFiles;
        foreach (var item in Stickers.Concat(Music))
        {
            if (!paths.Contains(PathOf(item)))
            {
                item.BusyText = null;
                item.ExpectTitle(null);
            }
            else item.BusyText ??= Loc.Get("BadgeQueued");
        }
        RefreshActions();
        _editor?.Refresh(HasPen ? Targets() : _editor.Targets);
    }

    private void RefreshActions()
    {
        OnPropertyChanged(nameof(IsPenBusy));
        OnPropertyChanged(nameof(Hint));
        foreach (var item in Stickers.Concat(Music)) item.RefreshActions();
    }

    /// <summary>Shows the running transfer on its sticker or song.</summary>
    public void ShowProgress(IReadOnlyList<TransferProgress> transfers)
    {
        foreach (var (job, _, text) in transfers.Where(t => _pen.IsShown(t.Job.Pen)))
        {
            var paths = TransferQueue.TouchedFiles(job).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var item in Stickers.Concat(Music).Where(i => paths.Contains(PathOf(i)))) item.BusyText = text;
        }
    }

    private static void ForgetFile(TransferJob job)
    {
        if (job.Sound is { } sound) FileHashing.TryDelete(sound.LocalPath);
    }

    private void StopPlayingFromPen()
    {
        if (Player.Playing is { } file && _pen.SelectedPen is { } pen && file.StartsWith(pen.Root, StringComparison.Ordinal))
            _ = Player.StopAsync();
    }

    // ---- sounds on the pen ----

    [RelayCommand]
    private Task OpenSelectedAsync() =>
        Selected?.OpenCommand is { } open && open.CanExecute(null) ? open.ExecuteAsync(null) : Task.CompletedTask;

    [RelayCommand]
    private Task DeleteSelectedAsync() =>
        Selected?.DeleteCommand is { } delete && delete.CanExecute(null) ? delete.ExecuteAsync(null) : Task.CompletedTask;

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task PlaySelectedAsync() =>
        Selected?.PlayCommand is { } play && play.CanExecute(null) ? play.ExecuteAsync(null) : Task.CompletedTask;

    internal Task OpenAsync(SoundItemViewModel item)
    {
        if (_overlay.IsOpen) return Task.CompletedTask; // it could be a recording that is not saved yet
        if (item.IsFree) return NewAsync(item.Number);
        _overlay.ShowPanel(new SoundDetailViewModel(item, this, _overlay.ClosePanel));
        return Task.CompletedTask;
    }

    internal Task PlayAsync(SoundItemViewModel item) =>
        FileOf(item) is { } file ? Player.ToggleAsync(file) : Task.CompletedTask;

    /// <summary>A sound that is being played has to end first: Windows does not change a file that is open.</summary>
    internal async Task RenameAsync(SoundItemViewModel item, string typed)
    {
        var title = PenSounds.CleanTitle(typed);
        await Player.StopAsync();
        if (item.Sound is not { } sound || _pen.SelectedPen is not { } pen) return;
        if (item.Number is null)
        {
            _notes.Save(new SoundNote(sound.Path, sound.Size, title, _notes.Find(sound)?.Duration));
            item.Apply(sound, _notes.Find(sound));
            return;
        }
        var name = title.Length > 0 ? title : Loc.Get("SoundUnnamed");
        var job = _transfers.EnqueueName(pen, new PenFileRef(sound.Path, item.FullTitle, sound.Size), title,
            SoundItemViewModel.TitleOf(item.Number, name), sound.Size);
        if (job is not null) item.ExpectTitle(title);
    }

    /// <returns>False when the user changed their mind.</returns>
    internal async Task<bool> DeleteAsync(SoundItemViewModel item)
    {
        if (_pen.SelectedPen is not { } pen || item.Sound is not { } sound) return false;
        var text = Loc.Format("DeleteConfirmText", item.Title, item.Label);
        if (!await _overlay.ConfirmAsync(Loc.Get("DeleteConfirmTitle"), text, Loc.Get("DeleteButton"), destructive: true)) return false;
        await Player.StopAsync();
        if (!_pen.IsShown(pen) || item.Sound != sound) return false; // changed while the dialog was open
        _transfers.EnqueueDelete(pen, new PenFileRef(sound.Path, item.FullTitle, sound.Size), sound.Size);
        return true;
    }

    // ---- new sounds ----

    /// <summary>A sound for the first free sticker, or among the songs when those are shown.</summary>
    [RelayCommand(CanExecute = nameof(HasPen))]
    private Task AddAsync() => _overlay.IsOpen ? Task.CompletedTask : NewAsync(null);

    /// <summary>The same straight from a file.</summary>
    [RelayCommand(CanExecute = nameof(HasPen))]
    private Task AddFileAsync() => _overlay.IsOpen ? Task.CompletedTask : PickAsync(null);

    /// <summary>Offers to record the sound or to choose a file with it.</summary>
    internal async Task NewAsync(int? sticker)
    {
        if (_microphone is null)
        {
            await PickAsync(sticker);
            return;
        }
        await Player.StopAsync();
        _recorder = new SoundRecorderViewModel(this, _microphone, sticker);
        _overlay.ShowPanel(_recorder);
    }

    /// <summary>
    /// Records once more instead of the recording in the panel. That one waits behind it until the new one is sent, which gets
    /// its name and its place; "Cancel" leads back to it.
    /// </summary>
    internal async Task RecordAgainAsync(SoundEditorViewModel editor)
    {
        await Player.StopAsync();
        if (_microphone is null || _editor != editor) return;
        _editor = null;
        _recorder = new SoundRecorderViewModel(this, _microphone, editor.Target?.Number, editor);
        _overlay.ShowPanel(_recorder);
    }

    private void LeaveRecorder()
    {
        var recorder = _recorder!;
        _recorder = null;
        recorder.Abandon();
        GoOnBehind(recorder.Behind);
    }

    /// <summary>
    /// A panel has been closed: the recording that waited behind it is shown again, or waits behind the new one, or everything
    /// is closed and nobody needs it.
    /// </summary>
    private void GoOnBehind(ObservableObject? behind)
    {
        if (behind is not SoundEditorViewModel editor || (_overlay.Panel as IRecordingPanel)?.Behind == editor) return;
        if (_overlay.Panel != editor)
        {
            _ = DiscardAsync(editor);
            GoOnBehind(editor.Behind);
            return;
        }
        _editor = editor;
        editor.RefreshTexts(); // the language and the pen may have changed meanwhile
        RefreshBusy();
    }

    /// <summary>The recording is done; <paramref name="file"/> belongs to the editor from now on.</summary>
    /// <param name="warningKey">Text with what the user should know about it.</param>
    internal void UseRecording(string file, int? sticker, string? warningKey = null)
    {
        _waitingFiles.Clear();
        _waitingFiles.Enqueue(file);
        _fileCount = 1;
        OpenEditor(sticker, isRecording: true, warningKey, _recorder?.Behind as SoundEditorViewModel);
    }

    internal async Task PickAsync(int? sticker)
    {
        var files = await _shell.PickFilesAsync(Loc.Get("SoundFiles"), Extensions, several: sticker is null);
        if (files.Count > 0) Add(files, sticker);
    }

    /// <summary>Files chosen in the picker or dropped on the page; on <paramref name="sticker"/> when it was on one.</summary>
    public void Add(IReadOnlyList<string> files, int? sticker = null)
    {
        if (files.Count == 0 || !(_overlay.Panel is SoundRecorderViewModel { Behind: null } || HasPen && _overlay.Panel is null or SoundDetailViewModel)) return;
        _waitingFiles.Clear();
        foreach (var file in files) _waitingFiles.Enqueue(file);
        _fileCount = files.Count;
        OpenEditor(sticker);
    }

    /// <summary>Where a new sound can go now: among the songs, or on a sticker nothing else is happening to.</summary>
    private List<SoundTarget> Targets()
    {
        var busy = _pen.BusyFiles;
        return Stickers.Where(s => !busy.Contains(PathOf(s))).Select(s => new SoundTarget(s.Number, s.IsFree ? null : s.Title))
            .Prepend(new SoundTarget(null)).ToList();
    }

    /// <summary>The first free sticker, but not one that still waits for a sound that did not get to the pen.</summary>
    internal SoundTarget? FirstFree(IReadOnlyList<SoundTarget> targets)
    {
        var awaited = WaitingPaths().ToHashSet(StringComparer.OrdinalIgnoreCase);
        return targets.FirstOrDefault(t => t is { Number: { } n, Replaced: null } && !awaited.Contains(PenSounds.StickerPath(n)));
    }

    /// <param name="first">The recording that this one was made instead of.</param>
    private void OpenEditor(int? sticker, bool isRecording = false, string? warningKey = null, SoundEditorViewModel? first = null)
    {
        var targets = Targets();
        var isChosen = sticker is not null || IsMusicTab;
        var target = isChosen ? targets.Find(t => t.Number == sticker) : FirstFree(targets);

        var source = _waitingFiles.Dequeue();
        var editor = new SoundEditorViewModel(this, source, targets, target, isChosen, _fileCount - _waitingFiles.Count, _fileCount,
            isRecording, warningKey);
        // Without the pen nobody knows which stickers of another set are on it.
        if (first is not null) editor.TakePlaceOf(first, HasPen ? targets : first.Targets);
        var replaced = _editor;
        _editor = editor;
        if (replaced is not null) _ = DiscardAsync(replaced);
        else _ = Player.StopAsync();
        _overlay.ShowPanel(editor);
        _ = PrepareAsync(editor);
    }

    internal string WorkFile(string extension)
    {
        Directory.CreateDirectory(_workDirectory);
        return Path.Combine(_workDirectory, Guid.NewGuid().ToString("N") + extension);
    }

    /// <summary>Makes the file for a sticker; the panel plays the same one, so the user hears what the pen will.</summary>
    private async Task PrepareAsync(SoundEditorViewModel editor)
    {
        var ct = editor.Canceled;
        string? own = null, decoded = null, result = null;
        try
        {
            var input = editor.Source;
            if (!editor.IsRecording) // the microphone gives just what is needed
            {
                if (await Task.Run(() => WavFile.IsPenRecording(input), ct))
                {
                    own = WorkFile(".wav");
                    await Task.Run(() => WavFile.DecodeAdpcm(input, own), ct);
                    input = own;
                }
                decoded = WorkFile(".wav");
                await _tools.DecodeAsync(input, decoded, ct);
                input = decoded;
            }
            result = WorkFile(".wav");
            var gain = await Task.Run(() => SoundLevel.Normalize(input, result, trim: editor.IsRecording, ct), ct);
            ct.ThrowIfCancellationRequested();
            if (WavFile.TryReadInfo(result) is not { Duration: var length } || length <= TimeSpan.Zero) throw new SoundException("The sound is empty.");
            editor.Prepared = new PreparedSound(result, length, gain);
            result = null;
            if (!editor.HasWarning) ForgetOlder(editor);
        }
        catch (OperationCanceledException)
        {
            // The panel was closed.
        }
        catch (Exception ex) when (ex is SoundException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            _log.LogWarning(ex, "A sound could not be prepared");
            editor.IsUnreadable = true;
        }
        finally
        {
            foreach (var file in new[] { own, decoded, result })
                if (file is not null) FileHashing.TryDelete(file);
            if (editor.IsRecording && (editor.Prepared is not null || ct.IsCancellationRequested)) FileHashing.TryDelete(editor.Source);
        }
    }

    /// <summary>
    /// The new recording is as the user wanted it. The last good one before it stays until this one is sent, because "Cancel"
    /// leads back to it; nobody needs the others any more.
    /// </summary>
    private void ForgetOlder(SoundEditorViewModel editor)
    {
        var before = new List<SoundEditorViewModel>();
        for (var one = editor.Behind as SoundEditorViewModel; one is not null; one = one.Behind as SoundEditorViewModel) before.Add(one);
        // One that is still being prepared may turn out to be of no use.
        if (before.Find(one => !one.HasWarning && !one.IsUnreadable) is not { Prepared: not null } last) return;
        foreach (var other in before)
            if (other != last) _ = DiscardAsync(other);
        (editor.Behind, last.Behind) = (last, null);
    }

    /// <summary>The recording is still there, so it is worth another attempt once there is room on the disk.</summary>
    internal Task PrepareAgainAsync(SoundEditorViewModel editor)
    {
        editor.IsUnreadable = false;
        return PrepareAsync(editor);
    }

    /// <summary>
    /// Sends the sound to the pen. Until the queue has taken it over, it belongs to the panel: whatever goes wrong, the
    /// panel stays open and nothing is lost.
    /// </summary>
    internal async Task UploadAsync(SoundEditorViewModel editor)
    {
        if (editor is not { Prepared: { } prepared, Target: { } target } || _pen.SelectedPen is not { } pen) return;
        editor.HasTargetError = false;
        editor.IsSending = true;
        try
        {
            await SendAsync(editor, prepared, target, pen);
        }
        finally
        {
            editor.IsSending = false;
        }
    }

    private async Task SendAsync(SoundEditorViewModel editor, PreparedSound prepared, SoundTarget target, PenDrive pen)
    {
        await Player.StopAsync();
        var title = PenSounds.CleanTitle(editor.Title);
        var file = await FileForAsync(editor, prepared, target, title);
        if (file is null) return;
        // "Cancel" may have been pressed meanwhile, and the user is just asked whether to throw the recording away.
        while (_overlay.Dialog is { } question)
        {
            await question.Result;
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background); // the answer takes effect first
        }
        if (_editor != editor)
        {
            if (file != prepared.File) FileHashing.TryDelete(file);
            return;
        }

        var path = target.Number is { } number ? PenSounds.StickerPath(number)
            : NameFor(title);
        var there = target.Number is null ? null : Stickers.FirstOrDefault(s => s.Number == target.Number);
        var name = title.Length > 0 ? title : Loc.Get("SoundUnnamed");
        // Without the pen nobody knows any more what is on a sticker of another set.
        var isGone = !_pen.IsShown(pen) || target.Number is not null && there is null;
        var job = isGone ? null : _transfers.EnqueueSound(pen, new SoundFile(file, path) { IsOnlyCopy = editor.IsRecording },
            SoundItemViewModel.TitleOf(target.Number, name),
            there?.Sound is { } old ? new PenFileRef(old.Path, there.FullTitle, old.Size) : null);
        if (job is null)
        {
            // The pen was changed meanwhile, or the sticker is busy; the panel already shows the new state.
            if (file != prepared.File) FileHashing.TryDelete(file);
            return;
        }
        if (target.Number is null) _notes.Save(new SoundNote(path, job.TotalBytes, title, prepared.Duration));
        else editor.Prepared = null; // the queue has it now

        if (_waitingFiles.Count > 0) OpenEditor(null);
        else _overlay.ClosePanel();
    }

    /// <summary>A name for a song that nobody else has, nor one that waits for another attempt.</summary>
    private string NameFor(string title) => PenSounds.MusicName(title, _pen.Sounds.Select(s => s.Path).Concat(_pen.BusyFiles).Concat(WaitingPaths()));

    /// <summary>The places of sounds that wait for another attempt, new ones and those from the backups.</summary>
    /// <param name="besides">Does not get into its own way.</param>
    private IEnumerable<string> WaitingPaths(BackupEntry? besides = null) => _failed.All
        .Where(j => j.Kind is TransferKind.Sound or TransferKind.Restore && !j.Sources.Any(b => b.Id == besides?.Id)).SelectMany(TransferQueue.TouchedFiles);

    /// <summary>The short name of a song from the backups may belong to another song now.</summary>
    /// <returns>Null when it can have its own one.</returns>
    private string? NewNameOf(BackupEntry backup)
    {
        if (!PenSounds.IsSafePath(backup.FileName) || PenSounds.StickerOf(backup.FileName) is not null) return null;
        bool IsIts(string path) => string.Equals(path, backup.FileName, StringComparison.OrdinalIgnoreCase);
        if (!_pen.Sounds.Any(s => IsIts(s.Path) && s.Size != backup.Size) && !WaitingPaths(backup).Any(IsIts)) return null;
        var name = NameFor(backup.Title);
        _notes.Copy(backup.FileName, name, backup.Size);
        return name;
    }

    /// <summary>The file for the pen: for a sticker the prepared one with its name inside, for a song an MP3.</summary>
    /// <returns>Null when it could not be made, which the panel says, or when the panel was closed.</returns>
    private async Task<string?> FileForAsync(SoundEditorViewModel editor, PreparedSound prepared, SoundTarget target, string title)
    {
        var song = target.Number is null ? WorkFile(".mp3") : null;
        editor.IsFinishing = song is not null;
        try
        {
            // Windows needs a moment to close the file when it has just been played.
            if (song is null) await FileHashing.WhenFreeAsync(() => WavFile.SetTitle(prepared.File, title));
            else if (editor.IsMp3) await Task.Run(() => CopySong(editor.Source, song), editor.Canceled);
            else await _tools.EncodeMp3Async(prepared.File, song, editor.Canceled);
            editor.Canceled.ThrowIfCancellationRequested();
            return song ?? prepared.File;
        }
        catch (Exception ex) when (ex is OperationCanceledException or SoundException or IOException or UnauthorizedAccessException)
        {
            if (song is not null) FileHashing.TryDelete(song);
            if (ex is OperationCanceledException) return null;
            _log.LogWarning(ex, "The file for the pen could not be made");
            editor.HasTargetError = true;
            return null;
        }
        finally
        {
            editor.IsFinishing = false;
        }
    }

    /// <summary>An MP3 goes to the pen as it is, only without tags, because some pens stumble over them.</summary>
    private static void CopySong(string source, string target)
    {
        File.Copy(source, target);
        File.SetAttributes(target, FileAttributes.Normal); // that of a read-only file could not be deleted on Windows
        try
        {
            Mp3File.RemoveTags(target);
        }
        catch (InvalidDataException)
        {
            // Not what an MP3 usually looks like; the user has heard it, so let the pen try.
        }
    }

    internal Task LeavePanelAsync() => _overlay.LeavePanelAsync();

    /// <summary>The panel was closed, also with Esc; the files that did not get their turn are forgotten.</summary>
    private void LeaveEditor()
    {
        var editor = _editor!;
        _editor = null;
        _waitingFiles.Clear();
        _ = DiscardAsync(editor);
        GoOnBehind(editor.Behind);
    }

    private async Task DiscardAsync(SoundEditorViewModel editor)
    {
        editor.Abandon();
        await Player.StopAsync();
        if (editor.Prepared is { } prepared) FileHashing.TryDelete(prepared.File);
        if (editor.IsRecording) FileHashing.TryDelete(editor.Source);
    }
}
