using PenShelf.Core;
using PenShelf.Core.Settings;

namespace PenShelf.Core.Tests;

public sealed class UserSettingsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "penshelf-settings-" + Guid.NewGuid().ToString("N"));
    private readonly AppPaths _paths;

    public UserSettingsTests() => _paths = new AppPaths(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void Load_WithoutFile_GivesDefaults()
    {
        Assert.Equal(new UserSettings(), new UserSettingsStore(_paths).Load());
    }

    [Fact]
    public void Save_ThenLoad_KeepsTheLanguage_AndLeavesNoTemporaryFile()
    {
        new UserSettingsStore(_paths).Save(new UserSettings(Language: "en-US"));

        Assert.Equal("en-US", new UserSettingsStore(_paths).Load().Language);
        Assert.Equal([_paths.SettingsFile], Directory.GetFiles(_root));
    }

    [Fact]
    public void Save_OverwritesThePreviousChoice()
    {
        var store = new UserSettingsStore(_paths);
        store.Save(new UserSettings(Language: "en-US"));
        store.Save(new UserSettings(Language: "cs-CZ"));

        Assert.Equal("cs-CZ", store.Load().Language);
    }

    [Fact]
    public void TheChoices_AreSavedIndependently()
    {
        var store = new UserSettingsStore(_paths);
        store.Save(store.Load() with { Catalog = "pl" });
        store.Save(store.Load() with { Language = "en-US" });
        store.Save(store.Load() with { Zoom = 1.5 });

        Assert.Equal(new UserSettings("en-US", "pl", 1.5), store.Load());
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("")]
    [InlineData("null")]
    public void Load_DamagedFile_GivesDefaults(string content)
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(_paths.SettingsFile, content);

        Assert.Equal(new UserSettings(), new UserSettingsStore(_paths).Load());
    }

    [Fact]
    public void Load_IgnoresUnknownSettings_FromANewerVersion()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(_paths.SettingsFile, """{ "language": "en-US", "somethingNew": 42 }""");

        Assert.Equal("en-US", new UserSettingsStore(_paths).Load().Language);
    }
}
