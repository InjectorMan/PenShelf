using CommunityToolkit.Mvvm.ComponentModel;
using PenShelf.App.Localization;
using PenShelf.Core.Catalog;
using PenShelf.Core.Settings;

namespace PenShelf.App.ViewModels;

/// <summary>A catalog in the picker: a flag and a name in the UI language.</summary>
public sealed class CatalogOption(CatalogSource source) : ObservableObject
{
    public CatalogSource Source { get; } = source;

    public string Name => Source.Id switch
    {
        "cz" => Loc.Get("CatalogCz"),
        "pl" => Loc.Get("CatalogPl"),
        "eu" => Loc.Get("CatalogEu"),
        _ => Source.Id,
    };

    public Uri? FlagUri => Source.Id switch
    {
        "cz" => UiLanguage.FlagAsset("cz.png"),
        "pl" => UiLanguage.FlagAsset("pl.png"),
        "eu" => UiLanguage.FlagAsset("gb.png"),
        _ => null,
    };

    public void RefreshTexts() => OnPropertyChanged(nameof(Name));
}

/// <summary>The catalog picker: shows another catalog at once and remembers it; independent of the UI language.</summary>
public sealed partial class CatalogPickerViewModel : ObservableObject
{
    private readonly CatalogViewModel _catalog;
    private readonly UserSettingsStore _settings;

    public CatalogPickerViewModel(CatalogViewModel catalog, UserSettingsStore settings)
    {
        _catalog = catalog;
        _settings = settings;
        Options = catalog.Sources.Select(s => new CatalogOption(s)).ToList();
        Selected = Options.First(o => o.Source == catalog.SelectedSource);
    }

    public IReadOnlyList<CatalogOption> Options { get; }

    /// <summary>False with a single catalog (PENSHELF_CATALOG_URL).</summary>
    public bool HasChoice => Options.Count > 1;

    [ObservableProperty]
    public partial CatalogOption Selected { get; set; }

    partial void OnSelectedChanged(CatalogOption value)
    {
        // Null while the ComboBox rebuilds its items; the catalog stays as it is.
        if (value is null || value.Source == _catalog.SelectedSource) return;
        _settings.Save(_settings.Load() with { Catalog = value.Source.Id });
        _ = _catalog.SelectAsync(value.Source);
    }

    /// <summary>The names follow the UI language.</summary>
    public void RefreshTexts()
    {
        foreach (var option in Options) option.RefreshTexts();
    }
}
