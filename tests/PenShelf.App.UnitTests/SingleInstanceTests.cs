using System.Runtime.Versioning;

namespace PenShelf.App.UnitTests;

[SupportedOSPlatform("windows")]
public sealed class SingleInstanceTests
{
    public static bool OnWindows => OperatingSystem.IsWindows();

    [Fact(Skip = "Only Windows starts the app twice.", SkipUnless = nameof(OnWindows))]
    public async Task SecondStart_TellsTheFirst_AndTheNextOneIsFirstAgain()
    {
        var name = "PenShelf-test-" + Guid.NewGuid().ToString("N");
        var shown = new SemaphoreSlim(0);
        using (var first = SingleInstance.Create(name))
        {
            Assert.NotNull(first);
            first.OnNextStart(() => shown.Release());
            for (var i = 0; i < 2; i++)
            {
                Assert.Null(SingleInstance.Create(name));
                Assert.True(await shown.WaitAsync(TimeSpan.FromSeconds(10)));
            }
        }
        using var next = SingleInstance.Create(name);
        Assert.NotNull(next);
    }
}
