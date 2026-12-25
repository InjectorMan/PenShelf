using PenShelf.App.Services;

namespace PenShelf.App.UiTests.Fakes;

/// <summary>Records the ejected pens; <see cref="OnEject"/> plays what the system does with the disk.</summary>
public sealed class FakeEjector : IPenEjector
{
    public List<string> Ejected { get; } = [];

    /// <summary>Returns whether the pen could be ejected.</summary>
    public Func<string, bool> OnEject { get; set; } = _ => true;

    /// <summary>The system takes this long to answer.</summary>
    public Task Delay { get; set; } = Task.CompletedTask;

    public async Task<bool> EjectAsync(string root)
    {
        Ejected.Add(root);
        await Delay;
        return OnEject(root);
    }
}
