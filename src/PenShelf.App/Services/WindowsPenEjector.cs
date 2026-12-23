using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;
using Microsoft.Win32.SafeHandles;

namespace PenShelf.App.Services;

/// <summary>
/// Ejects the disk: locks it, which works only when nobody has a file open on it, dismounts it, so that everything is
/// written, and tells the pen. No administrator is needed for a removable disk.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsPenEjector(ILogger log) : IPenEjector
{
    private const int Attempts = 6;
    private const uint ReadWrite = 0xC0000000;
    private const uint ShareReadWrite = 3;
    private const uint OpenExisting = 3;
    private const uint LockVolume = 0x00090018;
    private const uint DismountVolume = 0x00090020;
    private const uint MediaRemoval = 0x002D4804;
    private const uint EjectMedia = 0x002D4808;

    public async Task<bool> EjectAsync(string root)
    {
        if (Path.GetPathRoot(root) is not [var letter, ':', ..] || !char.IsAsciiLetter(letter)) return false;
        for (var attempt = 1; attempt <= Attempts; attempt++)
        {
            // Explorer or an antivirus may hold the disk for a moment.
            if (attempt > 1) await Task.Delay(TimeSpan.FromMilliseconds(500));
            if (await Task.Run(() => Eject($@"\\.\{letter}:"))) return true;
        }
        return false;
    }

    private bool Eject(string volume)
    {
        using var handle = CreateFileW(volume, ReadWrite, ShareReadWrite, 0, OpenExisting, 0, 0);
        if (handle.IsInvalid) return Failed(volume, "Opening");
        // The lock ends when the handle is closed.
        if (!Control(handle, LockVolume)) return Failed(volume, "Locking");
        if (!Control(handle, DismountVolume)) return Failed(volume, "Dismounting");
        byte prevent = 0;
        _ = DeviceIoControl(handle, MediaRemoval, in prevent, 1, 0, 0, out _, 0); // not every disk knows it
        return Control(handle, EjectMedia) || Failed(volume, "Ejecting");
    }

    private bool Failed(string volume, string step)
    {
        log.LogWarning("{Step} {Volume} failed: {Error}", step, volume, Marshal.GetLastPInvokeErrorMessage());
        return false;
    }

    private static bool Control(SafeFileHandle handle, uint code) => DeviceIoControl(handle, code, (nint)0, 0, 0, 0, out _, 0);

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, nint security, uint creation,
        uint flags, nint template);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, nint input, uint inputSize, nint output,
        uint outputSize, out uint returned, nint overlapped);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, in byte input, uint inputSize, nint output,
        uint outputSize, out uint returned, nint overlapped);
}
