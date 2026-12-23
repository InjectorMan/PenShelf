using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace PenShelf.App;

/// <summary>
/// Every double click on Windows starts a new process, but two of them would write to the pen at the same time. So the
/// second one only brings the window of the first to the front and ends. A Mac does this by itself.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class SingleInstance : IDisposable
{
    private const int AnyProcess = -1;

    /// <summary>Exists as long as the first process has it open.</summary>
    private readonly EventWaitHandle _startedAgain;
    private RegisteredWaitHandle? _waiting;

    private SingleInstance(EventWaitHandle startedAgain) => _startedAgain = startedAgain;

    /// <summary>This process, when it is the first one.</summary>
    public static SingleInstance? Current { get; private set; }

    /// <summary>False when the app already runs; it was told to show itself.</summary>
    public static bool TryStart() => (Current = Create("PenShelf")) is not null;

    /// <summary>Null when there already is one of that name in the session of the user.</summary>
    public static SingleInstance? Create(string name)
    {
        var startedAgain = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\" + name, out var isFirst);
        if (isFirst) return new SingleInstance(startedAgain);
        // Only the process the user has just started may give away the right to come to the front.
        _ = AllowSetForegroundWindow(AnyProcess);
        startedAgain.Set();
        startedAgain.Dispose();
        return null;
    }

    /// <summary>Calls <paramref name="show"/>, on another thread, each time the user starts the app again.</summary>
    public void OnNextStart(Action show) =>
        _waiting = ThreadPool.RegisterWaitForSingleObject(_startedAgain, (_, _) => show(), null, Timeout.Infinite, executeOnlyOnce: false);

    public void Dispose()
    {
        _waiting?.Unregister(null);
        _startedAgain.Dispose();
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(int processId);
}
