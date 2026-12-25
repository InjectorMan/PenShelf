using PenShelf.App.Views;

namespace PenShelf.App.UnitTests;

public sealed class WheelStepsTests
{
    /// <summary>Moves by the same distance, one after another.</summary>
    private static int Steps(WheelSteps wheel, double delta, int count, int every, long from = 0) =>
        Enumerable.Range(0, count).Sum(i => wheel.Add(delta, from + i * every));

    [Theory]
    [InlineData(1, 5, 40, 5)] // quick notches
    [InlineData(-1, 3, 400, -3)]
    [InlineData(0.1, 40, 8, 2)] // one swipe over a trackpad (320 ms) is a step or two, not from one end to the other
    [InlineData(0.02, 10, 8, 1)] // a finger that has only touched it
    public void OnWindows(double delta, int count, int every, int steps) =>
        Assert.Equal(steps, Steps(new WheelSteps(hasWholeNotches: true), delta, count, every));

    [Theory]
    [InlineData(0.2, 4, 300, 4)] // slow notches of an ordinary mouse
    [InlineData(-0.02, 3, 300, -3)]
    [InlineData(0.2, 6, 120, 6)]
    [InlineData(1.5, 40, 16, 3)] // a quick swipe over a trackpad (640 ms)
    public void OnAMac(double delta, int count, int every, int steps) =>
        Assert.Equal(steps, Steps(new WheelSteps(hasWholeNotches: false), delta, count, every));

    [Fact]
    public void AMoveBack_IsAStep_ButNotATwitchOfTheFinger()
    {
        var wheel = new WheelSteps(hasWholeNotches: false);
        Assert.Equal(1, wheel.Add(0.3, 0));
        Assert.Equal(0, wheel.Add(0.2, 16));
        Assert.Equal(0, wheel.Add(-0.01, 32)); // the finger is just leaving the trackpad
        Assert.Equal(-1, wheel.Add(-0.1, 200));
        Assert.Equal(1, wheel.Add(0.1, 400));
        Assert.Equal(-1, Steps(wheel, -0.2, 20, 16, from: 416)); // back without lifting the finger
    }

    /// <summary>Windows counts the time from the start of the computer in 32 bits.</summary>
    [Fact]
    public void TheTimeCanStartAgain()
    {
        var wheel = new WheelSteps(hasWholeNotches: false);
        Assert.Equal(1, wheel.Add(0.2, uint.MaxValue - 10L));
        Assert.Equal(1, wheel.Add(0.2, 300));
        Assert.Equal(1, wheel.Add(0.2, 600));
    }
}
