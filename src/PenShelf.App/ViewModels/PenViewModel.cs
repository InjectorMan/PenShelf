using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PenShelf.App.Localization;
using PenShelf.App.Services;
using PenShelf.Core;
using PenShelf.Core.Backups;
using PenShelf.Core.Images;
using PenShelf.Core.Matching;
using PenShelf.Core.Pen;
using PenShelf.Core.Transfers;

namespace PenShelf.App.ViewModels;

public enum PenPanelState
{
    NoPen,
    Loading,
    Loaded,
    Error,
}

public sealed partial class PenViewModel : ObservableObject, IUploadTarget, IPenFileActions
{
    private readonly PenWatcher _watcher;
    private readonly CatalogViewModel _catalog;
    private readonly CoverCache _covers;
    private readonly TransferQueue _transfers;
    private readonly BackupStore _backups;
    private readonly OverlayHost _overlay;
    private readonly IPenEjector? _ejector;
    /// <summary>The last pen was ejected here, so its absence is not a reason to ask for a pen.</summary>
    private bool _ejected;
    /// <summary>The pen that is being ejected; another one may be shown meanwhile. <see cref="PenDrive.Connection"/>, as the ones below.</summary>
    private long? _ejecting;
    /// <summary>The pen that could not be ejected.</summary>
    private long? _ejectFailed;
    private BackupsViewModel? _backupsPanel;
    private readonly PrefixCache _prefixReader;
    private int _loadVersion;
    private PenContent? _content;
    private CancellationTokenSource? _matchCts;
    private HashSet<string> _currentBookKeys = new(StringComparer.Ordinal);
    private HashSet<string> _olderBookKeys = new(StringComparer.Ordinal);
    /// <summary>Books by their files. A book and its bundle with the pen are the same ones, so they share their fate.</summary>
    private ILookup<string, string> _bookKeysByContent = Enumerable.Empty<string>().ToLookup(key => key);
    /// <summary>Books whose upload waits or runs.</summary>
    private HashSet<string> _comingBookKeys = new(StringComparer.Ordinal);
    /// <summary>Books on the pen whose last file waits to be deleted.</summary>
    private HashSet<string> _removingBookKeys = new(StringComparer.Ordinal);
    /// <summary>Older files an update of the book replaces (see <see cref="PenCatalogMatcher.ReplaceableOlderFiles"/>).</summary>
    private IReadOnlyDictionary<string, IReadOnlyList<PenFile>> _replaceable =
        new Dictionary<string, IReadOnlyList<PenFile>>();
    private List<PenFileViewModel> _allFiles = [];
    /// <summary>What transfers changed since the pen was read; until the next reading nobody knows what is there.</summary>
    private readonly HashSet<string> _changedFiles = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The pen <see cref="_allFiles"/> were read from.</summary>
    private long? _filesOf;
    /// <summary>Builds the status line; kept as a function so a language change can rebuild it.</summary>
    private Func<string> _status = () => "";
    private string? _messageKey = "PenNotConnected";

    /// <summary>
    /// The pen whose content has been matched; the book sets above belong to it. Kept while the same pen
    /// reloads or rematches, so the catalog marks do not blink.
    /// </summary>
    private long? _matchedPen;

    /// <summary>The shown catalog the matches were made for, and whether it was loaded then.</summary>
    private (Core.Catalog.CatalogSource Source, bool Loaded) _matchedCatalog;

    public PenViewModel(PenWatcher watcher, CatalogViewModel catalog, CoverCache covers, TransferQueue transfers,
        BackupStore backups, OverlayHost overlay, IPenEjector? ejector, IPrefixReader prefixReader)
    {
        _ejector = ejector;
        _prefixReader = new PrefixCache(prefixReader);
        _watcher = watcher;
        _catalog = catalog;
        _matchedCatalog = (catalog.SelectedSource, catalog.Current is not null);
        _covers = covers;
        _transfers = transfers;
        _backups = backups;
        _overlay = overlay;
        Chips.SelectionChanged += (_, _) => ApplyFilter();
        _watcher.PensChanged += (_, pens) => Dispatcher.UIThread.Post(() => HandlePensChanged(pens));
        _catalog.CatalogChanged += (_, _) => HandleCatalogChanged();
        _transfers.JobChanged += (_, job) =>
        {
            // Progress updates are frequent; only queue membership and completion matter here.
            if (job.State != TransferState.Queued && !job.IsFinished) return;
            // A job is ordered, and canceled while it waits, on the UI thread. That has to be seen right then: a small file
            // is done before a posted call gets its turn, and the card would not know that there was any transfer.
            if (Dispatcher.UIThread.CheckAccess()) HandleJobChanged(job);
            else Dispatcher.UIThread.Post(() => HandleJobChanged(job));
        };
    }

    /// <inheritdoc />
    public event EventHandler? Changed;

    public string? TargetName => SelectedPen?.DisplayName;

    /// <summary>The shown pen was read again, or is gone.</summary>
    public event EventHandler? ContentChanged;

    /// <summary>What is on the pen has just been read.</summary>
    public event Action<PenDrive, PenContent>? ContentRead;

    /// <summary>The content of the selected pen is known; stays so while the same pen is read again.</summary>
    public bool HasContent => _content is not null && _filesOf == SelectedPen?.Connection;

    /// <summary>The user's own sounds on the pen.</summary>
    public IReadOnlyList<Core.Sounds.PenSound> Sounds => HasContent ? _content!.Sounds : [];

    /// <summary>Files a transfer is going to change, or has changed since the pen was read.</summary>
    public IReadOnlySet<string> BusyFiles =>
        PendingHere().Select(FileOf).OfType<string>().Concat(_changedFiles).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>The one file the job is about; an upload is about a book.</summary>
    internal static string? FileOf(TransferJob job) => job.Sound?.PenPath ?? job.Target?.FileName ?? job.NewFileName ?? job.Source?.FileName;

    /// <summary>What the user calls a sound; the names of the songs are not on the pen.</summary>
    internal Func<Core.Sounds.PenSound, string>? TitleOfSound { get; set; }

    /// <summary>A song comes back under another name: old name, new name, size.</summary>
    internal Action<string, string, long>? SongRenamed { get; set; }

    internal bool IsShown(PenDrive pen) => pen.IsSameAs(SelectedPen);

    /// <summary>Lets go of the files on the pen (a sound may be playing).</summary>
    public Func<Task>? BeforeEject { get; set; }

    public UploadAvailability Check(Core.Catalog.Book book)
    {
        if (SelectedPen is not { } pen) return UploadAvailability.NoPen;
        if (_matchedPen != pen.Connection) return UploadAvailability.Checking;
        if (_comingBookKeys.Contains(book.Key)) return UploadAvailability.Queued;
        if (_removingBookKeys.Contains(book.Key)) return UploadAvailability.Removing;
        if (_currentBookKeys.Contains(book.Key)) return UploadAvailability.AlreadyOnPen;
        return _olderBookKeys.Contains(book.Key) ? UploadAvailability.OlderOnPen : UploadAvailability.Ready;
    }

    private IEnumerable<TransferJob> PendingHere() => _transfers.Pending.Where(j => IsShown(j.Pen));

    public void Cancel(Core.Catalog.Book book)
    {
        foreach (var job in PendingHere().Where(j => BookKeysOf(j).Contains(book.Key)).ToList()) job.Cancel();
    }

    private IEnumerable<PenFileViewModel> FilesOf(string bookKey) =>
        _allFiles.Where(f => f.CurrentBookKeys.Contains(bookKey));

    /// <summary>Deletes every file of the book, also its duplicates; asks once for all of them.</summary>
    public async Task DeleteAsync(Core.Catalog.Book book)
    {
        if (SelectedPen is not { } pen) return;
        var rows = FilesOf(book.Key).ToList();
        if (rows.Count == 0) return;
        var files = rows.Select(f => f.File).ToList();
        if (!await ConfirmDeleteAsync(book.Title, book, rows)) return;
        if (!IsShown(pen)) return; // switched or unplugged while the dialog was open
        foreach (var file in files) _transfers.EnqueueDelete(pen, new PenFileRef(file.Name, book.Title, file.Size), file.Size);
    }

    /// <summary>Asks before the files are deleted, and names the other books that would be gone with them.</summary>
    /// <param name="book">The one the user is deleting.</param>
    private Task<bool> ConfirmDeleteAsync(string title, Core.Catalog.Book? book, IReadOnlyCollection<PenFileViewModel> files)
    {
        var text = Loc.Format("DeleteConfirmText", title, string.Join(", ", files.Select(f => f.File.Name)));
        var others = files.SelectMany(f => f.CurrentBooks).DistinctBy(b => b.Key)
            .Where(b => b.Key != book?.Key && FilesOf(b.Key).All(files.Contains))
            .Select(b => b.Title)
            // The same book in a set with the pen is not another one.
            .Where(t => book is null || !t.Contains(book.Title, StringComparison.Ordinal) && !book.Title.Contains(t, StringComparison.Ordinal))
            .ToList();
        if (others.Count > 0) text += " " + Loc.Format("DeleteConfirmShared", string.Join(", ", others));
        return _overlay.ConfirmAsync(Loc.Get("DeleteConfirmTitle"), text, Loc.Get("DeleteButton"), destructive: true);
    }

    /// <summary>The transfers of the shown pen by the books they are about; several books may share one file.</summary>
    public IReadOnlyDictionary<string, TransferProgress> ByBook(IReadOnlyList<TransferProgress> transfers)
    {
        var books = new Dictionary<string, TransferProgress>(StringComparer.Ordinal);
        foreach (var transfer in transfers.Where(t => IsShown(t.Job.Pen)))
            foreach (var key in BookKeysOf(transfer.Job))
                books.TryAdd(key, transfer);
        return books;
    }

    private IReadOnlyCollection<string> BookKeysOf(TransferJob job) => job switch
    {
        { Book: { } book } => _bookKeysByContent[PenCatalogMatcher.ContentKey(book)].Append(book.Key).ToHashSet(StringComparer.Ordinal),
        { Target: { } target } => FileNamed(target.FileName)?.CurrentBookKeys ?? [],
        _ => [],
    };

    private PenFileViewModel? FileNamed(string name) =>
        _allFiles.FirstOrDefault(f => string.Equals(f.File.Name, name, StringComparison.OrdinalIgnoreCase));

    private void FindBooksInQueue()
    {
        var pending = PendingHere().ToList();
        _comingBookKeys = pending.Where(j => j.Book is not null).SelectMany(BookKeysOf).ToHashSet(StringComparer.Ordinal);
        var removed = pending.Where(j => j.Target is not null)
            .Select(j => FileNamed(j.Target!.FileName)).OfType<PenFileViewModel>().ToHashSet();
        _removingBookKeys = removed.SelectMany(f => f.CurrentBookKeys)
            .Where(key => FilesOf(key).All(removed.Contains)).ToHashSet(StringComparer.Ordinal);
    }

    public bool ReplacesOlder(Core.Catalog.Book book) =>
        Check(book) == UploadAvailability.OlderOnPen && _replaceable.ContainsKey(book.Key);

    /// <summary>Uploads the book; when an older version is on the pen, it is replaced (backed up, then removed).</summary>
    public void Upload(Core.Catalog.Book book)
    {
        var availability = Check(book);
        if (availability is not (UploadAvailability.Ready or UploadAvailability.OlderOnPen) || SelectedPen is not { } pen)
            return;
        var replaces = availability == UploadAvailability.OlderOnPen && _replaceable.TryGetValue(book.Key, out var old)
            ? old.Select(f => new PenFileRef(f.Name, book.Title, f.Size)).ToList()
            : null;
        _transfers.Enqueue(book, pen, replaces);
    }

    /// <summary>No transfer waits or runs, so nothing needs the backups right now.</summary>
    public bool IsIdle => _transfers.Pending.Count == 0;

    public bool NeedsBackup(BackupEntry backup) => _transfers.NeedsBackup(backup.Id);

    /// <summary>A pen is selected, so a backup can be written to it.</summary>
    public bool CanRestore => SelectedPen is not null;

    /// <summary>It is known what is on the pen under the name of the backup, and nothing is happening to that.</summary>
    public bool CanRestoreNow(BackupEntry backup) =>
        SelectedPen is { } pen && HasContent && IsLoaded && !BusyFiles.Contains(backup.FileName) && !_transfers.IsFilePending(backup.FileName, pen);

    /// <summary>
    /// Writes the backup to the pen. What is on that sticker now, or another version of the book, makes way for it and gets a
    /// backup, too. The short name of a song may belong to another song now; then the restored one gets a new name.
    /// </summary>
    public void Restore(BackupEntry backup)
    {
        if (SelectedPen is not { } pen || !CanRestoreNow(backup)) return;
        var sound = Sounds.FirstOrDefault(s => string.Equals(s.Path, backup.FileName, StringComparison.OrdinalIgnoreCase));
        if (sound is { Sticker: null } && sound.Size != backup.Size)
        {
            var name = Core.Sounds.PenSounds.MusicName(backup.Title, Sounds.Select(s => s.Path).Concat(BusyFiles));
            SongRenamed?.Invoke(backup.FileName, name, backup.Size);
            _transfers.EnqueueRestore(pen, backup, newFileName: name);
            return;
        }
        PenFileRef? there = FileNamed(backup.FileName) is { } row ? new PenFileRef(row.File.Name, row.Title, row.File.Size)
            : sound is not null ? new PenFileRef(sound.Path, TitleOfSound?.Invoke(sound) ?? sound.Path, sound.Size)
            : null;
        _transfers.EnqueueRestore(pen, backup, there is null ? null : [there]);
    }

    [RelayCommand]
    private void ShowBackups()
    {
        if (_overlay.IsOpen) return; // it could be a recording that is not saved yet
        _backups.Prune();
        _overlay.ShowPanel(_backupsPanel ??= new BackupsViewModel(_backups, this, _overlay, _covers));
    }

    /// <summary>A backup only remembers the title and the file name; the catalogs may still know the book.</summary>
    internal string? CoverUrlOf(BackupEntry backup)
    {
        var books = _catalog.LoadedCatalogs.SelectMany(c => c.Books).Where(b => b.CoverUrl is not null).ToList();
        return (books.FirstOrDefault(b => b.Title == backup.Title)
                ?? books.FirstOrDefault(b => b.Files.Any(f => f.FileName.Equals(backup.FileName, StringComparison.OrdinalIgnoreCase)))
                // "Atlas and others (2)": several books share the file.
                ?? books.FirstOrDefault(b => backup.Title.StartsWith(b.Title + " ", StringComparison.Ordinal)))?.CoverUrl;
    }

    bool IPenFileActions.CanDelete(PenFileViewModel row) =>
        SelectedPen is { } pen && ShowsFiles && !_transfers.IsFilePending(row.File.Name, pen);

    async Task IPenFileActions.DeleteAsync(PenFileViewModel row)
    {
        if (SelectedPen is not { } pen) return;
        if (!await ConfirmDeleteAsync(row.Title, row.CurrentBooks.FirstOrDefault(), [row])) return;
        if (!IsShown(pen)) return; // switched or unplugged while the dialog was open
        _transfers.EnqueueDelete(pen, new PenFileRef(row.File.Name, row.Title, row.File.Size), row.File.Size);
    }

    bool IPenFileActions.CanUpdate(PenFileViewModel row) =>
        row.OlderBook is { } book && Check(book) == UploadAvailability.OlderOnPen;

    void IPenFileActions.Update(PenFileViewModel row)
    {
        if (row.OlderBook is { } book) Upload(book);
    }

    private void HandleCatalogChanged()
    {
        // The matches name books of the catalog shown before; until the new ones are known the rows of the new
        // catalog say "checking" instead of a wrong "not on pen". A mere refresh keeps them, so nothing blinks.
        var shown = (_catalog.SelectedSource, _catalog.Current is not null);
        if (shown != _matchedCatalog)
        {
            _matchedCatalog = shown;
            ForgetMatches();
        }
        _bookKeysByContent = _catalog.LoadedCatalogs.SelectMany(c => c.Books).ToLookup(PenCatalogMatcher.ContentKey, b => b.Key);
        RaiseChanged();
        StartMatching();
    }

    private void ForgetMatches()
    {
        _matchedPen = null;
        _currentBookKeys = new(StringComparer.Ordinal);
        _olderBookKeys = new(StringComparer.Ordinal);
        _replaceable = new Dictionary<string, IReadOnlyList<PenFile>>();
    }

    private void RaiseChanged()
    {
        FindBooksInQueue();
        Changed?.Invoke(this, EventArgs.Empty);
        EjectCommand.NotifyCanExecuteChanged();
        foreach (var row in _allFiles) row.RefreshActions();
    }

    private void HandleJobChanged(TransferJob job)
    {
        var shownPen = IsShown(job.Pen);
        if (shownPen) ForgetFailedEject();
        // The writer verified the file, so the book is on the pen now; no need to wait for the rematch.
        if (shownPen && job is { State: TransferState.Done, Book: not null } && _matchedPen == job.Pen.Connection)
        {
            _currentBookKeys.UnionWith(BookKeysOf(job));
            _olderBookKeys.ExceptWith(BookKeysOf(job));
        }
        if (shownPen && job is { State: TransferState.Done, Target: { } target } && FileNamed(target.FileName) is { } gone)
            foreach (var key in gone.CurrentBookKeys)
                if (FilesOf(key).All(f => f == gone)) _currentBookKeys.Remove(key);
        var reads = shownPen && job is { IsFinished: true, HasChangedPen: true };
        if (reads && FileOf(job) is { } changed) _changedFiles.Add(changed);
        RaiseChanged();
        if (reads) _ = LoadAsync(SelectedPen!); // shows the new content and its match
    }

    /// <summary>Whether this system can eject a pen from the app at all.</summary>
    public bool HasEject => _ejector is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CardText), nameof(CardName))]
    [NotifyCanExecuteChangedFor(nameof(EjectCommand))]
    public partial bool IsEjecting { get; private set; }

    [RelayCommand(CanExecute = nameof(CanEject))]
    private async Task EjectAsync()
    {
        if (_ejector is null || SelectedPen is not { } pen) return;
        CancelMatching(); // an open file would keep the pen busy
        _ejectFailed = null;
        _ejecting = pen.Connection;
        IsEjecting = true;
        if (BeforeEject is { } release) await release();
        var ejected = await _ejector.EjectAsync(pen.Root);
        // Another pen may have been picked meanwhile, or taken its place because the system was the first to notice.
        _ejected = ejected && (SelectedPen is null || IsShown(pen));
        if (ejected) await _watcher.CheckNowAsync();
        var isThere = _watcher.Current.Any(p => p.Connection == pen.Connection);
        _ejectFailed = isThere && !ejected ? pen.Connection : null;
        IsEjecting = false;
        if (!isThere) return;
        _ejected = false; // it is still there, whatever the system says
        StartMatching();
    }

    private bool CanEject() =>
        _ejector is not null && SelectedPen is not null && State == PenPanelState.Loaded && !IsEjecting && IsIdle;

    /// <summary>Shows the updates and deletions on the rows of their files.</summary>
    public void ShowProgress(IReadOnlyList<TransferProgress> transfers)
    {
        var shown = transfers.Where(t => IsShown(t.Job.Pen)).ToList();
        foreach (var row in _allFiles)
        {
            var its = shown.Find(t => t.Job switch
            {
                { Book: { } book } => row.OlderBook?.Key == book.Key,
                { Target: { } target } => string.Equals(row.File.Name, target.FileName, StringComparison.OrdinalIgnoreCase),
                _ => false,
            });
            row.ShowProgress(its?.Text, its?.Percent ?? 0);
        }
    }

    /// <summary>One line about the pen for its card in the sidebar.</summary>
    public string CardText =>
        IsEjecting && (SelectedPen is null || SelectedPen.Connection == _ejecting) ? Loc.Get("PenEjecting")
        : SelectedPen is { } pen && pen.Connection == _ejectFailed ? Loc.Get("PenEjectFailed")
        : State switch
        {
            PenPanelState.Loaded => Loc.Get("PenConnected"),
            PenPanelState.Loading when ShowsFiles => Loc.Get("PenConnected"),
            PenPanelState.Loading => Loc.Get("PenLoading"),
            _ => Message ?? "",
        };

    /// <summary>The same for a screen reader, which does not see that the word belongs to the pen.</summary>
    public string? CardName => CardText == Loc.Get("PenConnected") ? Loc.Get("A11yPenConnected") : null;

    /// <summary>Number of books on the pen, for the sidebar; empty without a pen.</summary>
    public string CountText => _allFiles.Count > 0 ? _allFiles.Count.ToString(Loc.Culture) : "";

    partial void OnStateChanged(PenPanelState value)
    {
        RaiseChanged();
        ApplyFilter();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMultiplePens))]
    public partial IReadOnlyList<PenDrive> Pens { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PenTitle), nameof(CanRestore), nameof(PickedPen), nameof(CardText), nameof(CardName))]
    [NotifyCanExecuteChangedFor(nameof(RefreshCommand))]
    public partial PenDrive? SelectedPen { get; private set; }

    /// <summary>For the picker: it empties itself for a moment whenever the list of the pens changes.</summary>
    public PenDrive? PickedPen
    {
        get => SelectedPen;
        set { if (value is not null) SelectedPen = value; }
    }

    [ObservableProperty]
    public partial IReadOnlyList<PenFileViewModel> Files { get; private set; } = [];

    /// <summary>The row selected in the list; target of the Delete and Ctrl+U keys.</summary>
    [ObservableProperty]
    public partial PenFileViewModel? SelectedFile { get; set; }

    /// <summary>Delete on the selected row: same as the context menu item (asks first).</summary>
    [RelayCommand]
    private Task DeleteSelectedAsync() =>
        SelectedFile?.DeleteCommand is { } cmd && cmd.CanExecute(null) ? cmd.ExecuteAsync(null) : Task.CompletedTask;

    /// <summary>Ctrl+U on the selected row: replace an older version with the current one.</summary>
    [RelayCommand]
    private void UpdateSelected()
    {
        if (SelectedFile is { HasUpdate: true, UpdateCommand: var cmd } && cmd.CanExecute(null)) cmd.Execute(null);
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLoading), nameof(IsLoaded), nameof(IsSettled), nameof(ShowsFiles), nameof(CardText), nameof(CardName))]
    [NotifyCanExecuteChangedFor(nameof(RefreshCommand))]
    public partial PenPanelState State { get; private set; } = PenPanelState.NoPen;

    /// <summary>Centered message for the empty, disconnected and error states.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage), nameof(CardText), nameof(CardName))]
    public partial string? Message { get; private set; } = Loc.Get("PenNotConnected");

    [ObservableProperty]
    public partial string CapacityText { get; private set; } = "";

    [ObservableProperty]
    public partial double UsedPercent { get; private set; }

    [ObservableProperty]
    public partial string StatusText { get; private set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSettled))]
    public partial bool IsMatching { get; private set; }

    public bool HasMultiplePens => Pens.Count > 1;
    public bool IsLoading => State == PenPanelState.Loading;
    public bool IsLoaded => State == PenPanelState.Loaded;
    /// <summary>The status says the last word about the pen for now.</summary>
    public bool IsSettled => IsLoaded && !IsMatching;

    /// <summary>The list stays on screen while the same pen is read again.</summary>
    public bool ShowsFiles => IsLoaded || (IsLoading && _allFiles.Count > 0 && _filesOf == SelectedPen?.Connection);
    public bool HasMessage => Message is not null;

    [ObservableProperty]
    public partial string SearchQuery { get; set; } = "";

    /// <summary>Clickable labels above the list (shown once the pen content is matched).</summary>
    public FilterChips Chips { get; } = new(
        (BadgeKind.Current, "MatchCurrent"),
        (BadgeKind.Older, "MatchOlder"),
        (BadgeKind.Unknown, "MatchUnknown"),
        (BadgeKind.Duplicate, "MatchDuplicate"));

    [ObservableProperty]
    public partial bool HasChips { get; private set; }

    /// <summary>The pen has books, but none matches the search and the selected labels.</summary>
    [ObservableProperty]
    public partial bool HasNoResults { get; private set; }

    partial void OnSearchQueryChanged(string value) => ApplyFilter();

    /// <summary>Shows the files matching the search and the selected labels; the search survives switching pens.</summary>
    private void ApplyFilter()
    {
        var (rows, hasLabels) = Chips.Apply(_allFiles,
            f => string.IsNullOrWhiteSpace(SearchQuery) || SearchText.Matches(f.SearchKey, SearchQuery),
            f => f.Badge);
        if (!rows.SequenceEqual(Files)) Files = rows;
        HasChips = hasLabels;
        OnPropertyChanged(nameof(CountText));
        HasNoResults = State == PenPanelState.Loaded && _allFiles.Count > 0 && rows.Count == 0;
        UpdateStatusText();
    }

    private MatchProgress _matchProgress;

    /// <summary>Follows <see cref="StatusText"/> on the screen, but changes too often to be read out.</summary>
    public string MatchProgressText => _matchProgress.Total == 0 ? "" : "· " + Loc.Format("MatchVerifying", _matchProgress.Done, _matchProgress.Total);

    private void ShowMatchProgress(MatchProgress progress)
    {
        _matchProgress = progress;
        OnPropertyChanged(nameof(MatchProgressText));
    }

    private void SetStatus(Func<string> status)
    {
        _status = status;
        UpdateStatusText();
    }

    private void UpdateStatusText()
    {
        var status = _status();
        StatusText = Files.Count < _allFiles.Count && status.Length > 0
            ? $"{Loc.Format("BooksFiltered", Files.Count, _allFiles.Count)} · {status}"
            : status;
    }

    private void SetMessage(string? key)
    {
        _messageKey = key;
        Message = key is null ? null : Loc.Get(key);
    }

    /// <summary>Rebuilds the composed texts after a language change; the pen is not read again.</summary>
    public void RefreshTexts()
    {
        SetMessage(_messageKey);
        if (_content is not null) UpdateCapacity(_content);
        foreach (var row in _allFiles) row.RefreshTexts();
        Chips.RefreshTexts();
        UpdateStatusText();
        OnPropertyChanged(nameof(MatchProgressText));
        OnPropertyChanged(nameof(CardText));
        OnPropertyChanged(nameof(CardName));
        _backupsPanel?.RefreshTexts();
    }

    private void UpdateCapacity(PenContent content)
    {
        var culture = Loc.Culture;
        CapacityText = Loc.Format("PenFreeSpace",
            SizeFormat.Auto(content.FreeBytes, culture), SizeFormat.Auto(content.TotalBytes, culture));
        UsedPercent = content.TotalBytes > 0 ? 100.0 * content.UsedBytes / content.TotalBytes : 0;
    }

    /// <summary>Number and size of the books, and whether a firmware update waits on the pen.</summary>
    private static string ContentStatus(PenContent content)
    {
        var status = Loc.Format("PenFilesSummary", content.Files.Count,
            SizeFormat.Auto(content.BooksBytes, Loc.Culture));
        return content.UpdateFilePresent ? $"{status} · {Loc.Get("PenUpdatePending")}" : status;
    }
    public string PenTitle => SelectedPen?.DisplayName ?? "";

    private void HandlePensChanged(IReadOnlyList<PenDrive> pens)
    {
        Pens = pens;
        // Keep the current pen selected if it is still connected, otherwise pick the first one (or none).
        SelectedPen = pens.FirstOrDefault(p => p.Connection == SelectedPen?.Connection) ?? pens.FirstOrDefault();
        OnPropertyChanged(nameof(PickedPen)); // the picker has forgotten it, also when it is still the same one
    }

    partial void OnSelectedPenChanged(PenDrive? oldValue, PenDrive? newValue)
    {
        var isAnother = oldValue?.Connection != newValue?.Connection;
        if (isAnother)
        {
            ForgetMatches();
            _prefixReader.Clear();
        }
        RaiseChanged();
        if (isAnother && newValue is not null) ContentChanged?.Invoke(this, EventArgs.Empty);
        if (newValue is null)
        {
            ShowNoPen();
            return;
        }
        _ejected = false;
        if (oldValue?.Key != newValue.Key || State is PenPanelState.NoPen or PenPanelState.Error)
            _ = LoadAsync(newValue);
    }

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private Task RefreshAsync()
    {
        ForgetFailedEject();
        _prefixReader.Clear(); // whoever asks for it wants the pen to be really read
        return SelectedPen is { } pen ? LoadAsync(pen) : Task.CompletedTask;
    }

    /// <summary>The user went on with the pen, so it is not to be unplugged now.</summary>
    private void ForgetFailedEject()
    {
        if (_ejectFailed is null) return;
        _ejectFailed = null;
        OnPropertyChanged(nameof(CardText));
        OnPropertyChanged(nameof(CardName));
    }

    private bool CanRefresh() => SelectedPen is not null && State != PenPanelState.Loading;

    private async Task LoadAsync(PenDrive pen)
    {
        var version = ++_loadVersion;
        CancelMatching();
        State = PenPanelState.Loading;
        SetMessage(null);
        SetStatus(() => Loc.Get("PenLoading"));

        try
        {
            var content = await PenContentReader.ReadAsync(pen);
            if (version != _loadVersion) return; // a newer load or a disconnect superseded this one

            _content = content;
            _changedFiles.Clear();
            var comparer = StringComparer.Create(CultureInfo.GetCultureInfo("cs-CZ"), ignoreCase: true);
            // Unchanged files keep their row with its title and cover, so that a reload after a transfer does not blink.
            var known = _filesOf == pen.Connection ? _allFiles.ToDictionary(f => f.File) : [];
            _allFiles = content.Files.OrderBy(f => f.Name, comparer)
                .Select(f => known.GetValueOrDefault(f) ?? new PenFileViewModel(f, _covers, this)).ToList();
            _filesOf = pen.Connection;
            ContentChanged?.Invoke(this, EventArgs.Empty);
            ContentRead?.Invoke(pen, content);

            UpdateCapacity(content);
            SetMessage(_allFiles.Count == 0 ? "PenNoBooks" : null);
            State = PenPanelState.Loaded;
            SetStatus(() => ContentStatus(content));
            ApplyFilter();

            StartMatching();
            _ = ReadSpaceAgainAsync(pen, content);
        }
        catch (PenUnavailableException)
        {
            if (version != _loadVersion) return;
            ShowDisconnected();
        }
    }

    /// <summary>macOS needs a moment to count the room of a file that has just been deleted.</summary>
    private async Task ReadSpaceAgainAsync(PenDrive pen, PenContent content)
    {
        await Task.Delay(TimeSpan.FromSeconds(3));
        if (!ReferenceEquals(_content, content)) return; // read again, or the pen is gone
        var (total, free) = await Task.Run(() => PenContentReader.ReadSpace(pen));
        if (!ReferenceEquals(_content, content) || free == content.FreeBytes) return;
        _content = content with { TotalBytes = total, FreeBytes = free };
        UpdateCapacity(_content);
    }

    /// <summary>Pairs the listed files with the catalog in the background; rows are updated when it finishes.</summary>
    private void StartMatching()
    {
        CancelMatching();
        var catalogs = _catalog.LoadedCatalogs;
        if (State != PenPanelState.Loaded || _content is null || SelectedPen is null || catalogs.Count == 0)
            return;
        _ = MatchAsync(SelectedPen, _content, catalogs, _loadVersion);
    }

    private async Task MatchAsync(PenDrive pen, PenContent content,
        IReadOnlyList<Core.Catalog.BookCatalog> catalogs, int version)
    {
        var cts = _matchCts = new CancellationTokenSource();
        ShowMatchProgress(default);
        IsMatching = true;
        var progress = new Progress<MatchProgress>(p =>
        {
            if (!cts.IsCancellationRequested) ShowMatchProgress(p);
        });

        try
        {
            var isComplete = catalogs.Count == _catalog.Sources.Count;
            var matches = await Task.Run(() =>
                PenCatalogMatcher.MatchAsync(pen.Root, content, catalogs, _prefixReader, progress, cts.Token, isComplete));
            if (version != _loadVersion || cts.IsCancellationRequested) return;

            var byName = matches.ToDictionary(m => m.File.Name, StringComparer.Ordinal);
            foreach (var row in _allFiles)
                if (byName.TryGetValue(row.File.Name, out var match)) row.Apply(match);

            _currentBookKeys = matches.Where(m => m.Kind == MatchKind.Current)
                .SelectMany(m => m.Books).Select(b => b.Key).ToHashSet(StringComparer.Ordinal);
            _olderBookKeys = matches.Where(m => m.Kind == MatchKind.Older)
                .SelectMany(m => m.Books).Select(b => b.Key)
                .Where(key => !_currentBookKeys.Contains(key)).ToHashSet(StringComparer.Ordinal);
            _replaceable = PenCatalogMatcher.ReplaceableOlderFiles(matches);
            _matchedPen = pen.Connection;
            RaiseChanged();

            SetStatus(() => $"{ContentStatus(content)} · {Summary(matches)}");
            ApplyFilter(); // rows now have labels and titles to search
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer load, a catalog change or a disconnect.
        }
        catch (PenUnavailableException)
        {
            if (version == _loadVersion) ShowDisconnected();
        }
        finally
        {
            if (ReferenceEquals(_matchCts, cts)) IsMatching = false;
        }
    }

    private static string Summary(IReadOnlyList<PenFileMatch> matches)
    {
        var current = matches.Count(m => m.Kind == MatchKind.Current && !m.Duplicate);
        var older = matches.Count(m => m.Kind == MatchKind.Older && !m.Duplicate);
        var unknown = matches.Count(m => m.Kind == MatchKind.Unknown && !m.Duplicate);
        var duplicates = matches.Count(m => m.Duplicate);
        var text = Loc.Format("PenMatchSummary", current, older, unknown);
        return duplicates > 0 ? $"{text} · {Loc.Format("PenMatchDuplicates", duplicates)}" : text;
    }

    private void CancelMatching()
    {
        _matchCts?.Cancel();
        _matchCts = null;
        IsMatching = false;
    }

    private void ShowDisconnected()
    {
        CancelMatching();
        ForgetMatches();
        _content = null;
        _changedFiles.Clear();
        _allFiles = [];
        SetStatus(() => "");
        ApplyFilter();
        SetMessage("PenDisconnected");
        State = PenPanelState.Error;
        ContentChanged?.Invoke(this, EventArgs.Empty);
        // The pen most likely vanished; let the watcher notice without waiting for the next tick.
        _ = _watcher.CheckNowAsync();
    }

    private void ShowNoPen()
    {
        _loadVersion++;
        CancelMatching();
        ForgetMatches();
        _content = null;
        _changedFiles.Clear();
        _allFiles = [];
        CapacityText = "";
        UsedPercent = 0;
        SetStatus(() => "");
        ApplyFilter();
        // While it is being ejected, its absence means that it worked, whoever is the first to notice.
        SetMessage(_ejected || IsEjecting ? "PenEjected" : "PenNotConnected");
        State = PenPanelState.NoPen;
        ContentChanged?.Invoke(this, EventArgs.Empty);
    }
}
