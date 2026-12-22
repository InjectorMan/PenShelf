namespace PenShelf.Core;

/// <summary>Locations of the files the application keeps between runs.</summary>
public sealed class AppPaths(string root)
{
    /// <summary>
    /// Per-user data folder: %LOCALAPPDATA%\PenShelf on Windows,
    /// ~/Library/Application Support/PenShelf on macOS, ~/.local/share/PenShelf on Linux.
    /// </summary>
    public static AppPaths Default { get; } = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolderOption.Create),
        "PenShelf"));

    public string Root { get; } = root;
    /// <summary>Saved catalogs, one file per <c>CatalogSource.Id</c>.</summary>
    public string CatalogsDirectory => Path.Combine(Root, "catalogs");
    public string CatalogFile(string catalogId) => Path.Combine(CatalogsDirectory, catalogId + ".json");
    public string CatalogEtagFile(string catalogId) => Path.Combine(CatalogsDirectory, catalogId + ".etag");
    /// <summary>Where versions with a single catalog saved it (see <c>CatalogClient.MoveLegacyCache</c>).</summary>
    public string LegacyCatalogFile => Path.Combine(Root, "catalog.json");
    public string LegacyCatalogEtagFile => Path.Combine(Root, "catalog.etag");
    public string CoversDirectory => Path.Combine(Root, "covers");
    /// <summary>Downloaded book files, named by their SHA-256 so one download serves every pen.</summary>
    public string BooksDirectory => Path.Combine(Root, "books");
    /// <summary>Verified copies of files deleted from or replaced on a pen (see <c>BackupStore</c>).</summary>
    public string BackupsDirectory => Path.Combine(Root, "backups");
    /// <summary>Sounds being prepared for the pen; emptied on every start.</summary>
    public string SoundsDirectory => Path.Combine(Root, "sounds");
    /// <summary>What the user calls the sounds on the pen (see <c>SoundNotes</c>).</summary>
    public string SoundNotesFile => Path.Combine(Root, "sounds.json");
    /// <summary>Diagnostic logs and crash reports; they stay on this computer unless the user sends them.</summary>
    public string LogsDirectory => Path.Combine(Root, "logs");
    /// <summary>User choices that survive a restart, such as the UI language and the catalog (see <c>UserSettingsStore</c>).</summary>
    public string SettingsFile => Path.Combine(Root, "settings.json");
}
