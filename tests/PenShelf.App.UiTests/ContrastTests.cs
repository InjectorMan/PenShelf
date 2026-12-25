using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using PenShelf.App.Theming;
using PenShelf.App.ViewModels;
using PenShelf.App.Views;
using static PenShelf.App.UiTests.Fakes.TestCatalog;
using static PenShelf.App.UiTests.MainWindowTests;

namespace PenShelf.App.UiTests;

/// <summary>
/// Color contrast of the app's own palette (Styles/Palette.axaml) against the real theme backgrounds, in every theme
/// variant: WCAG 2.2 1.4.3 (text 4.5:1) and 1.4.11 (UI component boundaries 3:1). Plus the wiring: views use the
/// palette instead of dimming with Opacity, and filter labels show their state by a fill and a check mark, not by
/// transparency (1.4.1).
/// </summary>
public sealed class ContrastTests
{
    private const double Text = 4.5;
    private const double NonText = 3.0;

    private static readonly string[] States = ["Older", "Unknown", "Duplicate"];

    public static TheoryData<string> Variants => ["Light", "Dark", "HighContrastDark", "HighContrastLight"];

    [Fact]
    public void Ratio_MatchesTheWcagFormula()
    {
        Assert.Equal(21, Contrast.Ratio(Colors.Black, Colors.White), 2);
        Assert.Equal(1, Contrast.Ratio(Colors.White, Colors.White), 2);
        Assert.Equal(4.61, Contrast.Ratio(Color.Parse("#757575"), Colors.White), 2);
        Assert.Equal(Contrast.Ratio(Colors.White, Colors.Red), Contrast.Ratio(Colors.Red, Colors.White));
    }

    [AvaloniaTheory]
    [MemberData(nameof(Variants))]
    public async Task Palette_MeetsWcagContrast(string variant)
    {
        await using var ui = await UiSession.StartAsync(nameof(Palette_MeetsWcagContrast) + "-" + variant);
        var window = ui.Window;
        window.RequestedThemeVariant = ToVariant(variant);

        var windowBg = Solid(window.Background, Colors.White);
        var dialogBg = Resolve(window, "PenShelf.Dialog", windowBg);
        // The rows sit on the list's own background, not the window's.
        var listBg = Solid(ui.Single<CatalogPanel>().GetVisualDescendants().OfType<ListBox>().First().Background, windowBg);
        var foreground = Resolve(window, "SystemControlForegroundBaseHighBrush", windowBg);
        var failures = new List<string>();

        void Check(string what, Color fore, Color back, double min)
        {
            var ratio = Contrast.Ratio(fore, back);
            if (ratio < min)
                failures.Add($"{what}: {fore} on {back} is {ratio:0.00}:1, needs {min}:1");
        }

        Color Palette(string name) => Resolve(window, "PenShelf." + name, windowBg);

        var badgeText = Palette("BadgeText");
        foreach (var state in States)
        {
            Check($"badge text on {state}", badgeText, Resolve(window, $"PenShelf.Badge.{state}", windowBg), Text);
        }

        var secondary = Resolve(window, "PenShelf.SecondaryText", windowBg);
        Check("secondary text", secondary, windowBg, Text);
        Check("secondary text in a list row", secondary, listBg, Text);
        Check("secondary text in a dialog", secondary, dialogBg, Text);
        Check("search box hint", secondary, Palette("Quiet"), Text);
        Check("search box hint under the mouse", secondary, Palette("QuietHover"), Text);
        // Text on the app's own surfaces, each with every background it appears on.
        (string Text, string[] On)[] pairs =
        [
            ("PrimaryText", ["Primary", "PrimaryHover"]),
            ("AccentText", ["CardHover", "CardSelected"]),
            ("NoticeText", ["Notice"]),
            ("NoticeButtonText", ["NoticeButton", "NoticeButtonHover"]),
            ("UpdateButtonText", ["UpdateButton", "UpdateButtonHover"]),
            ("ChipText", ["Chip", "Quiet", "QuietHover"]),
            ("ChipSelectedText", ["ChipSelected"]),
            ("DangerText", ["Danger", "DangerHover"]),
            ("SecondaryText", ["Sidebar", "NavSelected", "Surface", "CardHover", "StickerFree", "Quiet"]),
        ];
        foreach (var (text, backgrounds) in pairs)
            foreach (var on in backgrounds) Check($"{text} on {on}", Palette(text), Palette(on), Text);
        Check("accent text on the page", Palette("AccentText"), windowBg, Text);
        foreach (var on in new[] { "Sidebar", "NavSelected", "Surface" })
            Check($"text on {on}", foreground, Palette(on), Text);
        // The free space bar and the icons in the sidebar.
        Check("progress bar", Palette("AccentText"), Palette("Track"), NonText);
        Check("sidebar icon", Palette("AccentText"), Palette("NavSelected"), NonText);
        Check("note instead of a cover", Palette("CoverMark"), Palette("CoverFill"), NonText);
        Check("tip of the pen", Palette("PenTip"), Palette("Primary"), NonText);
        // Selected rows switch secondary text to the main text color (Badges.axaml).
        Check("text in a selected row", foreground,
            Resolve(window, "SystemControlHighlightListAccentLowBrush", windowBg), Text);
        Check("text in a selected row under the mouse", foreground,
            Resolve(window, "SystemControlHighlightListAccentMediumBrush", windowBg), Text);
        Check("error text", Resolve(window, "PenShelf.ErrorText", windowBg), windowBg, Text);
        Check("frame of a flag, scroll bar", Resolve(window, "PenShelf.DialogBorder", windowBg), windowBg, NonText);
        Check("focus ring", foreground, windowBg, NonText);

        Assert.True(failures.Count == 0, variant + ":\n" + string.Join("\n", failures));
    }

    [AvaloniaFact]
    public async Task Views_UseThePalette_InsteadOfOpacity()
    {
        await using var ui = await UiSession.StartAsync(nameof(Views_UseThePalette_InsteadOfOpacity));
        await ui.ConnectAsync(FirstPen(ui));
        await ui.WaitUntil(() => ui.PenRows().Count > 0 && ui.CatalogBadge(Doprava) is not null, "pen matched");

        var dimmed = ui.Window.GetVisualDescendants().OfType<TextBlock>()
            .Where(t => t.IsEffectivelyVisible && t.Opacity < 1)
            .Select(t => $"{t.Name} '{t.Text}' at {t.Opacity}").ToList();
        Assert.Empty(dimmed);

        var secondary = Resolve(ui.Window, "PenShelf.SecondaryText", Colors.White);
        var details = ui.Single<CatalogPanel>().GetVisualDescendants().OfType<TextBlock>()
            .First(t => t.IsEffectivelyVisible && t.Classes.Contains("secondary"));
        Assert.Equal(secondary, Solid(details.Foreground, Colors.White));
        var hint = ui.SearchBox.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "PART_Placeholder");
        Assert.Equal(secondary, Solid(hint.Foreground, Colors.White));

        var row = ui.CatalogRows().First();
        ui.Click(row);
        await ui.WaitUntil(() => row.IsSelected, "row selected");
        var selectedDetails = row.GetVisualDescendants().OfType<TextBlock>()
            .First(t => t.IsEffectivelyVisible && t.Classes.Contains("secondary"));
        Assert.Equal(Resolve(ui.Window, "SystemControlForegroundBaseHighBrush", Colors.White),
            Solid(selectedDetails.Foreground, Colors.White));
    }

    /// <summary>The soft fills alone are hard to see, and in high contrast there are none.</summary>
    [AvaloniaTheory]
    [MemberData(nameof(Variants))]
    public async Task WhatIsSelected_HasALine(string variant)
    {
        await using var ui = await UiSession.StartAsync(nameof(WhatIsSelected_HasALine) + "-" + variant);
        ui.Window.RequestedThemeVariant = ToVariant(variant);
        var background = Solid(ui.Window.Background, Colors.White);
        var row = ui.CatalogRows().First();
        ContentPresenter Presenter() =>
            row.GetVisualDescendants().OfType<ContentPresenter>().First(p => p.Name == "PART_ContentPresenter");
        Border Mark(string page) => ui.Window.GetVisualDescendants().OfType<RadioButton>().Single(b => b.Name == page)
            .GetVisualDescendants().OfType<Border>().Single(b => b.Name == "PART_Mark");
        double Ratio(IBrush? brush) => Contrast.Ratio(Solid(brush ?? Brushes.Transparent, background), background);
        Assert.InRange(Ratio(Presenter().BorderBrush), 1, 1.01);

        ui.Click(row);
        await ui.WaitUntil(() => row.IsSelected, "row selected");
        await ui.SettleAsync();
        ui.Screenshot("selected");

        Assert.True(Ratio(Presenter().BorderBrush) >= NonText && Presenter().BorderThickness.Left > 0, "selected card");
        Assert.True(Contrast.Ratio(Solid(Presenter().BorderBrush, background), Solid(Presenter().Background, background)) >= NonText,
            "line around the fill of the card");
        Assert.True(Ratio(Mark("LibraryNav").Background) >= NonText, "shown page");
        Assert.InRange(Ratio(Mark("PenNav").Background), 1, 1.01);
        if (!variant.StartsWith("HighContrast", StringComparison.Ordinal)) return; // elsewhere the hint in it is enough
        var search = ui.SearchBox.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "PART_BorderElement");
        Assert.True(Ratio(search.BorderBrush) >= NonText, "search box");
    }

    [AvaloniaFact]
    public async Task FilterLabel_IsQuiet_UntilSelected_ThenInvertedWithACheckMark()
    {
        await using var ui = await UiSession.StartAsync(nameof(FilterLabel_IsQuiet_UntilSelected_ThenInvertedWithACheckMark));
        await ui.ConnectAsync(FirstPen(ui));
        await ui.WaitUntil(() => ui.CatalogBadge(Doprava) is not null, "pen matched");

        var chip = ui.Single<CatalogPanel>().GetVisualDescendants().OfType<ToggleButton>()
            .First(b => b.Classes.Contains("chip") && b.IsEffectivelyVisible);
        var part = chip.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "PART_Chip");

        Assert.Equal(1, chip.Opacity);
        Assert.Equal(Resolve(ui.Window, "PenShelf.Chip", Colors.White), Solid(part.Background, Colors.White));

        ui.Click(chip);
        await ui.WaitUntil(() => chip.IsChecked == true, "label selected");
        Assert.Equal(Resolve(ui.Window, "PenShelf.ChipSelected", Colors.White), Solid(part.Background, Colors.White));
        Assert.StartsWith("✓", chip.GetVisualDescendants().OfType<TextBlock>().First().Text);
        ui.Screenshot("chips-selected");
    }

    [AvaloniaTheory]
    [MemberData(nameof(Variants))]
    public async Task Screenshot_PerTheme(string variant)
    {
        await using var ui = await UiSession.StartAsync(nameof(Screenshot_PerTheme) + "-" + variant);
        ui.Window.RequestedThemeVariant = ToVariant(variant);
        await ui.ConnectAsync(FirstPen(ui));
        await ui.WaitUntil(() => ui.PenRows().Count > 0 && ui.CatalogBadge(Doprava) is not null, "pen matched");
        ui.Show(AppPage.Library);
        ui.Screenshot("theme-" + variant);
    }

    private static ThemeVariant ToVariant(string name) => name switch
    {
        "Light" => ThemeVariant.Light,
        "Dark" => ThemeVariant.Dark,
        "HighContrastDark" => ContrastTheme.HighContrastDark,
        "HighContrastLight" => ContrastTheme.HighContrastLight,
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
    };

    /// <summary>A brush resource as the window sees it in its theme, blended over <paramref name="under"/>.</summary>
    private static Color Resolve(Control scope, string key, Color under)
    {
        Assert.True(scope.TryFindResource(key, scope.ActualThemeVariant, out var value), $"resource {key} not found");
        return value switch
        {
            Color color => Contrast.Over(color, under),
            IBrush brush => Solid(brush, under),
            _ => throw new InvalidOperationException($"{key} is {value?.GetType().Name}"),
        };
    }

    private static Color Solid(IBrush? brush, Color under)
    {
        var solid = Assert.IsAssignableFrom<ISolidColorBrush>(brush);
        var c = solid.Color;
        var withOpacity = Color.FromArgb((byte)Math.Round(c.A * solid.Opacity), c.R, c.G, c.B);
        return Contrast.Over(withOpacity, under);
    }
}

/// <summary>WCAG 2.x relative luminance and contrast ratio.</summary>
internal static class Contrast
{
    public static double Ratio(Color a, Color b)
    {
        var la = Luminance(a);
        var lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    /// <summary>A translucent color as it looks on top of an opaque one.</summary>
    public static Color Over(Color top, Color under)
    {
        var a = top.A / 255.0;
        byte Mix(byte t, byte u) => (byte)Math.Round((t * a) + (u * (1 - a)));
        return Color.FromRgb(Mix(top.R, under.R), Mix(top.G, under.G), Mix(top.B, under.B));
    }

    private static double Luminance(Color c)
    {
        static double Channel(byte v)
        {
            var s = v / 255.0;
            return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        return (0.2126 * Channel(c.R)) + (0.7152 * Channel(c.G)) + (0.0722 * Channel(c.B));
    }
}
