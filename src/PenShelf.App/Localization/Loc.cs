using System.Globalization;
using System.Resources;
using Avalonia;
using Avalonia.Markup.Xaml;

[assembly: NeutralResourcesLanguage("cs")]

namespace PenShelf.App.Localization;

/// <summary>A UI language the user can pick.</summary>
/// <param name="CultureName">Culture of the texts and of number and date formatting, e.g. "cs-CZ".</param>
/// <param name="NativeName">The language's name in itself; shown the same in every UI language.</param>
/// <param name="FlagFile">File name of the flag under Assets/Flags.</param>
public sealed record UiLanguage(string CultureName, string NativeName, string FlagFile)
{
    public CultureInfo Culture => CultureInfo.GetCultureInfo(CultureName);
    public Uri FlagUri => FlagAsset(FlagFile);
    public static Uri FlagAsset(string fileName) => new($"avares://PenShelf/Assets/Flags/{fileName}");
    public string TwoLetterCode => Culture.TwoLetterISOLanguageName;
}

/// <summary>Access to the UI strings in Resources/Strings*.resx, and the current UI language.</summary>
public static class Loc
{
    private static readonly ResourceManager Resources =
        new("PenShelf.App.Resources.Strings", typeof(Loc).Assembly);

    /// <summary>
    /// The UI languages; the first is the default and has the neutral resources (Strings.resx).
    /// To add a language: Resources/Strings.&lt;code&gt;.resx with every key, a flag in Assets/Flags,
    /// the code in SatelliteResourceLanguages of PenShelf.App.csproj, and one entry here.
    /// </summary>
    public static IReadOnlyList<UiLanguage> Languages { get; } =
    [
        new("cs-CZ", "Čeština", "cz.png"),
        new("en-US", "English", "gb.png"),
        new("pl-PL", "Polski", "pl.png"),
    ];

    /// <summary>The language of the neutral resources; tests and the app before start-up use it.</summary>
    public static UiLanguage Default => Languages[0];

    /// <summary>The first start on an OS language the app does not have: English is the likeliest to be understood.</summary>
    public static UiLanguage Fallback => Find("en") ?? Default;

    /// <summary>The language the UI shows now.</summary>
    public static UiLanguage Current { get; private set; } = Default;

    /// <summary>
    /// Culture for the UI texts and for formatting numbers, sizes and dates in them. Use this rather than
    /// CultureInfo.CurrentCulture: that one flows with async calls, so code resuming after an await that started
    /// before a language change would still see the old language.
    /// </summary>
    public static CultureInfo Culture => Current.Culture;

    /// <summary>Raised on the calling thread after <see cref="SetLanguage"/> changed the language.</summary>
    public static event EventHandler? LanguageChanged;

    /// <summary>
    /// The language to start with: "--lang &lt;code&gt;" wins over the saved choice, then the OS language when
    /// the app has it (any region: en-GB gives English), otherwise <see cref="Fallback"/>.
    /// </summary>
    /// <param name="system">The OS UI language; null skips the OS and gives <see cref="Default"/>, so tests
    /// start in a known language.</param>
    public static UiLanguage ResolveLanguage(string[] args, string? saved, CultureInfo? system = null)
    {
        var i = Array.IndexOf(args, "--lang");
        if (i >= 0 && i + 1 < args.Length && Find(args[i + 1]) is { } fromArgs) return fromArgs;
        if (Find(saved) is { } fromSettings) return fromSettings;
        if (system is null) return Default;
        return Find(system.Name) ?? Find(system.TwoLetterISOLanguageName) ?? Fallback;
    }

    /// <summary>A supported language by culture name ("en-US") or two-letter code ("en"), case ignored.</summary>
    public static UiLanguage? Find(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;
        return Languages.FirstOrDefault(l => string.Equals(l.CultureName, code, StringComparison.OrdinalIgnoreCase))
            ?? Languages.FirstOrDefault(l => string.Equals(l.TwoLetterCode, code, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Applies "--lang" only, ignoring the saved choice; tests use it to start in a known language.</summary>
    public static void ApplyCulture(string[] args) => SetLanguage(ResolveLanguage(args, saved: null));

    /// <summary>
    /// Switches the texts and the formatting of dates and numbers; the thread cultures follow for the controls'
    /// own formatting. Bound texts ({loc:Tr}) update at once;
    /// view models listen to <see cref="LanguageChanged"/> and rebuild the texts they compose.
    /// </summary>
    public static void SetLanguage(UiLanguage language)
    {
        var culture = language.Culture;
        CultureInfo.DefaultThreadCurrentCulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;
        if (Current == language) return;
        Current = language;
        LanguageChanged?.Invoke(null, EventArgs.Empty);
    }

    public static string Get(string key) => Get(key, Culture);

    /// <summary>A text in a given language, e.g. for output that does not follow the UI.</summary>
    public static string Get(string key, CultureInfo culture) =>
        Resources.GetString(key, culture) ?? $"[{key}]";

    public static string Format(string key, params object?[] args) =>
        string.Format(Culture, Get(key), args);

    /// <summary>The text of <paramref name="key"/> now and again after every language change.</summary>
    public static IObservable<string> Observe(string key) => new TextObservable(key);

    /// <summary>
    /// Subscribers are held weakly, so this process-wide list never keeps the binding of a discarded
    /// control alive; the binding itself keeps its subscription (and with it the observer) alive.
    /// </summary>
    private sealed class TextObservable(string key) : IObservable<string>
    {
        private static readonly List<WeakReference<KeyedObserver>> Observers = [];
        private static readonly Lock Gate = new();

        static TextObservable() => LanguageChanged += (_, _) => Publish();

        public IDisposable Subscribe(IObserver<string> observer)
        {
            var keyed = new KeyedObserver(key, observer);
            var weak = new WeakReference<KeyedObserver>(keyed);
            lock (Gate) Observers.Add(weak);
            keyed.Push();
            return new Subscription(keyed, weak);
        }

        private static void Publish()
        {
            List<KeyedObserver> alive = [];
            lock (Gate)
            {
                Observers.RemoveAll(w => !w.TryGetTarget(out _));
                foreach (var w in Observers)
                    if (w.TryGetTarget(out var o)) alive.Add(o);
            }
            foreach (var o in alive) o.Push();
        }

        private sealed class KeyedObserver(string key, IObserver<string> inner)
        {
            public void Push() => inner.OnNext(Get(key));
        }

        private sealed class Subscription(KeyedObserver observer, WeakReference<KeyedObserver> weak) : IDisposable
        {
            // Holds the observer strongly for as long as the binding holds this subscription.
            private KeyedObserver? _observer = observer;

            public void Dispose()
            {
                if (_observer is null) return;
                _observer = null;
                lock (Gate) Observers.Remove(weak);
            }
        }
    }
}

/// <summary>XAML usage: Text="{loc:Tr CatalogHeader}". The text follows language changes while the app runs.</summary>
public sealed class TrExtension(string key) : MarkupExtension
{
    public string Key { get; set; } = key;

    public override object ProvideValue(IServiceProvider serviceProvider) => Loc.Observe(Key).ToBinding();
}
