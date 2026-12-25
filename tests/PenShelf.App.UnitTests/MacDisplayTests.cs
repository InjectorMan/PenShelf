using System.Runtime.Versioning;
using Microsoft.Extensions.Logging.Abstractions;
using PenShelf.App.Services;

namespace PenShelf.App.UnitTests;

[SupportedOSPlatform("macos")]
public sealed class MacDisplayTests
{
    public static bool OnMac => OperatingSystem.IsMacOS();

    [Fact(Skip = "Uses the functions of macOS.", SkipUnless = nameof(OnMac))]
    public async Task ADisplayThatIsOn_IsNotWaitedFor()
    {
        Assert.SkipUnless(MacDisplay.IsOn(), "The display sleeps.");
        await Task.Run(() => MacDisplay.WaitUntilOn(NullLogger.Instance)).WaitAsync(TimeSpan.FromSeconds(5));
    }
}
