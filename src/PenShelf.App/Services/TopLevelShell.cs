using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;

namespace PenShelf.App.Services;

/// <summary>What the panels need from the desktop: the clipboard, the file manager and its picker.</summary>
public interface IDesktopShell
{
    Task CopyAsync(string text);
    Task OpenFolderAsync(string path);

    /// <summary>Lets the user choose files with the given extensions (".wav"); empty when they change their mind.</summary>
    Task<IReadOnlyList<string>> PickFilesAsync(string typeName, IReadOnlyList<string> extensions, bool several);
}

/// <summary>Clipboard and file manager of a window (resolved lazily: the window may not exist yet).</summary>
public sealed class TopLevelShell(Func<TopLevel?> topLevel) : IDesktopShell
{
    public async Task CopyAsync(string text)
    {
        if (topLevel()?.Clipboard is { } clipboard) await clipboard.SetTextAsync(text);
    }

    public async Task OpenFolderAsync(string path)
    {
        if (topLevel() is { } top) await top.Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(path));
    }

    public async Task<IReadOnlyList<string>> PickFilesAsync(string typeName, IReadOnlyList<string> extensions, bool several)
    {
        if (topLevel() is not { } top) return [];
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            AllowMultiple = several,
            FileTypeFilter = [new FilePickerFileType(typeName) { Patterns = extensions.Select(e => "*" + e).ToList() }],
        });
        return files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
    }
}
