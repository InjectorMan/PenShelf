using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace PenShelf.Core.Settings;

/// <summary>User choices kept between runs.</summary>
/// <param name="Language">Culture name of the UI language, e.g. "en-US"; null means the default.</param>
/// <param name="Catalog">Id of the chosen catalog, e.g. "pl"; null means the default. Independent of the language.</param>
/// <param name="Zoom">Chosen scale of the window, 1 is 100 %; null follows the text size of the system.</param>
public sealed record UserSettings(string? Language = null, string? Catalog = null, double? Zoom = null);

/// <summary>Reads and writes <see cref="UserSettings"/> as JSON in <see cref="AppPaths.SettingsFile"/>.</summary>
public sealed class UserSettingsStore(AppPaths paths, ILogger? logger = null)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly ILogger _log = logger ?? NullLogger.Instance;

    /// <summary>The saved settings; defaults when the file is missing or damaged, so start-up never fails here.</summary>
    public UserSettings Load()
    {
        try
        {
            if (!File.Exists(paths.SettingsFile)) return new UserSettings();
            return JsonSerializer.Deserialize<UserSettings>(File.ReadAllText(paths.SettingsFile), JsonOptions)
                ?? new UserSettings();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            _log.LogWarning(ex, "Settings file is unreadable; using defaults");
            return new UserSettings();
        }
    }

    /// <summary>Writes the settings atomically; a failure is logged and otherwise ignored (the choice still applies).</summary>
    public void Save(UserSettings settings)
    {
        try
        {
            Directory.CreateDirectory(paths.Root);
            var tmp = paths.SettingsFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(settings, JsonOptions));
            File.Move(tmp, paths.SettingsFile, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.LogWarning(ex, "Settings could not be saved");
        }
    }
}
