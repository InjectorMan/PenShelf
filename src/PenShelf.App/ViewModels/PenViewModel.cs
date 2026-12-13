using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PenShelf.App.Localization;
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
    private BackupsViewModel? _backupsPanel;
    private readonly IPrefixReader _prefixReader = new FilePrefixReader();
    private int _loadVersion;
    private PenContent? _content;
    private CancellationTokenSource? _matchCts;
    private HashSet<string> _currentBookKeys = new(StringComparer.Ordinal);
    private HashSet<string> _olderBookKeys = new(StringComparer.Ordinal);
    /// <summary>Older files an update of the book replaces (see <see cref="PenCatalogMatcher.ReplaceableOlderFiles"/>).</summary>
    private IReadOnlyDictionary<string, IReadOnlyList<PenFile>> _replaceable =
        new Dictionary<string, IReadOnlyList<PenFile>>();
    private List<PenFileViewModel> _allFiles = [];
    /// <summary>Builds the status line; kept as a function so a language change can rebuild it.</summary>
    private Func<string> _status = () => "";
    private string? _messageKey = "PenNotConnected";

    /// <summary>
    /// Root of the pen whose content has been matched; the book sets above belong to it. Kept while the same pen
    /// reloads or rematches, so the catalog marks do not blink.
    /// </summary>
    private string? _matchedRoot;

    /// <summary>The shown catalog the matches were made for, and whether it was loaded then.</summary>
    private (Core.Catalog.CatalogSource Source, bool Loaded) _matchedCatalog;

    public PenViewModel(PenWatcher watcher, CatalogViewModel catalog, CoverCache covers, TransferQueue transfers,
        BackupStore backups, OverlayHost overlay)
    {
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
            if (job.State == TransferState.Queued || job.IsFinished)
                Dispatcher.UIThread.Post(() => HandleJobChanged(job));
        };
    }

    /// <inheritdoc />
    public event EventHandler? Changed;

    public string? TargetName => SelectedPen?.DisplayName;

    public UploadAvailability Check(Core.Catalog.Book book)
    {
        if (SelectedPen is not { } pen) return UploadAvailability.NoPen;
        if (_matchedRoot != pen.Root) return UploadAvailability.Checking;
        if (_transfers.IsPending(book.Key, pen.Root)) return UploadAvailability.Queued;
        if (_currentBookKeys.Contains(book.Key)) return UploadAvailability.AlreadyOnPen;
        return _olderBookKeys.Contains(book.Key) ? UploadAvailability.OlderOnPen : UploadAvailability.Ready;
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
            ? old.Select(f => new PenFileRef(f.Name, book.Title)).ToList()
            : null;
        _transfers.Enqueue(book, pen, replaces);
    }

    /// <summary>A pen is selected, so a backup can be written to it.</summary>
    public bool CanRestore => SelectedPen is not null;

    public void Restore(BackupEntry backup)
    {
        if (SelectedPen is { } pen) _transfers.EnqueueRestore(pen, backup);
    }

    [RelayCommand]
    private void ShowBackups()
    {
        _backups.Prune();
        _overlay.ShowPanel(_backupsPanel ??= new BackupsViewModel(_backups, this, _overlay));
    }

    bool IPenFileActions.CanDelete(PenFileViewModel row) =>
        SelectedPen is { } pen && State == PenPanelState.Loaded && !_transfers.IsFilePending(row.File.Name, pen.Root);

    async Task IPenFileActions.DeleteAsync(PenFileViewModel row)
    {
        if (SelectedPen is not { } pen) return;
        var text = Loc.Format("DeleteConfirmText", row.Title, row.File.Name);
        if (!await _overlay.ConfirmAsync(Loc.Get("DeleteConfirmTitle"), text, Loc.Get("DeleteButton"))) return;
        if (SelectedPen?.Root != pen.Root) return; // the pen was switched or unplugged while the dialog was open
        _transfers.EnqueueDelete(pen, new PenFileRef(row.File.Name, row.Title), row.File.Size);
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
            RaiseChanged();
        }
        StartMatching();
    }

    private void ForgetMatches()
    {
        _matchedRoot = null;
        _currentBookKeys = new(StringComparer.Ordinal);
        _olderBookKeys = new(StringComparer.Ordinal);
        _replaceable = new Dictionary<string, IReadOnlyList<PenFile>>();
    }

    private void RaiseChanged()
    {
        Changed?.Invoke(this, EventArgs.Empty);
        foreach (var row in _allFiles) row.RefreshActions();
    }

    private void HandleJobChanged(TransferJob job)
    {
        var shownPen = SelectedPen?.Root == job.Pen.Root;
        // The writer verified the file, so the book is on the pen now; no need to wait for the rematch.
        if (shownPen && job is { State: TransferState.Done, Book: { } book } && _matchedRoot == job.Pen.Root)
        {
            _currentBookKeys.Add(book.Key);
            _olderBookKeys.Remove(book.Key);
        }
        RaiseChanged();
        // Show the new content (and its match) once files were written to or removed from the displayed pen;
        // a failed update may have removed and restored files as well.
        var penChanged = job.State == TransferState.Done && !job.AlreadyPresent || job.Backups.Count > 0;
        if (shownPen && job.IsFinished && penChanged) _ = LoadAsync(SelectedPen!);
    }

    partial void OnStateChanged(PenPanelState value)
    {
        RaiseChanged();
        ApplyFilter();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMultiplePens))]
    public partial IReadOnlyList<PenDrive> Pens { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PenTitle), nameof(CanRestore))]
    [NotifyCanExecuteChangedFor(nameof(RefreshCommand))]
    public partial PenDrive? SelectedPen { get; set; }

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
    [NotifyPropertyChangedFor(nameof(IsLoading), nameof(IsLoaded))]
    [NotifyCanExecuteChangedFor(nameof(RefreshCommand))]
    public partial PenPanelState State { get; private set; } = PenPanelState.NoPen;

    /// <summary>Centered message for the empty, disconnected and error states.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    public partial string? Message { get; private set; } = Loc.Get("PenNotConnected");

    [ObservableProperty]
    public partial string CapacityText { get; private set; } = "";

    [ObservableProperty]
    public partial double UsedPercent { get; private set; }

    [ObservableProperty]
    public partial string StatusText { get; private set; } = "";

    [ObservableProperty]
    public partial bool IsMatching { get; private set; }

    public bool HasMultiplePens => Pens.Count > 1;
    public bool IsLoading => State == PenPanelState.Loading;
    public bool IsLoaded => State == PenPanelState.Loaded;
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
        HasNoResults = State == PenPanelState.Loaded && _allFiles.Count > 0 && rows.Count == 0;
        UpdateStatusText();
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
        SelectedPen = pens.FirstOrDefault(p => p.Root == SelectedPen?.Root) ?? pens.FirstOrDefault();
    }

    partial void OnSelectedPenChanged(PenDrive? oldValue, PenDrive? newValue)
    {
        if (oldValue?.Root != newValue?.Root) ForgetMatches();
        RaiseChanged();
        if (newValue is null)
        {
            ShowNoPen();
            return;
        }
        if (oldValue?.Key != newValue.Key || State is PenPanelState.NoPen or PenPanelState.Error)
            _ = LoadAsync(newValue);
    }

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private Task RefreshAsync() => SelectedPen is { } pen ? LoadAsync(pen) : Task.CompletedTask;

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
            var comparer = StringComparer.Create(CultureInfo.GetCultureInfo("cs-CZ"), ignoreCase: true);
            _allFiles = content.Files.OrderBy(f => f.Name, comparer).Select(f => new PenFileViewModel(f, _covers, this)).ToList();

            UpdateCapacity(content);
            SetMessage(_allFiles.Count == 0 ? "PenNoBooks" : null);
            State = PenPanelState.Loaded;
            SetStatus(() => ContentStatus(content));
            ApplyFilter();

            StartMatching();
        }
        catch (PenUnavailableException)
        {
            if (version != _loadVersion) return;
            ShowDisconnected();
        }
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
        IsMatching = true;
        var progress = new Progress<MatchProgress>(p =>
        {
            if (!cts.IsCancellationRequested)
                SetStatus(() => $"{ContentStatus(content)} · {Loc.Format("MatchVerifying", p.Done, p.Total)}");
        });

        try
        {
            var matches = await Task.Run(() =>
                PenCatalogMatcher.MatchAsync(pen.Root, content, catalogs, _prefixReader, progress, cts.Token));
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
            _matchedRoot = pen.Root;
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
        _allFiles = [];
        SetStatus(() => "");
        ApplyFilter();
        SetMessage("PenDisconnected");
        State = PenPanelState.Error;
        // The pen most likely vanished; let the watcher notice without waiting for the next tick.
        _ = _watcher.CheckNowAsync();
    }

    private void ShowNoPen()
    {
        _loadVersion++;
        CancelMatching();
        ForgetMatches();
        _content = null;
        _allFiles = [];
        CapacityText = "";
        UsedPercent = 0;
        SetStatus(() => "");
        ApplyFilter();
        SetMessage("PenNotConnected");
        State = PenPanelState.NoPen;
    }
}
