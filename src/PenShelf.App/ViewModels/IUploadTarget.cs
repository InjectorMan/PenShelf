using PenShelf.Core.Catalog;

namespace PenShelf.App.ViewModels;

public enum UploadAvailability
{
    /// <summary>No pen selected, or its content is not loaded yet.</summary>
    NoPen,
    /// <summary>The pen is connected but its content has not been matched with the catalog yet.</summary>
    Checking,
    AlreadyOnPen,
    Queued,
    /// <summary>The book is on the pen and its deletion waits or runs.</summary>
    Removing,
    /// <summary>Only an older version of the book is on the pen; uploading is allowed.</summary>
    OlderOnPen,
    Ready,
}

/// <summary>Where the catalog's "Upload to pen" goes: the pen selected in the right panel.</summary>
public interface IUploadTarget
{
    /// <summary>Raised on the UI thread whenever the answer of <see cref="Check"/> may have changed.</summary>
    event EventHandler? Changed;

    string? TargetName { get; }
    UploadAvailability Check(Book book);

    /// <summary>Whether uploading the book also replaces its older version on the pen (an update).</summary>
    bool ReplacesOlder(Book book);

    void Upload(Book book);

    /// <summary>Stops the running or waiting upload or deletion of the book.</summary>
    void Cancel(Book book);

    /// <summary>Asks and then deletes the book from the pen; its file is backed up first.</summary>
    Task DeleteAsync(Book book);
}

/// <summary>
/// Breaks the construction cycle between the catalog (needs the target) and the pen panel (needs the catalog):
/// the catalog gets the proxy, the pen panel is plugged in afterwards.
/// </summary>
public sealed class UploadTargetProxy : IUploadTarget
{
    private IUploadTarget? _inner;

    public event EventHandler? Changed;

    public IUploadTarget? Inner
    {
        get => _inner;
        set
        {
            if (_inner is not null) _inner.Changed -= Forward;
            _inner = value;
            if (_inner is not null) _inner.Changed += Forward;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    public string? TargetName => _inner?.TargetName;
    public UploadAvailability Check(Book book) => _inner?.Check(book) ?? UploadAvailability.NoPen;
    public bool ReplacesOlder(Book book) => _inner?.ReplacesOlder(book) == true;
    public void Upload(Book book) => _inner?.Upload(book);
    public void Cancel(Book book) => _inner?.Cancel(book);
    public Task DeleteAsync(Book book) => _inner?.DeleteAsync(book) ?? Task.CompletedTask;

    private void Forward(object? sender, EventArgs e) => Changed?.Invoke(this, e);
}
