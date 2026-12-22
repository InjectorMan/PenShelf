using System.Collections.ObjectModel;

namespace PenShelf.App.ViewModels;

/// <summary>
/// The cards shown in the library. Small changes (a book that left the filter) are applied one by one, so the other
/// cards keep their place on screen and can move to the new one; a different selection of books gets a new list.
/// </summary>
public sealed class BookList(IEnumerable<BookItemViewModel> rows) : ObservableCollection<BookItemViewModel>(rows)
{
    private const int MaxSteps = 12;

    /// <returns>False when the lists differ too much; nothing is changed then.</returns>
    public bool TryChangeTo(IReadOnlyList<BookItemViewModel> rows)
    {
        var wanted = rows.ToHashSet();
        var removed = this.Where(r => !wanted.Contains(r)).ToList();
        var shown = this.ToHashSet();
        if (removed.Count + rows.Count(r => !shown.Contains(r)) > MaxSteps) return false;
        // Both keep the order of the catalog; anything else is a new list.
        if (!this.Where(wanted.Contains).SequenceEqual(rows.Where(shown.Contains))) return false;

        foreach (var row in removed) Remove(row);
        for (var i = 0; i < rows.Count; i++)
            if (i >= Count || this[i] != rows[i]) Insert(i, rows[i]);
        return true;
    }
}
