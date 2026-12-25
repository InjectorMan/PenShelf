namespace PenShelf.App.Views;

/// <summary>
/// Turns the moves of a mouse wheel or a trackpad into steps of the zoom. Every notch of a wheel is a step, however little
/// the system says that it moved by (a Mac a fifth of a line). A trackpad sends one swipe in many small pieces: the first
/// makes a step, the others only together and not in a rush, also when the finger goes back or twitches at the end.
/// </summary>
/// <param name="hasWholeNotches">The system reports a notch as 1. A Mac does not, and a quick swipe moves by as much at once there.</param>
public sealed class WheelSteps(bool hasWholeNotches)
{
    /// <summary>The pieces of a swipe come much faster one after another, the notches of a wheel mostly slower.</summary>
    private const int Apart = 100;
    /// <summary>At least that long between two steps of the same swipe.</summary>
    private const int Pause = 250;
    private double _sum;
    private long _movedAt = long.MinValue / 2, _steppedAt;

    /// <param name="delta">How far it moved, in lines.</param>
    /// <param name="now">When it happened, in milliseconds; not when the app gets to it, because a step of the zoom takes a while.</param>
    /// <returns>1 or -1 for a step in that direction, else 0.</returns>
    public int Add(double delta, long now)
    {
        var isFirst = now - _movedAt > Apart || now < _movedAt;
        _movedAt = now;
        _sum = isFirst || Math.Sign(delta) == -Math.Sign(_sum) ? delta : _sum + delta;
        var isNotch = hasWholeNotches && Math.Abs(delta) >= 0.999;
        if (!isFirst && !isNotch && (Math.Abs(_sum) < 0.999 || now - _steppedAt < Pause)) return 0;
        // The sign stays, so that a move back is noticed.
        _sum = Math.CopySign(double.Epsilon, delta);
        _steppedAt = now;
        return Math.Sign(delta);
    }
}
