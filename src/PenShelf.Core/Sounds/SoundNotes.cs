using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace PenShelf.Core.Sounds;

/// <summary>What the user calls a song. Recordings for the stickers carry their name inside (<see cref="WavFile"/>).</summary>
/// <param name="Size">Tells a song from another one saved later under the same name.</param>
public sealed record SoundNote(string Path, long Size, string Title, TimeSpan? Duration = null);

/// <summary>Names of the songs, kept on this computer in <see cref="AppPaths.SoundNotesFile"/>.</summary>
public sealed class SoundNotes(AppPaths paths, ILogger? logger = null)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly ILogger _log = logger ?? NullLogger.Instance;
    private List<SoundNote>? _notes;

    public SoundNote? Find(PenSound sound) => Notes().Find(n => IsFor(n, sound.Path, sound.Size));

    /// <summary>Saves the note, instead of an earlier one for the same file; an empty title only removes that.</summary>
    public void Save(SoundNote note)
    {
        var notes = Notes();
        notes.RemoveAll(n => IsFor(n, note.Path, note.Size));
        if (!string.IsNullOrWhiteSpace(note.Title)) notes.Add(note with { Title = note.Title.Trim() });
        try
        {
            Directory.CreateDirectory(paths.Root);
            var tmp = paths.SoundNotesFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(notes, JsonOptions));
            File.Move(tmp, paths.SoundNotesFile, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.LogWarning(ex, "Names of the sounds could not be saved");
        }
    }

    /// <summary>The same song is going to be under another name.</summary>
    public void Copy(string path, string newPath, long size)
    {
        if (Notes().Find(n => IsFor(n, path, size)) is { } note) Save(note with { Path = newPath });
    }

    private static bool IsFor(SoundNote note, string path, long size) =>
        note.Size == size && string.Equals(note.Path, path, StringComparison.OrdinalIgnoreCase);

    private List<SoundNote> Notes()
    {
        if (_notes is not null) return _notes;
        try
        {
            if (File.Exists(paths.SoundNotesFile))
                _notes = JsonSerializer.Deserialize<List<SoundNote>>(File.ReadAllText(paths.SoundNotesFile), JsonOptions);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            _log.LogWarning(ex, "Names of the sounds are unreadable; starting without them");
        }
        return _notes ??= [];
    }
}
