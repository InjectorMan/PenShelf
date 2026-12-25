namespace PenShelf.Core.Transfers;

/// <summary>Not enough free space on the pen or on this computer.</summary>
public sealed class InsufficientSpaceException(string message, long required, long available, bool onPen)
    : IOException(message)
{
    public long Required { get; } = required;
    public long Available { get; } = available;
    public bool OnPen { get; } = onPen;
}

/// <summary>A different file with the same name already exists on the pen; it is never overwritten.</summary>
public sealed class NameConflictException(string fileName)
    : IOException($"A different file named '{fileName}' already exists on the pen.")
{
    public string FileName { get; } = fileName;
}

/// <summary>The file on the pen is not the one the user decided about; it is left alone.</summary>
/// <param name="size">What was found there instead.</param>
public sealed class FileChangedException(string fileName, long size) : IOException($"'{fileName}' on the pen is not the same file any more.")
{
    public string FileName { get; } = fileName;
    public long Size { get; } = size;
}

/// <summary>Downloaded, written or backed up data is not what it should be.</summary>
public sealed class ChecksumMismatchException(string message, TransferError error = TransferError.Checksum) : IOException(message)
{
    /// <summary>Which data; it makes a difference for what the user can do about it.</summary>
    public TransferError Error { get; } = error;
}

/// <summary>The file could not be downloaded from any of its URLs.</summary>
public sealed class DownloadFailedException(string message, Exception? inner = null) : IOException(message, inner);
