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
    [InlineData(1.5, 40, 16, 3)] // a quick swipe over a trackpad (640 ms)
    public void OnAMac(double delta, int count, int every, int steps) =>
        Assert.Equal(steps, Steps(new WheelSteps(hasWholeNotches: false), delta, count, every));

    [Fact]
    public void AMoveBack_IsANewStart()
    {
        var wheel = new WheelSteps(hasWholeNotches: false);
        Assert.Equal(1, wheel.Add(0.3, 0));
        Assert.Equal(-1, wheel.Add(-0.1, 20));
        Assert.Equal(0, wheel.Add(-0.1, 40));
        Assert.Equal(1, wheel.Add(0.1, 60));
    }
}
