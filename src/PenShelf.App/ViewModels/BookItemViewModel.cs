using System.Globalization;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PenShelf.App.Localization;
using PenShelf.App.Services;
using PenShelf.Core;
using PenShelf.Core.Catalog;
using PenShelf.Core.Images;

namespace PenShelf.App.ViewModels;

public sealed partial class BookItemViewModel : ObservableObject, ILazyCover
{
    private readonly CoverCache _covers;
    private readonly IUrlLauncher _launcher;
    private readonly IUploadTarget _uploadTarget;
    private bool _coverWanted;
    /// <summary>The answer of the upload target at the last refresh.</summary>
    private UploadAvailability _state;
    /// <summary>At the last refresh the book could take the place of an older version.</summary>
    private bool _replaces;
    private bool _hasProgress;

    public BookItemViewModel(Book book, CoverCache covers, IUrlLauncher launcher, IUploadTarget uploadTarget)
    {
        Book = book;
        _covers = covers;
        _launcher = launcher;
        _uploadTarget = uploadTarget;

        Details = FormatDetails(book);
        SearchKey = SearchText.Normalize(string.Join(' ',
            new[] { book.Title, book.Number }.Concat(book.Files.Select(f => f.FileName))));
        _state = uploadTarget.Check(book);
        _replaces = CanReplaceOlder;
    }

    public Book Book { get; }
    public string Title => Book.Title;
    public string Details { get; private set; }
    public string SearchKey { get; }
    public bool HasCover => Book.CoverUrl is not null;

    [ObservableProperty]
    public partial Bitmap? Cover { get; private set; }

    /// <summary>Loads the cover when the card comes near the visible part of the list and lets it go when it leaves.</summary>
    public void ShowCover(bool near)
    {
        if (near == _coverWanted || Book.CoverUrl is not { } url) return;
        _coverWanted = near;
        if (near) _ = LoadCoverAsync(url);
        else Cover = null;
    }

    /// <summary>The computer is online again: gets the cover that could not be downloaded before.</summary>
    public void RetryCover()
    {
        if (_coverWanted && Cover is null && Book.CoverUrl is { } url) _ = LoadCoverAsync(url);
    }

    [RelayCommand(CanExecute = nameof(CanOpenPage))]
    private Task OpenPageAsync() => _launcher.OpenAsync(Book.PageUrl);

    private bool CanOpenPage() => UrlPolicy.IsAllowed(Book.PageUrl);

    /// <summary>Context menu text; says why uploading is not possible when it is disabled.</summary>
    public string UploadHeader => _uploadTarget.Check(Book) switch
    {
        UploadAvailability.OlderOnPen when _uploadTarget.ReplacesOlder(Book) =>
            Loc.Format("UpdateOnPen", _uploadTarget.TargetName),
        // An older version is there, but it cannot be told apart from another book: upload only, keep the old file.
        UploadAvailability.Ready or UploadAvailability.OlderOnPen => Loc.Format("UploadToPen", _uploadTarget.TargetName),
        UploadAvailability.AlreadyOnPen => Loc.Get("UploadAlreadyOnPen"),
        UploadAvailability.Queued => Loc.Get("UploadQueued"),
        UploadAvailability.Removing => Loc.Get("UploadRemoving"),
        UploadAvailability.Checking => Loc.Get("UploadChecking"),
        _ => Loc.Get("UploadNoPen"),
    };

    [RelayCommand(CanExecute = nameof(CanUpload))]
    private void Upload() => _uploadTarget.Upload(Book);

    private bool CanUpload() => _uploadTarget.Check(Book) is UploadAvailability.Ready or UploadAvailability.OlderOnPen;

    /// <summary>Badge telling whether the selected pen has this book; null without a matched pen.</summary>
    public string? PenBadgeText => _uploadTarget.Check(Book) switch
    {
        UploadAvailability.Ready => Loc.Get("BadgeNotOnPen"),
        UploadAvailability.OlderOnPen => Loc.Get(CanReplaceOlder ? "BadgeOlderOnPen" : "BadgeMaybeOlderOnPen"),
        UploadAvailability.AlreadyOnPen => Loc.Get("BadgeOnPen"),
        UploadAvailability.Queued or UploadAvailability.Removing => Loc.Get("BadgeQueued"),
        _ => null,
    };

    public bool HasPenBadge => PenBadgeText is not null;

    /// <summary>
    /// What a screen reader announces for the row: title, details and the pen state. No percentage, because it would read the
    /// card again with every change of it.
    /// </summary>
    public string AccessibleName => AccessibleText.Join(Title, Details,
        !IsTransferring ? PenBadgeText : Loc.Get(_state == UploadAvailability.Removing ? "UploadRemoving" : "BadgeTransferring"));

    /// <summary>Label of the row for filtering; null while no pen is matched.</summary>
    public BadgeKind? Badge => _uploadTarget.Check(Book) switch
    {
        UploadAvailability.Ready => BadgeKind.NotOnPen,
        UploadAvailability.OlderOnPen => BadgeKind.OlderOnPen,
        UploadAvailability.AlreadyOnPen => BadgeKind.OnPen,
        UploadAvailability.Queued or UploadAvailability.Removing => BadgeKind.Queued,
        _ => null,
    };
    /// <summary>
    /// The pen does not have the book, or it is not sure which book the older file is; that one stays where it is then.
    /// </summary>
    public bool OffersUpload => CanUpload() && !CanReplaceOlder && !IsDone;
    public bool OffersUpdate => CanReplaceOlder && !IsDone;
    public bool IsOnPen => _uploadTarget.Check(Book) == UploadAvailability.AlreadyOnPen && !IsDone;
    /// <summary>Waiting for its turn; the running transfer shows its progress instead.</summary>
    public bool IsQueued => IsPending && !_hasProgress;

    private bool IsPending => IsBusy(_uploadTarget.Check(Book));

    private static bool IsBusy(UploadAvailability state) => state is UploadAvailability.Queued or UploadAvailability.Removing;

    /// <summary>Asks and deletes the book from the pen.</summary>
    [RelayCommand(CanExecute = nameof(CanRemove))]
    private Task RemoveAsync() => _uploadTarget.DeleteAsync(Book);

    private bool CanRemove() => _uploadTarget.Check(Book) == UploadAvailability.AlreadyOnPen;

    public string RemoveName => Loc.Format("A11yDeleteBook", Title);

    /// <summary>The pen has an older version that an upload replaces (an ambiguous one would only be added).</summary>
    public bool CanReplaceOlder => _uploadTarget.ReplacesOlder(Book);

    /// <summary>Names of the card buttons for screen readers; their short texts do not say which book they mean.</summary>
    public string UploadName => Loc.Format("A11yUploadBook", Title);
    public string UpdateName => Loc.Format("A11yUpdateBook", Title);

    // ---- the transfer, shown on the card itself ----

    public bool IsTransferring => IsPending && _hasProgress;

    [ObservableProperty] public partial double Progress { get; private set; }
    [ObservableProperty] public partial string ProgressText { get; private set; } = "";

    public void ShowProgress(double percent, string text)
    {
        Progress = percent;
        ProgressText = text;
        SetHasProgress(true);
    }

    public void HideProgress() => SetHasProgress(false);

    private void SetHasProgress(bool value)
    {
        if (_hasProgress == value) return;
        _hasProgress = value;
        OnPropertyChanged(nameof(IsTransferring));
        OnPropertyChanged(nameof(IsQueued));
        OnPropertyChanged(nameof(AccessibleName));
    }

    [RelayCommand]
    private void Cancel() => _uploadTarget.Cancel(Book);

    public string CancelName => Loc.Format("A11yCancelBook", Title);

    /// <summary>
    /// The label the book had when its transfer was ordered. The filter keeps the card under it until the transfer
    /// is over, so that the card does not disappear in the moment its button is pressed.
    /// </summary>
    public BadgeKind? HeldBadge { get; private set; }

    /// <summary>"Updated", "Uploaded" or "Removed", for a moment after the transfer.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDone), nameof(IsOnPen), nameof(OffersUpload), nameof(OffersUpdate))]
    public partial string? DoneText { get; private set; }

    public bool IsDone => DoneText is not null;

    /// <summary>The card fades out, because the filter does not include its new state.</summary>
    [ObservableProperty] public partial bool IsLeaving { get; private set; }

    /// <summary>Changes whenever a new transfer starts or the card is released; an older farewell then stops.</summary>
    public int Version { get; private set; }

    private string _doneKey = "CardUploaded";
    private string _uploadedKey = "CardUploaded";

    public void ShowDone() => DoneText = Loc.Get(_doneKey);
    public void Leave() => IsLeaving = true;

    /// <summary>From now on the card is listed only under its current label.</summary>
    public void Release()
    {
        Version++;
        HeldBadge = null;
    }

    /// <summary>Back to the plain look; called after <see cref="Release"/>, when a leaving card is gone already.</summary>
    public void ResetLook()
    {
        DoneText = null;
        IsLeaving = false;
    }

    /// <summary>Called by the catalog when the selected pen, its content or the transfer queue changed.</summary>
    /// <returns>True when the transfer of the book has just finished and the card should say so.</returns>
    public bool RefreshUploadState()
    {
        var (before, replaced) = (_state, _replaces);
        _state = _uploadTarget.Check(Book);
        _replaces = CanReplaceOlder;
        string? done = null;
        if (IsBusy(_state))
        {
            if (!IsBusy(before)) Hold(before, replaced);
        }
        else if (IsBusy(before))
        {
            done = (before, _state) switch
            {
                (UploadAvailability.Queued, UploadAvailability.AlreadyOnPen) => _uploadedKey,
                (UploadAvailability.Removing, UploadAvailability.Ready or UploadAvailability.OlderOnPen) => "CardRemoved",
                _ => null,
            };
            if (done is null) Release(); // canceled, failed or the pen is gone
        }
        else if (_state == UploadAvailability.AlreadyOnPen
                 && before is (UploadAvailability.OlderOnPen or UploadAvailability.Ready))
        {
            // The same file came with another book, e.g. the bundle of this one with the pen.
            Hold(before, replaced);
            done = _uploadedKey;
        }
        else if (_state is UploadAvailability.NoPen or UploadAvailability.Checking && HeldBadge is not null)
        {
            Release();
            ResetLook();
        }
        if (done is not null) _doneKey = done;

        OnPropertyChanged(nameof(UploadHeader));
        OnPropertyChanged(nameof(PenBadgeText));
        OnPropertyChanged(nameof(HasPenBadge));
        OnPropertyChanged(nameof(AccessibleName));
        OnPropertyChanged(nameof(OffersUpload));
        OnPropertyChanged(nameof(OffersUpdate));
        OnPropertyChanged(nameof(IsOnPen));
        OnPropertyChanged(nameof(IsQueued));
        OnPropertyChanged(nameof(IsTransferring));
        UploadCommand.NotifyCanExecuteChanged();
        RemoveCommand.NotifyCanExecuteChanged();
        return done is not null;
    }

    private void Hold(UploadAvailability state, bool replaces)
    {
        Release();
        ResetLook();
        _uploadedKey = replaces ? "CardUpdated" : "CardUploaded";
        HeldBadge = state switch
        {
            UploadAvailability.OlderOnPen => BadgeKind.OlderOnPen,
            UploadAvailability.AlreadyOnPen => BadgeKind.OnPen,
            _ => BadgeKind.NotOnPen,
        };
    }

    /// <summary>Called by the catalog after a language change: the texts and the size format follow it.</summary>
    public void RefreshTexts()
    {
        Details = FormatDetails(Book);
        OnPropertyChanged(nameof(Details));
        OnPropertyChanged(nameof(UploadName));
        OnPropertyChanged(nameof(UpdateName));
        OnPropertyChanged(nameof(CancelName));
        OnPropertyChanged(nameof(RemoveName));
        RefreshUploadState();
    }

    private static string FormatDetails(Book book)
    {
        var size = SizeFormat.Rounded(book.TotalSize, Loc.Culture);
        return book.Number is null ? size : $"{Loc.Format("BookNumber", book.Number)} · {size}";
    }

    private async Task LoadCoverAsync(string url)
    {
        // Awaited on the UI thread (layout calls ShowCover there), so the property can be set directly.
        var cover = await CoverLoader.LoadAsync(_covers, url, CoverLoader.CardWidth);
        if (_coverWanted) Cover = cover;
    }
}
