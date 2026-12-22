using PenShelf.App.Services;

namespace PenShelf.App.UiTests.Fakes;

/// <summary>Records the ejected pens; <see cref="OnEject"/> plays what the system does with the disk.</summary>
public sealed class FakeEjector : IPenEjector
{
    public List<string> Ejected { get; } = [];

    /// <summary>Returns whether the pen could be ejected.</summary>
    public Func<string, bool> OnEject { get; set; } = _ => true;

    public Task<bool> EjectAsync(string root)
    {
        Ejected.Add(root);
        return Task.FromResult(OnEject(root));
    }
}
