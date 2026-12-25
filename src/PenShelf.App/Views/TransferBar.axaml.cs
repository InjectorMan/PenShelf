using Avalonia.Controls;
using Avalonia.Threading;
using PenShelf.App.ViewModels;

namespace PenShelf.App.Views;

public partial class TransferBar : UserControl
{
    /// <summary>
    /// What has just appeared, or moved, lets clicks through for that long: they were meant for what had been in its place.
    /// </summary>
    public static TimeSpan ClicksPass { get; set; } = TimeSpan.FromMilliseconds(500);
    private readonly Dictionary<Border, int> _times = [];

    public TransferBar()
    {
        InitializeComponent();
        // The failure is at the bottom, so the result above it moves when it comes or goes.
        Result.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty) LetClicksThrough(Result);
        };
        FailureBox.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty) LetClicksThrough();
        };
        // Not the message about what failed: that one stays anyway.
        Result.PropertyChanged += (_, e) =>
        {
            if ((e.Property == IsKeyboardFocusWithinProperty || e.Property == IsPointerOverProperty) && DataContext is TransferBarViewModel transfers)
                transfers.IsResultInUse = Result.IsKeyboardFocusWithin || Result.IsPointerOver;
        };
    }

    /// <summary>All of it has just come into sight.</summary>
    public void LetClicksThrough()
    {
        LetClicksThrough(Result);
        LetClicksThrough(FailureBox);
    }

    private void LetClicksThrough(Border box)
    {
        if (ClicksPass <= TimeSpan.Zero) return;
        var time = _times[box] = _times.GetValueOrDefault(box) + 1;
        box.IsHitTestVisible = false;
        DispatcherTimer.RunOnce(() => box.IsHitTestVisible |= time == _times[box], ClicksPass); // unless it has begun again
    }

    /// <summary>
    /// What can be seen of it, without the room for the shadows; that at the bottom reaches out of the window a bit.
    /// </summary>
    public double VisibleHeight => IsVisible ? Bounds.Height - Frame.Margin.Top + Margin.Bottom : 0;
}
