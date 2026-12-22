using CommunityToolkit.Mvvm.ComponentModel;
using PenShelf.App.Localization;

namespace PenShelf.App.ViewModels;

/// <summary>State label shown on a row; the catalog uses the first four, the pen panel the last four.</summary>
public enum BadgeKind
{
    NotOnPen,
    OlderOnPen,
    OnPen,
    Queued,
    Current,
    Older,
    Unknown,
    Duplicate,
}

/// <summary>A clickable label above a list: shows how many rows carry it and filters the list when selected.</summary>
public sealed partial class FilterChipViewModel : ObservableObject
{
    private readonly string _resourceKey;
    private string _label;

    public FilterChipViewModel(BadgeKind kind, string resourceKey)
    {
        Kind = kind;
        _resourceKey = resourceKey;
        _label = Loc.Get(resourceKey);
    }

    public BadgeKind Kind { get; }

    /// <summary>Raised when the user turns the label on or off.</summary>
    public event EventHandler? SelectionChanged;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Text), nameof(IsVisible), nameof(AccessibleName))]
    public partial int Count { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Text), nameof(IsVisible))]
    public partial bool IsSelected { get; set; }

    public string Text => IsSelected ? $"✓ {_label} {Count}" : $"{_label} {Count}";

    /// <summary>Name for screen readers: without the check mark, the toggle state is announced separately.</summary>
    public string AccessibleName => $"{_label} {Count}";

    /// <summary>Labels without rows are hidden, unless selected (so the user can turn them off again).</summary>
    public bool IsVisible => Count > 0 || IsSelected;

    // One flag per color class, the same classes as the row badges (see Styles/Badges.axaml).
    public bool IsMissing => Kind == BadgeKind.NotOnPen;
    public bool IsOlder => Kind is BadgeKind.OlderOnPen or BadgeKind.Older;
    public bool IsCurrent => Kind is BadgeKind.OnPen or BadgeKind.Current;
    public bool IsQueued => Kind == BadgeKind.Queued;
    public bool IsUnknown => Kind == BadgeKind.Unknown;
    public bool IsDuplicate => Kind == BadgeKind.Duplicate;

    public void SetCount(int count) => Count = count;

    /// <summary>Reads the label again after a language change.</summary>
    public void RefreshTexts()
    {
        _label = Loc.Get(_resourceKey);
        OnPropertyChanged(nameof(Text));
        OnPropertyChanged(nameof(AccessibleName));
    }

    partial void OnIsSelectedChanged(bool value) => SelectionChanged?.Invoke(this, EventArgs.Empty);
}

/// <summary>The labels of one list and the filtering rule they imply.</summary>
public sealed class FilterChips
{
    public FilterChips(params (BadgeKind Kind, string ResourceKey)[] chips)
    {
        Items = chips.Select(c => new FilterChipViewModel(c.Kind, c.ResourceKey)).ToList();
        foreach (var chip in Items) chip.SelectionChanged += (_, _) => SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    public IReadOnlyList<FilterChipViewModel> Items { get; }

    public event EventHandler? SelectionChanged;

    /// <summary>Reads the labels again after a language change.</summary>
    public void RefreshTexts()
    {
        foreach (var chip in Items) chip.RefreshTexts();
    }

    /// <summary>
    /// Filters the rows by the search and the selected labels, and updates the label counts (rows matching the search).
    /// Without any labelled row (no pen matched yet) the label filter is off, so a disconnected pen never leaves
    /// an empty list; the selection is kept for when the labels come back.
    /// </summary>
    /// <param name="heldAs">
    /// A second label some rows are still listed under, although it is not their current one: a book being updated
    /// stays among the older ones until it is done.
    /// </param>
    /// <returns>The rows to show, and whether the labels should be shown at all.</returns>
    public (List<T> Rows, bool HasLabels) Apply<T>(IReadOnlyList<T> all, Func<T, bool> matchesSearch,
        Func<T, BadgeKind?> badgeOf, Func<T, BadgeKind?>? heldAs = null)
    {
        var hasLabels = all.Any(r => badgeOf(r) is not null);
        var searched = all.Where(matchesSearch).ToList();

        var counts = new Dictionary<BadgeKind, int>();
        foreach (var row in searched)
            if (badgeOf(row) is { } kind)
                counts[kind] = counts.GetValueOrDefault(kind) + 1;
        foreach (var chip in Items) chip.SetCount(counts.GetValueOrDefault(chip.Kind));

        var selected = Items.Where(c => c.IsSelected).Select(c => c.Kind).ToHashSet();
        if (!hasLabels || selected.Count == 0) return (searched, hasLabels);
        return (searched.Where(r => IsSelected(badgeOf(r)) || IsSelected(heldAs?.Invoke(r))).ToList(), hasLabels);

        bool IsSelected(BadgeKind? kind) => kind is { } k && selected.Contains(k);
    }

    /// <summary>Whether the selected labels hide rows with this one.</summary>
    public bool Hides(BadgeKind? kind) => Items.Any(c => c.IsSelected) && !Items.Any(c => c.IsSelected && c.Kind == kind);
}
