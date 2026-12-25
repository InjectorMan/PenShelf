using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PenShelf.Core.Settings;

namespace PenShelf.App.ViewModels;

/// <summary>What the main part of the window shows; picked in the sidebar.</summary>
public enum AppPage
{
    Library,
    Pen,
    Sounds,
}

/// <param name="textScale">Text size set in the system, 1 is 100 %; the window starts with it until the user zooms.</param>
public sealed partial class MainWindowViewModel(
    CatalogViewModel catalog, PenViewModel pen, TransferBarViewModel transfers, OverlayHost overlay,
    LanguageViewModel language, CatalogPickerViewModel catalogPicker, UpdateViewModel update, Action showAbout,
    LeavingViewModel leaving, SoundsViewModel? sounds, UserSettingsStore settings, double textScale)
    : ObservableObject
{
    public CatalogViewModel Catalog { get; } = catalog;
    public LanguageViewModel Language { get; } = language;
    public CatalogPickerViewModel CatalogPicker { get; } = catalogPicker;
    public UpdateViewModel Update { get; } = update;
    public PenViewModel Pen { get; } = pen;
    /// <summary>The user's own sounds; null where the system has no tools for them.</summary>
    public SoundsViewModel? Sounds { get; } = sounds;
    public bool HasSounds => Sounds is not null;
    public TransferBarViewModel Transfers { get; } = transfers;
    public OverlayHost Overlay { get; } = overlay;
    public LeavingViewModel Leaving { get; } = leaving;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLibrary), nameof(IsPenPage), nameof(IsSoundsPage))]
    public partial AppPage Page { get; set; } = AppPage.Library;

    // Two-way for the radio buttons of the sidebar: the one being unchecked must not clear the page.
    public bool IsLibrary
    {
        get => Page == AppPage.Library;
        set { if (value) Page = AppPage.Library; }
    }

    public bool IsPenPage
    {
        get => Page == AppPage.Pen;
        set { if (value) Page = AppPage.Pen; }
    }

    public bool IsSoundsPage
    {
        get => Page == AppPage.Sounds;
        set { if (value) Page = AppPage.Sounds; }
    }

    [RelayCommand(CanExecute = nameof(HasSounds))]
    private void ShowSounds() => Page = AppPage.Sounds;

    [RelayCommand]
    private void ShowLibrary() => Page = AppPage.Library;

    [RelayCommand]
    private void ShowPen() => Page = AppPage.Pen;

    /// <summary>The page with the sounds, with the microphone ready. Never throws away a panel that is open.</summary>
    [RelayCommand(CanExecute = nameof(HasSounds))]
    private void NewSound()
    {
        if (Sounds is not { } sounds || Overlay.IsOpen) return;
        Page = AppPage.Sounds;
        if (sounds.AddCommand.CanExecute(null)) sounds.AddCommand.Execute(null);
    }

    /// <summary>Plays or stops the sound selected on its page, like the space bar there.</summary>
    [RelayCommand(CanExecute = nameof(HasSounds))]
    private void PlaySound()
    {
        if (IsSoundsPage && Sounds?.PlaySelectedCommand is { } play && play.CanExecute(null)) play.Execute(null);
    }

    /// <summary>A new sound from a file; also instead of the microphone, when that is just being offered.</summary>
    [RelayCommand(CanExecute = nameof(HasSounds))]
    private void SoundFromFile()
    {
        if (Overlay is { HasDialog: false, Panel: SoundRecorderViewModel recorder })
        {
            if (recorder.PickCommand.CanExecute(null)) recorder.PickCommand.Execute(null);
            return;
        }
        if (Sounds is not { } sounds || Overlay.IsOpen) return;
        Page = AppPage.Sounds;
        if (sounds.AddFileCommand.CanExecute(null)) sounds.AddFileCommand.Execute(null);
    }

    /// <summary>Opens the panel with the version, the update check and the way to report a problem.</summary>
    [RelayCommand]
    private void About() => showAbout();

    /// <summary>The zoom levels Ctrl+plus and Ctrl+minus step through, up to 200 % (WCAG 1.4.4 Resize Text).</summary>
    public static IReadOnlyList<double> ZoomSteps { get; } = [1.0, 1.1, 1.25, 1.5, 1.75, 2.0];

    /// <summary>Scale of the whole window content; 1 is 100 %.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ZoomInCommand), nameof(ZoomOutCommand))]
    public partial double Zoom { get; set; } = SnapZoom(settings.Load().Zoom ?? textScale);

    /// <summary>Remembers the choice; the size of the system is not one, so that the window follows it when it changes.</summary>
    private void PickZoom(double zoom)
    {
        Zoom = zoom;
        settings.Save(settings.Load() with { Zoom = zoom == SnapZoom(textScale) ? null : zoom });
    }

    /// <summary>The nearest zoom step at or below <paramref name="scale"/>, e.g. for the system text size.</summary>
    public static double SnapZoom(double scale) =>
        ZoomSteps.LastOrDefault(z => z <= scale + 0.001, ZoomSteps[0]);

    [RelayCommand(CanExecute = nameof(CanZoomIn))]
    private void ZoomIn() => PickZoom(ZoomSteps.First(z => z > Zoom + 0.001));

    private bool CanZoomIn() => Zoom < ZoomSteps[^1] - 0.001;

    [RelayCommand(CanExecute = nameof(CanZoomOut))]
    private void ZoomOut() => PickZoom(ZoomSteps.Last(z => z < Zoom - 0.001));

    private bool CanZoomOut() => Zoom > ZoomSteps[0] + 0.001;

    [RelayCommand]
    private void ZoomReset() => PickZoom(1.0);

    /// <summary>
    /// After a language change: the texts the view models compose (statuses, rows, labels). Texts bound with
    /// {loc:Tr} update by themselves.
    /// </summary>
    public void RefreshTexts()
    {
        Catalog.RefreshTexts();
        CatalogPicker.RefreshTexts();
        Pen.RefreshTexts();
        Sounds?.RefreshTexts();
        Transfers.RefreshTexts();
        Update.RefreshTexts();
        (Overlay.Panel as ILocalizedPanel)?.RefreshTexts();
        if (Language.Selected != Localization.Loc.Current) Language.Selected = Localization.Loc.Current;
    }

    /// <summary>F5: reloads the catalog and the pen content, whichever can be reloaded right now.</summary>
    [RelayCommand]
    private void RefreshAll()
    {
        if (Catalog.RefreshCommand.CanExecute(null)) Catalog.RefreshCommand.Execute(null);
        if (Pen.RefreshCommand.CanExecute(null)) Pen.RefreshCommand.Execute(null);
    }

    /// <summary>⌘R in the menu bar, which gets the key before the backups do: there it restores the selected one.</summary>
    [RelayCommand]
    private void RefreshOrRestore()
    {
        if (Overlay is { HasDialog: false, Panel: BackupsViewModel backups }) backups.RestoreSelectedCommand.Execute(null);
        else RefreshAll();
    }
}
