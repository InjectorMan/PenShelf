using System.Globalization;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PenShelf.App.Localization;
using PenShelf.App.Services;
using PenShelf.Core;
using PenShelf.Core.Catalog;
using PenShelf.Core.Images;

namespace PenShelf.App.ViewModels;

public sealed partial class CatalogViewModel : ObservableObject
{
    /// <summary>A catalog the user can pick and what is known about it now.</summary>
    private sealed class Entry(CatalogClient client)
    {
        public CatalogClient Client { get; } = client;
        public BookCatalog? Catalog { get; set; }
        public bool Offline { get; set; }
        /// <summary>The last refresh failed and there is no saved copy either.</summary>
        public bool Failed { get; set; }
    }

    private readonly IReadOnlyList<Entry> _entries;
    private Entry _selected;
    private int _refreshVersion;
    private readonly CoverCache _covers;
    private readonly IUrlLauncher _launcher;
    private readonly IUploadTarget _uploadTarget;

    public CatalogViewModel(IReadOnlyList<CatalogClient> clients, CatalogSource selected, CoverCache covers,
        IUrlLauncher launcher, IUploadTarget uploadTarget)
    {
        _entries = clients.Select(c => new Entry(c)).ToList();
        _selected = _entries.First(e => e.Client.Source == selected);
        _covers = covers;
        _launcher = launcher;
        _uploadTarget = uploadTarget;
        Chips = new FilterChips(
            (BadgeKind.NotOnPen, "BadgeNotOnPen"),
            (BadgeKind.OlderOnPen, "BadgeOlderOnPen"),
            (BadgeKind.OnPen, "BadgeOnPen"),
            (BadgeKind.Queued, "BadgeQueued"));
        Chips.SelectionChanged += (_, _) => ApplyFilter();
        // One subscription for all rows (rows are recreated when the catalog changes, so they must not subscribe).
        uploadTarget.Changed += (_, _) =>
        {
            foreach (var row in _all) row.RefreshUploadState();
            ApplyFilter(); // labels changed: counts and the label filter
        };
    }

    /// <summary>Clickable labels above the list (shown once the selected pen is matched).</summary>
    public FilterChips Chips { get; }

    /// <summary>The "?" button in the panel header; the main window owns the report and sets it once.</summary>
    public ICommand? ReportProblemCommand { get; set; }

    [ObservableProperty]
    public partial bool HasChips { get; private set; }

    private List<BookItemViewModel> _all = [];
    private BookCatalog? _catalog;
    /// <summary>Whose rows are in the list; null before the first one.</summary>
    private Entry? _shown;

    [ObservableProperty]
    public partial IReadOnlyList<BookItemViewModel> Books { get; private set; } = [];

    [ObservableProperty]
    public partial string SearchQuery { get; set; } = "";

    [ObservableProperty]
    public partial string StatusText { get; private set; } = Loc.Get("StatusLoading");

    [ObservableProperty]
    public partial string? ErrorText { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshCommand))]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    public partial BookItemViewModel? SelectedBook { get; set; }

    /// <summary>Enter on the selected row: same action as the context menu item.</summary>
    [RelayCommand]
    private Task OpenSelectedPageAsync() =>
        SelectedBook?.OpenPageCommand is { } cmd && cmd.CanExecute(null) ? cmd.ExecuteAsync(null) : Task.CompletedTask;

    /// <summary>Ctrl+U on the selected row: upload (or update) it, same as the context menu item.</summary>
    [RelayCommand]
    private void UploadSelected()
    {
        if (SelectedBook?.UploadCommand is { } cmd && cmd.CanExecute(null)) cmd.Execute(null);
    }

    public bool HasNoResults => _all.Count > 0 && Books.Count == 0;

    /// <summary>The catalog currently shown, or null before its first successful load.</summary>
    public BookCatalog? Current => _catalog;

    public IReadOnlyList<CatalogSource> Sources => _entries.Select(e => e.Client.Source).ToList();

    public CatalogSource SelectedSource => _selected.Client.Source;

    /// <summary>Every catalog loaded so far, the shown one first; the pen files are paired with all of them.</summary>
    public IReadOnlyList<BookCatalog> LoadedCatalogs =>
        new[] { _selected }.Concat(_entries.Where(e => e != _selected))
            .Select(e => e.Catalog).OfType<BookCatalog>().ToList();

    /// <summary>Raised on the UI thread when another catalog is shown or the content of any loaded catalog changed.</summary>
    public event EventHandler? CatalogChanged;

    /// <summary>Shows the saved catalog immediately, then refreshes all of them from the internet.</summary>
    public async Task InitializeAsync()
    {
        foreach (var entry in _entries) entry.Catalog ??= await entry.Client.LoadCachedAsync();
        ShowSelected();
        await RefreshAsync();
    }

    /// <summary>Shows another catalog: its saved copy at once, then the refreshed one.</summary>
    public async Task SelectAsync(CatalogSource source)
    {
        var entry = _entries.First(e => e.Client.Source == source);
        if (entry == _selected) return;
        _selected = entry;
        SelectedBook = null;
        entry.Failed = false; // trying again: show "loading" rather than the last error
        ShowSelected();
        await RefreshSelectedAsync();
    }

    // Gated by IsBusy alone: a slow refresh of a catalog no longer shown must not disable the button.
    [RelayCommand(CanExecute = nameof(CanRefresh), AllowConcurrentExecutions = true)]
    private async Task RefreshAsync()
    {
        var selected = RefreshSelectedAsync();
        // The others are only needed to recognize the pen files; nothing waits for them.
        foreach (var entry in _entries.Where(e => e != _selected).ToList()) _ = RefreshInBackgroundAsync(entry);
        await selected;
    }

    private async Task RefreshSelectedAsync()
    {
        var version = ++_refreshVersion;
        IsBusy = true;
        try
        {
            await RefreshEntryAsync(_selected);
        }
        finally
        {
            // After a switch the progress belongs to the refresh of the new catalog.
            if (version == _refreshVersion) IsBusy = false;
        }
    }

    private async Task RefreshInBackgroundAsync(Entry entry)
    {
        try
        {
            await RefreshEntryAsync(entry);
        }
        catch (ObjectDisposedException)
        {
            // The app is closing.
        }
    }

    private async Task RefreshEntryAsync(Entry entry)
    {
        var result = await entry.Client.RefreshAsync();
        var changed = result.Catalog is not null && result.Catalog.GeneratedAt != entry.Catalog?.GeneratedAt;
        entry.Catalog = result.Catalog ?? entry.Catalog;
        entry.Offline = result.Status is RefreshStatus.Offline or RefreshStatus.Failed;
        entry.Failed = entry.Catalog is null;
        // The user may have switched meanwhile; a late answer must not replace what is shown now.
        if (entry == _selected) ShowSelected();
        else if (changed) CatalogChanged?.Invoke(this, EventArgs.Empty);
    }

    private bool CanRefresh() => !IsBusy;

    partial void OnSearchQueryChanged(string value) => ApplyFilter();

    private void ShowSelected()
    {
        var catalog = _selected.Catalog;
        // GeneratedAt changes whenever the catalog content changes; keep the rows (and their loaded covers) otherwise.
        var changed = _shown != _selected || _catalog?.GeneratedAt != catalog?.GeneratedAt;
        _shown = _selected;
        _catalog = catalog; // even with the same content CheckedAt may be newer
        if (changed)
        {
            var comparer = StringComparer.Create(CultureInfo.GetCultureInfo(SelectedSource.CultureName), ignoreCase: true);
            _all = (catalog?.Books ?? [])
                .OrderBy(b => b.Title, comparer)
                .Select(b => new BookItemViewModel(b, _covers, _launcher, _uploadTarget))
                .ToList();
            CatalogChanged?.Invoke(this, EventArgs.Empty);
        }
        ErrorText = _selected.Failed ? Loc.Get("ErrorNoCatalog") : null;
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var (rows, hasLabels) = Chips.Apply(_all,
            b => string.IsNullOrWhiteSpace(SearchQuery) || SearchText.Matches(b.SearchKey, SearchQuery),
            b => b.Badge);
        // Keep the same list instance when nothing changed, so the selection and scroll position survive refreshes.
        if (!rows.SequenceEqual(Books)) Books = rows;
        HasChips = hasLabels;
        OnPropertyChanged(nameof(HasNoResults));
        UpdateStatus();
    }

    /// <summary>Rebuilds the composed texts after a language change.</summary>
    public void RefreshTexts()
    {
        foreach (var row in _all) row.RefreshTexts();
        Chips.RefreshTexts();
        if (ErrorText is not null) ErrorText = Loc.Get("ErrorNoCatalog");
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        if (_catalog is null)
        {
            StatusText = _selected.Failed ? "" : Loc.Get("StatusLoading");
            return;
        }
        var count = Books.Count == _all.Count
            ? Loc.Format("BooksCount", _all.Count)
            : Loc.Format("BooksFiltered", Books.Count, _all.Count);
        var checkedAt = Loc.Format("CatalogChecked", _catalog.CheckedAt.ToLocalTime().DateTime);
        var state = Loc.Get(_selected.Offline ? "StatusOffline" : "StatusOnline");
        StatusText = $"{count} · {checkedAt} · {state}";
    }
}
