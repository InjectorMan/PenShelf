using System.Globalization;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PenShelf.App.Localization;
using PenShelf.Core;
using PenShelf.Core.Catalog;
using PenShelf.Core.Images;
using PenShelf.Core.Matching;
using PenShelf.Core.Pen;

namespace PenShelf.App.ViewModels;

/// <summary>What a pen row's context menu does; implemented by the pen panel.</summary>
public interface IPenFileActions
{
    bool CanDelete(PenFileViewModel row);
    Task DeleteAsync(PenFileViewModel row);
    bool CanUpdate(PenFileViewModel row);
    void Update(PenFileViewModel row);
}

public sealed partial class PenFileViewModel : ObservableObject
{
    private static readonly StringComparer CzechTitles =
        StringComparer.Create(CultureInfo.GetCultureInfo("cs-CZ"), ignoreCase: true);

    private readonly CoverCache _covers;
    private readonly IPenFileActions? _actions;
    private string _sizeAndDate;
    private PenFileMatch? _match;
    private string? _coverUrl;
    private Bitmap? _cover;
    private bool _coverRequested;
    private bool _largeLoading;

    public PenFileViewModel(PenFile file, CoverCache covers, IPenFileActions? actions = null)
    {
        File = file;
        _covers = covers;
        _actions = actions;
        _sizeAndDate = FormatSizeAndDate(file);
        Title = file.Name;
        Details = _sizeAndDate;
        SearchKey = SearchText.Normalize(file.Name);
        StatusText = Loc.Get("MatchPending");
    }

    public PenFile File { get; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(AccessibleName))] public partial string Title { get; private set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(AccessibleName))] public partial string Details { get; private set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(AccessibleName))] public partial string StatusText { get; private set; }

    /// <summary>What a screen reader announces for the row: title, details and the match state.</summary>
    public string AccessibleName => AccessibleText.Join(Title, Details, StatusText);

    // One flag per state so that XAML can switch the badge style with Classes.xxx bindings.
    [ObservableProperty] public partial bool IsPending { get; private set; } = true;
    [ObservableProperty] public partial bool IsCurrent { get; private set; }
    [ObservableProperty] public partial bool IsOlder { get; private set; }
    [ObservableProperty] public partial bool IsUnknown { get; private set; }
    [ObservableProperty] public partial bool IsDuplicate { get; private set; }

    public MatchKind? Kind { get; private set; }

    /// <summary>
    /// The catalog book this file is an older version of (the first of several entries with the same files);
    /// null when not older or ambiguous.
    /// </summary>
    public Book? OlderBook { get; private set; }

    /// <summary>Books whose current version this file is; several when they share it.</summary>
    public IReadOnlyList<string> CurrentBookKeys { get; private set; } = [];

    /// <summary>Name of the row's delete button for screen readers.</summary>
    public string DeleteName => Loc.Format("A11yDeleteBook", Title);

    [RelayCommand(CanExecute = nameof(CanDelete))]
    private Task DeleteAsync() => _actions?.DeleteAsync(this) ?? Task.CompletedTask;

    private bool CanDelete() => _actions?.CanDelete(this) == true;

    [RelayCommand(CanExecute = nameof(CanUpdate))]
    private void Update() => _actions?.Update(this);

    private bool CanUpdate() => _actions?.CanUpdate(this) == true;

    /// <summary>The update item is only offered for an unambiguous older version.</summary>
    public bool HasUpdate => OlderBook is not null;

    /// <summary>Progress of the update that replaces this file; null while none runs.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTransferring), nameof(OffersUpdate))]
    public partial string? ProgressText { get; private set; }

    [ObservableProperty] public partial double Progress { get; private set; }

    public bool IsTransferring => ProgressText is not null;
    public bool OffersUpdate => HasUpdate && !IsTransferring;

    public void ShowProgress(string? text, double percent)
    {
        ProgressText = text;
        if (text is not null) Progress = percent;
    }

    /// <summary>Name of the row's update button for screen readers.</summary>
    public string UpdateName => Loc.Format("A11yUpdateBook", Title);

    /// <summary>Called by the pen panel when the queue or the pen changed.</summary>
    public void RefreshActions()
    {
        DeleteCommand.NotifyCanExecuteChanged();
        UpdateCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Normalized file name, plus the paired books' titles and numbers once matched.</summary>
    public string SearchKey { get; private set; }

    /// <summary>Label of the row for filtering; null until the file is matched.</summary>
    public BadgeKind? Badge { get; private set; }

    public Bitmap? Cover
    {
        get
        {
            if (!_coverRequested && _coverUrl is { } url)
            {
                _coverRequested = true;
                _ = LoadCoverAsync(url);
            }
            return _cover;
        }
    }

    /// <summary>True once the file is paired with a catalog book that has a cover.</summary>
    public bool HasCover => _coverUrl is not null;

    /// <summary>Hover preview, same behavior as in the catalog panel (see <see cref="BookItemViewModel.LargeCover"/>).</summary>
    public Bitmap? LargeCover
    {
        get
        {
            if (_coverUrl is not { } url) return null;
            if (CoverLoader.TryGetLarge(url) is { } large) return large;
            if (!_largeLoading)
            {
                _largeLoading = true;
                _ = LoadLargeCoverAsync(url);
            }
            return Cover;
        }
    }

    /// <summary>Called by the pen panel after a language change: the texts and the size and date formats follow it.</summary>
    public void RefreshTexts()
    {
        _sizeAndDate = FormatSizeAndDate(File);
        if (_match is { } match)
        {
            ApplyTexts(match);
        }
        else
        {
            Details = _sizeAndDate;
            StatusText = Loc.Get("MatchPending");
        }
    }

    private static string FormatSizeAndDate(PenFile file) =>
        string.Format(Loc.Culture, "{0} · {1:d}",
            SizeFormat.Rounded(file.Size, Loc.Culture), file.LastWriteTime.LocalDateTime);

    public void Apply(PenFileMatch match)
    {
        _match = match;
        Kind = match.Kind;
        CurrentBookKeys = match.Kind == MatchKind.Current ? match.Books.Select(b => b.Key).ToList() : [];
        var books = match.Books.OrderBy(b => b.Title, CzechTitles).ToList();
        OlderBook = match.Kind == MatchKind.Older && PenCatalogMatcher.IsSingleContent(books) ? books[0] : null;
        OnPropertyChanged(nameof(HasUpdate));
        OnPropertyChanged(nameof(OffersUpdate));
        ApplyTexts(match);

        SearchKey = SearchText.Normalize(string.Join(' ',
            new[] { File.Name }.Concat(books.SelectMany(b => new[] { b.Title, b.Number }))));
        Badge = match.Duplicate ? BadgeKind.Duplicate : match.Kind switch
        {
            MatchKind.Current => BadgeKind.Current,
            MatchKind.Older => BadgeKind.Older,
            _ => BadgeKind.Unknown,
        };

        IsPending = false;
        IsDuplicate = match.Duplicate;
        IsCurrent = !match.Duplicate && match.Kind == MatchKind.Current;
        IsOlder = !match.Duplicate && match.Kind == MatchKind.Older;
        IsUnknown = !match.Duplicate && match.Kind == MatchKind.Unknown;

        var coverUrl = books.Count > 0 ? books[0].CoverUrl : null;
        if (coverUrl != _coverUrl)
        {
            _coverUrl = coverUrl;
            _cover = null;
            _coverRequested = false;
            OnPropertyChanged(nameof(Cover));
            OnPropertyChanged(nameof(HasCover));
            OnPropertyChanged(nameof(LargeCover));
        }
    }

    /// <summary>The composed texts of a matched row; also rebuilt after a language change.</summary>
    private void ApplyTexts(PenFileMatch match)
    {
        var books = match.Books.OrderBy(b => b.Title, CzechTitles).ToList();
        Title = match.Kind switch
        {
            MatchKind.Current when books.Count > 1 => Loc.Format("MatchAndMore", books[0].Title, books.Count - 1),
            MatchKind.Older when books.Count > 1 && OlderBook is not null =>
                Loc.Format("MatchAndMore", books[0].Title, books.Count - 1),
            MatchKind.Current or MatchKind.Older when books.Count == 1 => books[0].Title,
            MatchKind.Older => Loc.Format("MatchMaybe", string.Join(" / ", books.Select(b => b.Title))),
            _ => File.Name,
        };
        Details = Title == File.Name ? _sizeAndDate : $"{File.Name} · {_sizeAndDate}";
        StatusText = Loc.Get(match.IsUnreadable ? "MatchUnreadable" : match.Duplicate ? "MatchDuplicate" : match.Kind switch
        {
            MatchKind.Current => "MatchCurrent",
            MatchKind.Older => "MatchOlder",
            _ => "MatchUnknown",
        });
        OnPropertyChanged(nameof(UpdateName));
        OnPropertyChanged(nameof(DeleteName));
    }

    private async Task LoadLargeCoverAsync(string url)
    {
        try
        {
            if (await CoverLoader.LoadLargeAsync(_covers, url) is not null && url == _coverUrl)
                OnPropertyChanged(nameof(LargeCover));
        }
        finally
        {
            _largeLoading = false;
        }
    }

    private async Task LoadCoverAsync(string url)
    {
        var bitmap = await CoverLoader.LoadAsync(_covers, url);
        if (url != _coverUrl) return;
        if (bitmap is null)
        {
            _coverRequested = false; // offline perhaps: tried again when the row comes into view the next time
            return;
        }
        _cover = bitmap;
        OnPropertyChanged(nameof(Cover));
    }
}
