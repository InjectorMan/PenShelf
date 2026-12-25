using System.Globalization;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PenShelf.App.Localization;
using PenShelf.Core;
using PenShelf.Core.Backups;
using PenShelf.Core.Images;

namespace PenShelf.App.ViewModels;

/// <summary>The "Backups" panel: local copies of deleted and replaced pen files, with restore and delete.</summary>
public sealed partial class BackupsViewModel : ObservableObject
{
    private readonly BackupStore _store;
    private readonly PenViewModel _pen;
    private readonly OverlayHost _overlay;
    private readonly CoverCache _covers;

    public BackupsViewModel(BackupStore store, PenViewModel pen, OverlayHost overlay, CoverCache covers)
    {
        _covers = covers;
        _store = store;
        _pen = pen;
        _overlay = overlay;
        _store.Changed += (_, _) => Dispatcher.UIThread.Post(Reload);
        _pen.Changed += (_, _) => RefreshRestore();
        _pen.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PenViewModel.IsLoaded)) RefreshRestore();
        };
        Reload();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasItems), nameof(IsEmpty), nameof(SummaryText))]
    [NotifyCanExecuteChangedFor(nameof(DeleteAllCommand))]
    public partial IReadOnlyList<BackupItemViewModel> Items { get; private set; } = [];

    /// <summary>The row selected in the list; target of the Delete and Ctrl+R keys.</summary>
    [ObservableProperty]
    public partial BackupItemViewModel? SelectedItem { get; set; }

    [RelayCommand]
    private void RestoreSelected()
    {
        if (SelectedItem?.RestoreCommand is { } cmd && cmd.CanExecute(null)) cmd.Execute(null);
    }

    [RelayCommand]
    private Task DeleteSelectedAsync() =>
        SelectedItem?.DeleteCommand is { } cmd && cmd.CanExecute(null) ? cmd.ExecuteAsync(null) : Task.CompletedTask;

    /// <summary>
    /// Deletes everything in the list; asks first and says when recordings of the user are among it, because those cannot
    /// be downloaded again. Not during a transfer, which may need its backup to put the old file back.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanDeleteAll))]
    private async Task DeleteAllAsync()
    {
        var all = Items.Select(i => i.Entry).ToList();
        var text = Loc.Format("BackupsDeleteAllText", all.Count, SizeFormat.Auto(all.Sum(e => e.Size), Loc.Culture));
        if (Items.Count(i => i.IsSound) is > 0 and var sounds) text += " " + Loc.Format("BackupsDeleteAllSounds", sounds);
        if (await _overlay.ConfirmAsync(Loc.Get("BackupsDeleteAllTitle"), text, Loc.Get("BackupsDeleteAllConfirm"), destructive: true)
            && CanDeleteAll())
            _store.Delete(all.Select(e => e.Id).ToList());
    }

    private bool CanDeleteAll() => HasItems && _pen.IsIdle;

    /// <summary>The keys of the list; those of a Mac are different.</summary>
    public string KeysHint => Loc.Get(OperatingSystem.IsMacOS() ? "BackupsKeysHintMac" : "BackupsKeysHint");

    public string DeleteAllTip => Loc.Get(_pen.IsIdle ? "BackupsDeleteAll" : "BackupsBusy");

    public bool HasItems => Items.Count > 0;
    public bool IsEmpty => Items.Count == 0;

    /// <summary>How many there are and how much of this computer's disk they take.</summary>
    public string SummaryText =>
        Loc.Format("BackupsSummary", Items.Count, SizeFormat.Auto(Items.Sum(i => i.Entry.Size), Loc.Culture));

    /// <summary>The cover of the book, when a loaded catalog knows it.</summary>
    internal async Task<Bitmap?> LoadCoverAsync(BackupEntry entry) =>
        _pen.CoverUrlOf(entry) is { } url ? await CoverLoader.LoadAsync(_covers, url) : null;

    /// <summary>Shown instead of the restore target when no pen is connected.</summary>
    public string? RestoreHint => _pen.CanRestore ? null : Loc.Get("RestoreNoPen");
    public bool HasRestoreHint => RestoreHint is not null;

    [RelayCommand]
    private void Close() => _overlay.ClosePanel();

    internal bool CanRestore(BackupItemViewModel item) => _pen.CanRestoreNow(item.Entry);

    internal void Restore(BackupItemViewModel item) => _pen.Restore(item.Entry);

    /// <summary>Not the one a transfer is just working with: it may be the only copy of the file.</summary>
    internal bool CanDelete(BackupItemViewModel item) => !_pen.NeedsBackup(item.Entry);

    internal async Task DeleteAsync(BackupItemViewModel item)
    {
        if (await _overlay.ConfirmAsync(Loc.Get("DeleteBackupConfirmTitle"),
                Loc.Format("DeleteBackupConfirmText", item.Title), Loc.Get("DeleteBackup"), destructive: true)
            && CanDelete(item))
            _store.Delete(item.Entry.Id);
    }

    /// <summary>Rebuilds the texts after a language change.</summary>
    public void RefreshTexts()
    {
        OnPropertyChanged(nameof(RestoreHint));
        OnPropertyChanged(nameof(HasRestoreHint));
        OnPropertyChanged(nameof(SummaryText));
        OnPropertyChanged(nameof(DeleteAllTip));
        OnPropertyChanged(nameof(KeysHint));
        foreach (var item in Items) item.RefreshTexts();
    }

    /// <summary>
    /// The mouse is over the list. A new backup comes to its top, so it waits until the mouse is elsewhere: otherwise the rows
    /// would move and a click restore another one than the user wanted.
    /// </summary>
    public bool IsListInUse
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            Reload();
        }
    }

    private void Reload()
    {
        // Rows that stay keep their cover.
        var known = Items.ToDictionary(i => i.Entry.Id);
        var items = _store.List().Where(e => !IsListInUse || known.ContainsKey(e.Id))
            .Select(e => known.GetValueOrDefault(e.Id) ?? new BackupItemViewModel(e, this)).ToList();
        if (!items.SequenceEqual(Items)) Items = items;
    }

    private void RefreshRestore()
    {
        DeleteAllCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(DeleteAllTip));
        OnPropertyChanged(nameof(RestoreHint));
        OnPropertyChanged(nameof(HasRestoreHint));
        foreach (var item in Items) item.RefreshActions();
    }
}

public sealed partial class BackupItemViewModel(BackupEntry entry, BackupsViewModel owner) : ObservableObject
{
    public BackupEntry Entry { get; } = entry;
    public string Title => Entry.Title;

    /// <summary>A sound of the user's own has no cover.</summary>
    public bool IsSound => Core.Sounds.PenSounds.IsSafePath(Entry.FileName);

    private bool _coverRequested;
    private Bitmap? _cover;

    /// <summary>Loaded lazily: the virtualized list only asks for covers of visible rows.</summary>
    public Bitmap? Cover
    {
        get
        {
            if (!_coverRequested)
            {
                _coverRequested = true;
                _ = LoadCoverAsync();
            }
            return _cover;
        }
    }

    private async Task LoadCoverAsync()
    {
        _cover = await owner.LoadCoverAsync(Entry);
        if (_cover is not null) OnPropertyChanged(nameof(Cover));
    }

    private string Reason => Loc.Get(Entry.Reason == BackupReason.Replaced ? "BackupReasonReplaced" : "BackupReasonDeleted");

    /// <summary>What happened, when and how big it is: "Deleted · today 21:45 · 51 MB".</summary>
    public string ShortDetails =>
        string.Join(" · ", Reason, When(Entry.CreatedAt.LocalDateTime, DateTime.Now), SizeFormat.Rounded(Entry.Size, Loc.Culture));

    public static string When(DateTime time, DateTime now) => (now.Date - time.Date).Days switch
    {
        0 => Loc.Format("TimeToday", time),
        1 => Loc.Format("TimeYesterday", time),
        _ => time.ToString("d", Loc.Culture),
    };

    /// <summary>What a screen reader announces for the row.</summary>
    public string AccessibleName => AccessibleText.Join(Title, Details);

    /// <summary>Names of the row buttons, so that each says which backup it acts on.</summary>
    public string RestoreName => Loc.Format("A11yRestoreBackup", Title);
    public string DeleteName => Loc.Format("A11yDeleteBackup", Title);

    public string Details
    {
        get
        {
            var culture = Loc.Culture;
            var parts = new List<string>
            {
                Reason,
                Entry.CreatedAt.LocalDateTime.ToString("g", culture),
            };
            if (!string.IsNullOrEmpty(Entry.PenLabel)) parts.Add(Loc.Format("BackupFromPen", Entry.PenLabel));
            parts.Add(Entry.FileName);
            parts.Add(SizeFormat.Rounded(Entry.Size, culture));
            return string.Join(" · ", parts);
        }
    }

    internal void RefreshTexts()
    {
        OnPropertyChanged(nameof(Details));
        OnPropertyChanged(nameof(ShortDetails));
        OnPropertyChanged(nameof(AccessibleName));
        OnPropertyChanged(nameof(RestoreName));
        OnPropertyChanged(nameof(DeleteName));
        OnPropertyChanged(nameof(DeleteTip));
    }

    [RelayCommand(CanExecute = nameof(CanRestore))]
    private void Restore() => owner.Restore(this);

    private bool CanRestore() => owner.CanRestore(this);

    [RelayCommand(CanExecute = nameof(CanDelete))]
    private Task DeleteAsync() => owner.DeleteAsync(this);

    private bool CanDelete() => owner.CanDelete(this);

    public string DeleteTip => Loc.Get(CanDelete() ? "DeleteBackup" : "BackupInUse");

    /// <summary>The pen or the transfers changed.</summary>
    internal void RefreshActions()
    {
        RestoreCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(DeleteTip));
    }
}
