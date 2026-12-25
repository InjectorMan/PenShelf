using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace PenShelf.App.Views;

/// <summary>
/// Has the status texts inside it read out by a screen reader, without moving the focus (WCAG 4.1.3). A reader learns only
/// about changes of what it already knows: the control with the focus and those it lies in. A text that is hidden until
/// there is something to say would stay silent. So this one goes around the whole content of a window and says the texts
/// itself, as its own name; the rest of the time it has none.
/// </summary>
/// <remarks>Which texts are read is told by the styles "live" and "error", which set <see cref="ModeProperty"/>.</remarks>
public sealed class Announcer : Decorator
{
    /// <summary>The text is read out whenever it changes: politely when the reader is free, assertively at once.</summary>
    public static readonly AttachedProperty<AutomationLiveSetting> ModeProperty =
        AvaloniaProperty.RegisterAttached<Announcer, TextBlock, AutomationLiveSetting>("Mode");

    /// <summary>What is read instead of the text, when that is clear only to somebody who sees where it is.</summary>
    public static readonly AttachedProperty<string?> SaysProperty = AvaloniaProperty.RegisterAttached<Announcer, TextBlock, string?>("Says");

    /// <summary>The text has changed, but it could not be seen then, so it was not read.</summary>
    private static readonly AttachedProperty<bool> IsMissedProperty = AvaloniaProperty.RegisterAttached<Announcer, TextBlock, bool>("IsMissed");

    /// <summary>Nothing is said meanwhile, because the microphone would hear it. What is still true is said afterwards.</summary>
    public static readonly StyledProperty<bool> IsSilentProperty = AvaloniaProperty.Register<Announcer, bool>(nameof(IsSilent));

    /// <summary>
    /// How long a text has to stay the same: while somebody is typing, the number of the found books changes with every
    /// letter. After that time it is also clear what is shown, a text and its frame may come one after the other.
    /// </summary>
    private static readonly TimeSpan Settled = TimeSpan.FromMilliseconds(500), SettledError = TimeSpan.FromMilliseconds(100);

    /// <summary>Texts that keep changing are read all the same.</summary>
    private static readonly TimeSpan Longest = TimeSpan.FromSeconds(2);

    /// <summary>After that nobody should come across the old news any more.</summary>
    public static TimeSpan Forgotten { get; set; } = TimeSpan.FromSeconds(5);

    private readonly List<TextBlock> _changed = [];
    private readonly DispatcherTimer _timer = new();
    private long _since, _saidAt;
    private string _message = "";
    private bool _isUrgent;

    static Announcer()
    {
        TextBlock.TextProperty.Changed.AddClassHandler<TextBlock>((text, _) => OnChanged(text));
        ModeProperty.Changed.AddClassHandler<TextBlock>((text, _) => OnChanged(text));
        IsSilentProperty.Changed.AddClassHandler<Announcer>((announcer, _) => announcer.Wait());
    }

    public Announcer() => _timer.Tick += (_, _) => OnTime();

    public bool IsSilent
    {
        get => GetValue(IsSilentProperty);
        set => SetValue(IsSilentProperty, value);
    }

    public static AutomationLiveSetting GetMode(TextBlock text) => text.GetValue(ModeProperty);
    public static void SetMode(TextBlock text, AutomationLiveSetting value) => text.SetValue(ModeProperty, value);
    public static string? GetSays(TextBlock text) => text.GetValue(SaysProperty);
    public static void SetSays(TextBlock text, string? value) => text.SetValue(SaysProperty, value);

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    /// <summary>
    /// The texts in that part of the window can be seen again. Those that have changed meanwhile are read now; the others have
    /// been read already.
    /// </summary>
    public static void SayMissed(Visual part)
    {
        foreach (var text in part.GetVisualDescendants().OfType<TextBlock>().Where(t => t.GetValue(IsMissedProperty))) OnChanged(text);
    }

    private static void OnChanged(TextBlock text)
    {
        if (GetMode(text) == AutomationLiveSetting.Off || string.IsNullOrWhiteSpace(text.Text)) return;
        // A view that is being made gets its texts before it is put into the window.
        if (text.FindAncestorOfType<Announcer>() is { } announcer) announcer.Add(text);
        else Dispatcher.UIThread.Post(() => text.FindAncestorOfType<Announcer>()?.Add(text), DispatcherPriority.Loaded);
    }

    private void Add(TextBlock text)
    {
        if (_changed.Count == 0) _since = Stopwatch.GetTimestamp();
        if (!_changed.Contains(text)) _changed.Add(text);
        Wait();
    }

    private void Wait()
    {
        if (_changed.Count == 0 || IsSilent)
        {
            ForgetInTime();
            return;
        }
        _timer.Stop();
        var wait = _changed.Any(t => GetMode(t) == AutomationLiveSetting.Assertive) ? SettledError : Settled;
        var left = Longest - Stopwatch.GetElapsedTime(_since);
        _timer.Interval = left < wait ? TimeSpan.FromMilliseconds(Math.Max(left.TotalMilliseconds, 1)) : wait;
        _timer.Start();
    }

    /// <summary>Also when something changes meanwhile that is not read.</summary>
    private void ForgetInTime()
    {
        _timer.Stop();
        if (_message.Length == 0) return;
        var left = Forgotten - Stopwatch.GetElapsedTime(_saidAt);
        _timer.Interval = TimeSpan.FromMilliseconds(Math.Max(left.TotalMilliseconds, 1));
        _timer.Start();
    }

    private void OnTime()
    {
        _timer.Stop();
        if (_changed.Count == 0 || IsSilent)
        {
            _message = "";
            return;
        }
        var shown = _changed.Where(t => GetMode(t) != AutomationLiveSetting.Off && !string.IsNullOrWhiteSpace(t.Text)
            && t.IsEffectivelyVisible && t.IsAttachedToVisualTree()).OrderByDescending(GetMode).ToList(); // errors first
        foreach (var text in _changed) text.SetValue(IsMissedProperty, !shown.Contains(text));
        _changed.Clear();
        if (shown.Count == 0)
        {
            ForgetInTime();
            return;
        }
        _isUrgent = shown.Any(t => GetMode(t) == AutomationLiveSetting.Assertive);
        // One change for all of them, otherwise the last text would silence the others.
        var message = string.Join('\n', shown.Select(t => GetSays(t) ?? t.Text).Distinct());
        var before = _message == message ? "" : _message;
        _message = message;
        _saidAt = Stopwatch.GetTimestamp();
        (ControlAutomationPeer.CreatePeerForElement(this) as Peer)?.RaiseNameChanged(before, message);
        ForgetInTime();
    }

    private sealed class Peer(Announcer owner) : ControlAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Group;
        protected override bool IsControlElementCore() => true;
        protected override string GetNameCore() => owner._message;
        protected override AutomationLiveSetting GetLiveSettingCore() =>
            owner._isUrgent ? AutomationLiveSetting.Assertive : AutomationLiveSetting.Polite;

        /// <summary>The systems tell a reader about a live element when its name changes.</summary>
        public void RaiseNameChanged(string before, string now) => RaisePropertyChangedEvent(AutomationElementIdentifiers.NameProperty, before, now);
    }
}
