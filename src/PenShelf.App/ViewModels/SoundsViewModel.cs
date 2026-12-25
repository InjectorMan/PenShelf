using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using PenShelf.App.Localization;
using PenShelf.App.Services;
using PenShelf.Core;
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
    private readonly CanceledJobs _canceled;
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

    public SoundsViewModel(PenViewModel pen, TransferQueue transfers, CanceledJobs canceled, FailedJobs failed, OverlayHost overlay,
        SoundNotes notes, ISoundTools tools, ISoundRecorder? microphone, IDesktopShell shell, string workDirectory, ILogger log)
    {
        _pen = pen;
        _transfers = transfers;
        _canceled = canceled;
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

        // What an earlier run left behind when it was closed in the middle of the work.
        if (Directory.Exists(workDirectory))
            foreach (var file in Directory.EnumerateFiles(workDirectory)) FileHashing.TryDelete(file);

        _pen.ContentChanged += (_, _) => Reload();
        _pen.Changed += (_, _) => RefreshBusy();
        _pen.BeforeEject = Player.StopAsync;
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
            if (job is { Kind: TransferKind.Name, State: TransferState.Done }) Dispatcher.UIThread.Post(() => ShowNewName(job));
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

    /// <summary>Two reads at the same time make the pen stall, so playing waits for everything else.</summary>
    public bool CanReadPen => HasPen && !_pen.IsMatching && _transfers.Pending.All(_canceled.Contains);

    public bool ShowsSheet => HasPen && !IsMusicTab;
    public bool ShowsSongs => HasPen && IsMusicTab && Music.Count > 0;
    public bool HasNoMusic => HasPen && IsMusicTab && Music.Count == 0;
    public bool HasMessage => !HasPen;
    public string Message => _pen.Message ?? Loc.Get("PenLoading");

    /// <summary>The pen writes or reads something else, so nothing can be played for the moment.</summary>
    public bool IsPenBusy => HasPen && !_transfers.Pending.All(_canceled.Contains);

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

        if (!HasPen && _overlay.Panel is SoundDetailViewModel or SoundEditorViewModel or SoundRecorderViewModel) _overlay.ClosePanel();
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
        foreach (var item in Stickers.Concat(Music)) item.RefreshTexts();
        OnPropertyChanged(nameof(Hint));
        RefreshBusy();
        RefreshSummary();
    }

    // ---- transfers ----

    private IEnumerable<TransferJob> PendingHere() =>
        _transfers.Pending.Where(j => j.Pen.Root == _pen.SelectedPen?.Root && !_canceled.Contains(j));

    private static string? PathOf(TransferJob? job) => job?.Sound?.PenPath ?? job?.Target?.FileName ?? job?.Source?.FileName;

    private static string PathOf(SoundItemViewModel item) => item.Sound?.Path ?? PenSounds.StickerPath(item.Number!.Value);

    private void RefreshBusy()
    {
        var paths = PendingHere().Select(PathOf).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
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
        foreach (var (job, _, text) in transfers.Where(t => t.Job.Pen.Root == _pen.SelectedPen?.Root))
        {
            if (PathOf(job) is not { } path) continue;
            var item = Stickers.Concat(Music).FirstOrDefault(i => string.Equals(PathOf(i), path, StringComparison.OrdinalIgnoreCase));
            if (item is not null) item.BusyText = text;
        }
    }

    /// <summary>The name is on the pen; the old one must not come back for the moment before the pen is read again.</summary>
    private void ShowNewName(TransferJob job)
    {
        if (job.Pen.Root != _pen.SelectedPen?.Root) return;
        var item = Stickers.FirstOrDefault(i => string.Equals(i.Sound?.Path, job.Target!.FileName, StringComparison.OrdinalIgnoreCase));
        item?.Apply(item.Sound! with { Title = job.NewName!.Length > 0 ? job.NewName : null }, null);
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
        if (item.IsFree) return NewAsync(item.Number);
        _overlay.ShowPanel(new SoundDetailViewModel(item, this, _overlay.ClosePanel));
        return Task.CompletedTask;
    }

    internal Task PlayAsync(SoundItemViewModel item) =>
        FileOf(item) is { } file ? Player.ToggleAsync(file) : Task.CompletedTask;

    /// <summary>A sound that is being played has to end first: Windows does not change a file that is open.</summary>
    internal async Task RenameAsync(SoundItemViewModel item, string title)
    {
        await Player.StopAsync();
        if (item.Sound is not { } sound || _pen.SelectedPen is not { } pen) return;
        if (item.Number is null)
        {
            _notes.Save(new SoundNote(sound.Path, sound.Size, title, _notes.Find(sound)?.Duration));
            item.Apply(sound, _notes.Find(sound));
            return;
        }
        var name = title.Length > 0 ? title : Loc.Get("SoundUnnamed");
        var job = _transfers.EnqueueName(pen, new PenFileRef(sound.Path, item.FullTitle), title,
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
        if (_pen.SelectedPen?.Root != pen.Root || item.Sound != sound) return false; // changed while the dialog was open
        _transfers.EnqueueDelete(pen, new PenFileRef(sound.Path, item.FullTitle), sound.Size);
        return true;
    }

    // ---- new sounds ----

    /// <summary>A sound for the first free sticker, or among the songs when those are shown.</summary>
    [RelayCommand(CanExecute = nameof(HasPen))]
    private Task AddAsync() => NewAsync(null);

    /// <summary>The same straight from a file.</summary>
    [RelayCommand(CanExecute = nameof(HasPen))]
    private Task AddFileAsync() => PickAsync(null);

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

    private void LeaveRecorder()
    {
        var recorder = _recorder!;
        _recorder = null;
        recorder.Abandon();
    }

    /// <summary>The recording is done; <paramref name="file"/> belongs to the editor from now on.</summary>
    internal void UseRecording(string file, int? sticker)
    {
        _waitingFiles.Clear();
        _waitingFiles.Enqueue(file);
        _fileCount = 1;
        OpenEditor(sticker, isRecording: true);
    }

    internal async Task PickAsync(int? sticker)
    {
        var files = await _shell.PickFilesAsync(Loc.Get("SoundFiles"), Extensions, several: sticker is null);
        if (files.Count > 0) Add(files, sticker);
    }

    /// <summary>Files chosen in the picker or dropped on the page; on <paramref name="sticker"/> when it was on one.</summary>
    public void Add(IReadOnlyList<string> files, int? sticker = null)
    {
        if (!HasPen || files.Count == 0) return;
        _waitingFiles.Clear();
        foreach (var file in files) _waitingFiles.Enqueue(file);
        _fileCount = files.Count;
        OpenEditor(sticker);
    }

    private void OpenEditor(int? sticker, bool isRecording = false)
    {
        var busy = PendingHere().Select(PathOf).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var targets = Stickers.Where(s => !busy.Contains(PathOf(s))).Select(s => s.IsFree
                ? new SoundTarget(s.Number, Loc.Format("SoundTargetFree", s.Label))
                : new SoundTarget(s.Number, Loc.Format("SoundTargetUsed", s.Label, s.Title), s.Title))
            .Prepend(new SoundTarget(null, Loc.Get("SoundTargetMusic"))).ToList();
        var target = sticker is not null ? targets.Find(t => t.Number == sticker)
            : IsMusicTab ? targets[0]
            : targets.Find(t => t is { Number: not null, Replaced: null });

        var source = _waitingFiles.Dequeue();
        var editor = new SoundEditorViewModel(this, source, targets, target, _fileCount - _waitingFiles.Count, _fileCount,
            isRecording);
        var before = _editor;
        _editor = editor;
        if (before is not null) _ = DiscardAsync(before);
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
            if (await Task.Run(() => WavFile.IsPenRecording(input), ct))
            {
                own = WorkFile(".wav");
                await Task.Run(() => WavFile.DecodeAdpcm(input, own), ct);
                input = own;
            }
            decoded = WorkFile(".wav");
            await _tools.DecodeAsync(input, decoded, ct);
            result = WorkFile(".wav");
            var gain = await Task.Run(() => SoundLevel.Normalize(decoded, result, trim: editor.IsRecording, ct), ct);
            var length = WavFile.TryReadInfo(result)!.Duration;
            ct.ThrowIfCancellationRequested();
            if (length <= TimeSpan.Zero) throw new SoundException("The sound is empty.");
            editor.Prepared = new PreparedSound(result, length, gain);
            result = null;
        }
        catch (OperationCanceledException)
        {
            // The panel was closed.
        }
        catch (Exception ex) when (ex is SoundException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            _log.LogWarning(ex, "A sound could not be prepared");
            editor.Error = MediaProblem ?? Loc.Get("SoundUnreadable");
        }
        finally
        {
            foreach (var file in new[] { own, decoded, result, editor.IsRecording ? editor.Source : null })
                if (file is not null) FileHashing.TryDelete(file);
        }
    }

    internal async Task UploadAsync(SoundEditorViewModel editor)
    {
        if (editor is not { Prepared: { } prepared, Target: { } target } || _pen.SelectedPen is not { } pen) return;
        await Player.StopAsync();
        var title = editor.Title.Trim();
        string file, path;
        if (target.Number is { } number)
        {
            // Out of reach of the panel, which deletes its file when it closes.
            file = WorkFile(".wav");
            try
            {
                File.Move(prepared.File, file);
                WavFile.SetTitle(file, title);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                FileHashing.TryDelete(file);
                _log.LogWarning(ex, "A sound could not be named");
                editor.Error = Loc.Get("SoundUnreadable");
                return;
            }
            path = PenSounds.StickerPath(number);
        }
        else
        {
            file = WorkFile(".mp3");
            editor.IsFinishing = true;
            try
            {
                if (editor.IsMp3) await Task.Run(() => CopyWritable(editor.Source, file), editor.Canceled);
                else await _tools.EncodeMp3Async(prepared.File, file, editor.Canceled);
            }
            catch (Exception ex) when (ex is OperationCanceledException or SoundException or IOException or UnauthorizedAccessException)
            {
                FileHashing.TryDelete(file);
                if (ex is OperationCanceledException) return;
                _log.LogWarning(ex, "An MP3 could not be made");
                editor.Error = Loc.Get("SoundUnreadable");
                return;
            }
            finally
            {
                editor.IsFinishing = false;
            }
            path = PenSounds.MusicName(title, _pen.Sounds.Select(s => s.Path)
                .Concat(PendingHere().Select(PathOf).OfType<string>()));
        }

        var there = target.Number is null ? null : Stickers.Single(s => s.Number == target.Number);
        var name = title.Length > 0 ? title : Loc.Get("SoundUnnamed");
        var job = _pen.SelectedPen?.Root != pen.Root ? null : _transfers.EnqueueSound(pen, new SoundFile(file, path),
            SoundItemViewModel.TitleOf(target.Number, name),
            there?.Sound is { } old ? new PenFileRef(old.Path, there.FullTitle) : null);
        if (job is null) FileHashing.TryDelete(file);
        else if (target.Number is null) _notes.Save(new SoundNote(path, job.TotalBytes, title, prepared.Duration));

        if (_waitingFiles.Count > 0) OpenEditor(null);
        else _overlay.ClosePanel();
    }

    /// <summary>The copy of a read-only file would be read-only too, and Windows would not delete it afterwards.</summary>
    private static void CopyWritable(string source, string target)
    {
        File.Copy(source, target);
        File.SetAttributes(target, FileAttributes.Normal);
    }

    internal void ClosePanel() => _overlay.ClosePanel();

    /// <summary>The panel was closed, also with Esc; the files that did not get their turn are forgotten.</summary>
    private void LeaveEditor()
    {
        var editor = _editor!;
        _editor = null;
        _waitingFiles.Clear();
        _ = DiscardAsync(editor);
    }

    private async Task DiscardAsync(SoundEditorViewModel editor)
    {
        editor.Abandon();
        await Player.StopAsync();
        if (editor.Prepared is { } prepared) FileHashing.TryDelete(prepared.File);
    }
}
