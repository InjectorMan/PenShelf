namespace PenShelf.Core.Pen;

/// <summary>Snapshot of one mounted drive or volume.</summary>
/// <param name="IsReady">False also for one that is there but does not answer.</param>
public sealed record DriveSnapshot(
    string Root,
    string? Label,
    DriveType Type,
    bool IsReady,
    long TotalBytes,
    long FreeBytes);

/// <summary>Source of mounted drives; abstracted so that detection can be tested without real hardware.</summary>
public interface IDriveProvider
{
    IReadOnlyList<DriveSnapshot> GetDrives();
}

public sealed class SystemDriveProvider : IDriveProvider
{
    public IReadOnlyList<DriveSnapshot> GetDrives()
    {
        var result = new List<DriveSnapshot>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                var ready = drive.IsReady;
                result.Add(new DriveSnapshot(
                    drive.RootDirectory.FullName,
                    ready ? LabelOf(drive.VolumeLabel, drive.RootDirectory.FullName) : null,
                    drive.DriveType,
                    ready,
                    ready ? drive.TotalSize : 0,
                    ready ? drive.AvailableFreeSpace : 0));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // It disappears just now, refuses access, or is too busy to answer.
                result.Add(new DriveSnapshot(drive.Name, null, DriveType.Unknown, IsReady: false, 0, 0));
            }
        }
        return result;
    }

    /// <summary>
    /// .NET has no volume labels outside Windows and reports the mount point instead ("/Volumes/ALBI").
    /// macOS names the mount point after the volume, so its last part is the label. A second pen gets a number,
    /// because the name is taken: "ALBI 1" on macOS, "ALBI1" on Linux.
    /// </summary>
    public static string? LabelOf(string? reported, string root)
    {
        if (string.IsNullOrEmpty(reported) || root == "/" || !root.StartsWith('/') || reported != root) return reported;
        var name = Path.GetFileName(root.TrimEnd('/'));
        return IsNumberedPen(name) ? PenDetector.PenLabel : name;
    }

    private static bool IsNumberedPen(string name)
    {
        if (!name.StartsWith(PenDetector.PenLabel, StringComparison.OrdinalIgnoreCase)) return false;
        var number = name[PenDetector.PenLabel.Length..].TrimStart(' ');
        return number.Length > 0 && number.All(char.IsAsciiDigit);
    }
}
