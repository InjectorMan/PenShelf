using System.Collections;
using System.Globalization;
using System.Resources;
using System.Text.RegularExpressions;
using PenShelf.App.Localization;

namespace PenShelf.App.UnitTests;

/// <summary>Runs alone: the UI language is process-wide, and other test classes read texts in parallel.</summary>
[CollectionDefinition(nameof(LocTests), DisableParallelization = true)]
public sealed class LocCollection;

[Collection(nameof(LocTests))]
public sealed partial class LocTests : IDisposable
{
    public void Dispose() => Loc.ApplyCulture([]);

    // ---- choosing the language at start-up ----

    [Fact]
    public void Resolve_WithoutArgumentOrSavedChoice_IsCzech()
    {
        Assert.Equal("cs-CZ", Loc.ResolveLanguage([], saved: null).CultureName);
    }

    [Fact]
    public void Resolve_UsesTheSavedChoice()
    {
        Assert.Equal("en-US", Loc.ResolveLanguage([], saved: "en-US").CultureName);
    }

    [Fact]
    public void Resolve_CommandLineWinsOverTheSavedChoice()
    {
        Assert.Equal("cs-CZ", Loc.ResolveLanguage(["--lang", "cs"], saved: "en-US").CultureName);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("EN")]
    [InlineData("en-US")]
    [InlineData("en-us")]
    public void Resolve_AcceptsTheTwoLetterCodeOrTheCultureName(string code)
    {
        Assert.Equal("en-US", Loc.ResolveLanguage(["--lang", code], saved: null).CultureName);
    }

    [Fact]
    public void Resolve_FindsPolish_ByItsTwoLetterCode()
    {
        Assert.Equal("pl-PL", Loc.ResolveLanguage(["--lang", "pl"], saved: null).CultureName);
    }

    [Theory]
    [InlineData("xx", null, "cs-CZ")]
    [InlineData("xx", "en-US", "en-US")]
    [InlineData(null, "klingon", "cs-CZ")]
    public void Resolve_IgnoresUnknownLanguages(string? argument, string? saved, string expected)
    {
        string[] args = argument is null ? [] : ["--lang", argument];
        Assert.Equal(expected, Loc.ResolveLanguage(args, saved).CultureName);
    }

    [Fact]
    public void Resolve_LangWithoutValue_FallsBackToTheSavedChoice()
    {
        Assert.Equal("en-US", Loc.ResolveLanguage(["--lang"], saved: "en").CultureName);
    }

    [Theory]
    [InlineData("en-US", "en-US")]
    [InlineData("en-GB", "en-US")]
    [InlineData("cs-CZ", "cs-CZ")]
    [InlineData("pl-PL", "pl-PL")]
    [InlineData("de-DE", "en-US")]
    [InlineData("sk-SK", "en-US")]
    [InlineData("", "en-US")]
    public void Resolve_FirstStart_FollowsTheSystemLanguage_OtherwiseEnglish(string system, string expected)
    {
        Assert.Equal(expected, Loc.ResolveLanguage([], saved: null, new CultureInfo(system)).CultureName);
    }

    [Fact]
    public void Resolve_SavedChoiceAndCommandLine_WinOverTheSystemLanguage()
    {
        var english = new CultureInfo("en-GB");
        Assert.Equal("cs-CZ", Loc.ResolveLanguage([], saved: "cs-CZ", english).CultureName);
        Assert.Equal("cs-CZ", Loc.ResolveLanguage(["--lang", "cs"], saved: null, english).CultureName);
    }

    // ---- switching while running ----

    [Fact]
    public void SetLanguage_SwitchesTextsAndFormatting_AndRaisesTheEventOnlyOnAChange()
    {
        Loc.ApplyCulture(["--lang", "cs"]);
        var raised = 0;
        void OnChanged(object? s, EventArgs e) => raised++;
        Loc.LanguageChanged += OnChanged;
        try
        {
            Loc.SetLanguage(Loc.Find("en")!);
            Assert.Equal("Refresh", Loc.Get("RefreshButton"));
            Assert.Equal("en-US", CultureInfo.CurrentCulture.Name);
            Assert.Equal(1, raised);

            Loc.SetLanguage(Loc.Find("en")!);
            Assert.Equal(1, raised);
        }
        finally
        {
            Loc.LanguageChanged -= OnChanged;
        }
    }

    [Fact]
    public async Task Get_InCodeResumingAfterAnAwait_FollowsALanguageChangeMadeMeanwhile()
    {
        Loc.ApplyCulture(["--lang", "cs"]);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        // Like a pen read that started before the switch: its async context still carries the old thread culture.
        async Task<(string Text, string ThreadCulture)> ResumeLater()
        {
            await gate.Task;
            return (Loc.Get("RefreshButton"), CultureInfo.CurrentUICulture.Name);
        }

        var pending = ResumeLater();
        Loc.SetLanguage(Loc.Find("en")!);
        gate.SetResult();
        var (text, threadCulture) = await pending;

        Assert.Equal("cs-CZ", threadCulture);
        Assert.Equal("Refresh", text);
    }

    [Fact]
    public void Observe_GivesTheTextNow_AndAgainAfterEveryChange_UntilDisposed()
    {
        Loc.ApplyCulture(["--lang", "cs"]);
        var seen = new List<string>();
        var subscription = Loc.Observe("RefreshButton").Subscribe(new Recorder(seen));

        Loc.SetLanguage(Loc.Find("en")!);
        subscription.Dispose();
        Loc.SetLanguage(Loc.Find("cs")!);

        Assert.Equal([Loc.Get("RefreshButton", CultureInfo.GetCultureInfo("cs")), "Refresh"], seen);
    }

    private sealed class Recorder(List<string> seen) : IObserver<string>
    {
        public void OnNext(string value) => seen.Add(value);
        public void OnError(Exception error) => throw error;
        public void OnCompleted() { }
    }

    // ---- every language is complete (covers languages added later, too) ----

    private static readonly ResourceManager Resources =
        new("PenShelf.App.Resources.Strings", typeof(Loc).Assembly);

    public static TheoryData<string> Languages() => new(Loc.Languages.Select(l => l.CultureName));

    [Fact]
    public void Languages_AreUnique_AndTheDefaultIsTheNeutralResources()
    {
        Assert.Equal(Loc.Languages.Count, Loc.Languages.Select(l => l.CultureName).Distinct().Count());
        Assert.Equal(Loc.Languages.Count, Loc.Languages.Select(l => l.TwoLetterCode).Distinct().Count());
        Assert.Equal(Loc.Languages.Count, Loc.Languages.Select(l => l.FlagFile).Distinct().Count());
        var neutral = typeof(Loc).Assembly.GetCustomAttributes(typeof(NeutralResourcesLanguageAttribute), false)
            .Cast<NeutralResourcesLanguageAttribute>().Single();
        Assert.Equal(neutral.CultureName, Loc.Default.TwoLetterCode);
    }

    [Theory]
    [MemberData(nameof(Languages))]
    public void Language_TranslatesEveryText_WithTheSamePlaceholders(string cultureName)
    {
        var language = Loc.Find(cultureName)!;
        var neutral = Strings(CultureInfo.InvariantCulture);
        var translated = language == Loc.Default ? neutral : OwnStrings(language.Culture);

        var missing = neutral.Keys.Except(translated.Keys).Order().ToList();
        Assert.True(missing.Count == 0, $"{cultureName} lacks: {string.Join(", ", missing)}");
        var extra = translated.Keys.Except(neutral.Keys).Order().ToList();
        Assert.True(extra.Count == 0, $"{cultureName} has keys the default language lacks: {string.Join(", ", extra)}");

        var mismatched = neutral.Keys
            .Where(k => !Placeholders(neutral[k]).SetEquals(Placeholders(translated[k])))
            .Order().ToList();
        Assert.True(mismatched.Count == 0, $"{cultureName} has other {{n}} placeholders in: {string.Join(", ", mismatched)}");
        Assert.All(translated, t => Assert.False(string.IsNullOrWhiteSpace(t.Value), $"{t.Key} is empty"));
    }

    [Theory]
    [MemberData(nameof(Languages))]
    public void Language_IsShippedAsASatellite(string cultureName)
    {
        var language = Loc.Find(cultureName)!;
        if (language == Loc.Default) return;
        // The build only keeps the satellites listed in SatelliteResourceLanguages.
        var dir = Path.Combine(AppContext.BaseDirectory, language.TwoLetterCode);
        Assert.True(File.Exists(Path.Combine(dir, "PenShelf.resources.dll")),
            $"No satellite for {cultureName}; add '{language.TwoLetterCode}' to SatelliteResourceLanguages");
    }

    /// <summary>The strings of the satellite for this culture or its neutral parent, without the fallback.</summary>
    private static Dictionary<string, string> OwnStrings(CultureInfo culture)
    {
        for (var c = culture; !Equals(c, CultureInfo.InvariantCulture); c = c.Parent)
        {
            var own = Strings(c);
            if (own.Count > 0) return own;
        }
        return [];
    }

    private static Dictionary<string, string> Strings(CultureInfo culture)
    {
        var set = Resources.GetResourceSet(culture, createIfNotExists: true, tryParents: false);
        if (set is null) return [];
        return set.Cast<DictionaryEntry>().ToDictionary(e => (string)e.Key, e => e.Value as string ?? "");
    }

    private static HashSet<string> Placeholders(string text) =>
        PlaceholderPattern().Matches(text).Select(m => m.Groups[1].Value).ToHashSet();

    [GeneratedRegex(@"\{(\d+)")]
    private static partial Regex PlaceholderPattern();
}
