using Avalonia.Controls;
using Avalonia.Interactivity;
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

    /// <summary>How long all of a failure is shown in a small window.</summary>
    public static TimeSpan FoldsAfter { get; set; } = TimeSpan.FromSeconds(10);
    private readonly DispatcherTimer _foldTimer = new();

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
        FailureText.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBlock.TextProperty) Fold(false);
        };
        _foldTimer.Tick += (_, _) =>
        {
            // The result above it would move, too, and what nobody has seen yet must not be made smaller.
            if (!IsKeyboardFocusWithin && !IsPointerOver && IsEffectivelyVisible) Fold(true);
            else _foldTimer.Interval = TimeSpan.FromSeconds(1); // its time is up, so soon after that
        };
    }

    /// <summary>
    /// The window is small, and a failure that stays would cover half of the page. After a while it takes only one line there; a
    /// button shows all of it again.
    /// </summary>
    public bool IsCrowded
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            FoldButton.IsVisible = value;
            Fold(false);
        }
    }

    /// <summary>The user wants to see all of the message now, so it must not be hidden because of its size.</summary>
    public bool IsWanted { get; private set; }

    private void OnFold(object? sender, RoutedEventArgs e)
    {
        var isWanted = FailureBox.Classes.Contains("folded");
        Fold(!isWanted);
        IsWanted = isWanted;
    }

    private void Fold(bool isFolded)
    {
        IsWanted = false;
        FailureBox.Classes.Set("folded", isFolded && IsCrowded);
        _foldTimer.Stop();
        if (isFolded || !IsCrowded || string.IsNullOrEmpty(FailureText.Text)) return;
        _foldTimer.Interval = FoldsAfter;
        _foldTimer.Start();
    }

    /// <summary>All of it has just come into sight.</summary>
    public void LetClicksThrough()
    {
        LetClicksThrough(Result);
        LetClicksThrough(FailureBox);
        if (!FailureBox.Classes.Contains("folded")) Fold(false); // its time begins now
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
    public double VisibleHeight => IsVisible ? DesiredSize.Height - Frame.Margin.Top : 0; // the bounds come only after those of what is in it

    /// <summary>The same only for what has failed: that stays until the user does something about it.</summary>
    public double FailureHeight => FailureBox.IsVisible ? FailureBox.Bounds.Height + Frame.Margin.Bottom + Margin.Bottom : 0;
}
