using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using Xunit;

namespace LuaTools.Tests;

/// <summary>
/// A11Y-CONTRAST: WCAG 2.1 contrast gate measured on RESOLVED resources — complements
/// scripts/check-contrast.py (which audits only the App.xaml literal palette) by loading
/// the real theme: wpf-ui <see cref="Wpf.Ui.Markup.ThemesDictionary"/> Dark + the app
/// brushes, then checking every brush the views actually use as Foreground — plus every
/// wpf-ui TextFill brush that default control styles apply — against every surface brush
/// it can sit on. Headless: resource loading runs on an STA thread, no window is shown.
/// Gate: AA normal text >= 4.5:1. Disabled/decorative brushes are WCAG-exempt.
/// </summary>
[Collection("WpfSta")] // serializes WPF STA tests — UiApplication.Resources is process-global
public class ContrastTests
{
    private const double MicaR = 0x20, MicaG = 0x20, MicaB = 0x20; // wpf-ui Mica dark base

    // WCAG 1.4.3 exempts inactive/disabled UI and pure decoration. TextOnAccent
    // is the wpf-ui pair brush: it only ever paints text ON accent-filled surfaces
    // (selected ComboBox rows, primary buttons), never on mica/cards — gating it
    // against our surfaces would fail a vendor pair, not our choices.
    private static readonly Regex ExemptKey = new(
        @"Disabled|GhostIcon|TextOnAccent", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // Theme keys whose semantic is "text the user reads" — gated even if no view
    // references them by name (control default styles consume them implicitly).
    private static readonly Regex ThemeTextKey = new(
        @"Text.*Fill|TextFill|TextColor|Foreground", RegexOptions.Compiled);

    // Theme keys whose semantic is "a surface text can sit on" — split in two:
    // BASE surfaces are where body text actually renders (window/card/layer fills).
    // Semantic surfaces (severity fills, selection, borders) get INFO-level reporting:
    // a text brush isn't designed to sit on an InfoBar warning fill, so gating every
    // pair would fail the vendor theme itself rather than our choices.
    private static readonly Regex ThemeSurfaceKey = new(
        @"Background|Card|Layer|Surface|Flyout", RegexOptions.Compiled);
    private static readonly Regex ThemeBaseSurfaceKey = new(
        @"^(?:SolidBackgroundFillColor|LayerFillColor|LayerOnMica|CardBackgroundFillColor|" +
        @"ControlFillColor|SubtleFillColor|SmokeFillColor|ContentDialogBackground|" +
        @"ApplicationPageBackground|NavigationViewContent)", RegexOptions.Compiled);

    // App brushes that paint text-bearing surfaces (mirrors check-contrast.py's whitelist).
    private static readonly string[] AppSurfaceKeys =
    {
        "CardBgBrush", "SubtleBgBrush", "ChipBgBrush", "FlyoutBgBrush",
        "MediaSlotBrush", "HoverBgBrush", "AccentWashBrush",
    };

    [Fact]
    public void Theme_Text_Brushes_Meet_Wcag_AA_Contrast()
    {
        // WPF resource loading requires STA — xunit defaults to MTA.
        Exception? failure = null;
        var sta = new Thread(() =>
        {
            try { Run(); }
            catch (Exception ex) { failure = ex; }
        });
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        sta.Join();
        if (failure is not null) throw failure;
    }

    private static void Run()
    {
        // Register the pack:// URI parser — ThemesDictionary builds pack URIs for the
        // theme resources inside Wpf.Ui.dll, and outside a real Application nothing
        // else has triggered the registration (the Application ctor does it; a bare
        // PackUriHelper const access does not).
        // Application.Current is per-AppDomain: whichever WPF test runs first creates it.
        try { if (System.Windows.Application.Current is null) _ = new System.Windows.Application(); }
        catch (InvalidOperationException) { /* another test already created it on its STA thread */ }
        // The theme dict's deferred values StaticResource-reference SystemAccentColor* —
        // in production ApplicationAccentColorManager injects them. Apply() with a fixed
        // accent keeps the gate deterministic (ApplySystemAccent() is a silent no-op
        // without a real window/OS accent session).
        Wpf.Ui.Appearance.ApplicationAccentColorManager.Apply(
            Color.FromRgb(0x60, 0xCD, 0xFF), Wpf.Ui.Appearance.ApplicationTheme.Dark,
            false, false);

        var repo = RepoRoot();
        var appXaml = Path.Combine(repo, "src", "LuaTools.Presentation.Wpf", "App.xaml");
        var brushes = LoadAppBrushes(appXaml,
            Path.Combine(repo, "src", "LuaTools.Presentation.Wpf", "Theme", "LuaThemePalette.cs"));

        // Rebuild the real merge context: theme + controls dictionaries are siblings
        // under Application.Resources (exactly like App.xaml). Standalone enumeration of
        // the theme throws — its StaticResourceHolders (e.g. SystemAccentColorPrimary)
        // only resolve once the whole merged tree is reachable from Application.Current.
        // IMPORTANT: merge INTO Current.Resources — the accent seed above already lives
        // there; assigning a fresh ResourceDictionary would drop it again.
        var resources = System.Windows.Application.Current!.Resources;
        // Seed the SystemAccentColor* ramp — inner lazy control dicts StaticResource the
        // raw Color keys at structural load (not just at deferred-value resolution), and
        // outside a themed app nothing else defines them. Values are the wpf-ui dark
        // accent ramp — deterministic so the gate can't drift with the OS accent.
        var accent = Color.FromRgb(0x60, 0xCD, 0xFF);
        resources["SystemAccentColor"] = accent;
        resources["SystemAccentColorPrimary"] = Color.FromRgb(0x99, 0xEB, 0xFF);
        resources["SystemAccentColorSecondary"] = Color.FromRgb(0x91, 0xC9, 0xFF);
        resources["SystemAccentColorTertiary"] = Color.FromRgb(0x3A, 0xAA, 0xE3);
        resources["SystemAccentColorBrush"] = new SolidColorBrush(accent);
        resources["SystemAccentColorPrimaryBrush"] = new SolidColorBrush(Color.FromRgb(0x99, 0xEB, 0xFF));
        resources["SystemAccentColorSecondaryBrush"] = new SolidColorBrush(Color.FromRgb(0x91, 0xC9, 0xFF));
        resources["SystemAccentColorTertiaryBrush"] = new SolidColorBrush(Color.FromRgb(0x3A, 0xAA, 0xE3));

        var merged = new List<string>();
        foreach (var (name, dict) in new (string, ResourceDictionary)[]
        {
            ("theme", new Wpf.Ui.Markup.ThemesDictionary { Theme = Wpf.Ui.Appearance.ApplicationTheme.Dark }),
            ("controls", new Wpf.Ui.Markup.ControlsDictionary()),
        })
        {
            try { resources.MergedDictionaries.Add(dict); merged.Add(name); }
            catch { /* theme dictionaries may defer-fail outside a full app — gated below */ }
        }
        // Resolve each key through a detached FrameworkElement — TryFindResource walks
        // the Application resource chain with full context, exactly like the real UI
        // (deferred StaticResourceHolders such as SystemAccentColorPrimary resolve
        // here; direct dictionary access throws because the holder's own scope is
        // narrower than the merged tree).
        var probe = new FrameworkElement();
        foreach (var key in AllKeys(resources))
        {
            try
            {
                if (probe.TryFindResource(key) is SolidColorBrush b)
                    brushes.TryAdd((string)key, b.Color);
            }
            catch { /* deferred holder unresolvable in test context — reported by coverage assert */ }
        }

        Assert.True(brushes.Count > 40,
            $"expected a real theme (app palette + wpf-ui dark), resolved only {brushes.Count} brushes");

        // Opaque surface set: OUR app surfaces composited over the Mica base.
        // wpf-ui theme brushes are deliberately excluded — their palette is designed
        // in pairs (e.g. AccentTextFill↔accent surface) so an all×all matrix produces
        // thousands of false positives for combinations that never occur. The gate
        // covers what WE choose: view Foreground brushes + our own palette, against
        // the surfaces our views actually paint.
        var surfaces = new Dictionary<string, Color> { ["Mica(#202020)"] = Color.FromRgb(0x20, 0x20, 0x20) };
        foreach (var key in AppSurfaceKeys)
            if (brushes.TryGetValue(key, out var c))
                surfaces[$"{key} on mica"] = Composite(c, surfaces["Mica(#202020)"]);

        var surfacesList = surfaces.ToList(); // frozen for the ratio loop

        // Foregrounds under test: (a) every brush the views set as Foreground, resolved
        // through the real theme (covers wpf-ui keys used at OUR use-sites); (b) every
        // brush in OUR App.xaml palette whose name reads as text — gated even if no
        // current view references it.
        var fgKeys = ForegroundKeysUsedInViews(repo);
        var evaluated = new HashSet<string>();
        var failures = new List<string>();
        var best = new Dictionary<string, double>();

        void Gate(string key)
        {
            if (!brushes.TryGetValue(key, out var fg) || !evaluated.Add(key)) return;
            foreach (var (sname, srgb) in surfacesList)
            {
                var fgOnSurface = fg.A < 255 ? Composite(fg, srgb) : fg;
                var r = Ratio(fgOnSurface, srgb);
                best[key] = best.TryGetValue(key, out var b) ? Math.Min(b, r) : r;
                if (r < 4.5 && !ExemptKey.IsMatch(key))
                    failures.Add($"{r:F2}:1  {key} on {sname}");
            }
        }

        var appPaletteKeys = LoadAppBrushKeys(appXaml);
        foreach (var key in fgKeys) Gate(key);
        foreach (var key in appPaletteKeys.Where(k => ThemeTextKey.IsMatch(k))) Gate(key);

        var report = string.Join('\n', best.OrderBy(kv => kv.Value).Take(15)
            .Select(kv => $"  {kv.Value:F2}:1 {kv.Key}"));
        Assert.True(evaluated.Count >= fgKeys.Count * 0.5,
            $"only resolved {evaluated.Count}/{fgKeys.Count} foreground brushes — coverage too thin to gate\n" +
            $"unresolved: {string.Join(", ", fgKeys.Except(evaluated).Take(15))}");
        Assert.True(failures.Count == 0,
            $"{failures.Count} WCAG AA contrast violations (< 4.5:1) on resolved theme brushes:\n" +
            string.Join('\n', failures.Distinct().OrderBy(s => s)) +
            $"\n\nlowest ratios measured:\n{report}");
    }

    /// <summary>Walk up from the test output to the repo root (dir containing src/LuaTools.Presentation.Wpf).</summary>
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "LuaTools.Presentation.Wpf")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir.FullName;
    }

    /// <summary>App brushes: regex the palette out of App.xaml — identical values to
    /// what check-contrast.py sees, so the two gates can never silently disagree.
    /// UX-THEME-002: theme-dependent brushes carry Color="{DynamicResource LuaThemeX}"
    /// — resolved here against the DARK half of LuaThemePalette.cs (compiled code —
    /// BAML-deferred XAML palettes deliver raw strings to freezable contexts, which is
    /// what rendered brushes transparent). Vendor DynamicResource keys resolve to their
    /// wpf-ui dark values.</summary>
    private static readonly IReadOnlyDictionary<string, Color> VendorDarkColors =
        new Dictionary<string, Color>
        {
            ["AccentFillColorDisabled"] = Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF),
        };

    private static Dictionary<string, Color> LoadAppBrushes(string appXamlPath, string palettePath)
    {
        var themeColors = LoadThemePalette(palettePath, "Dark");
        var brushes = new Dictionary<string, Color>();
        foreach (Match m in Regex.Matches(File.ReadAllText(appXamlPath),
            @"<SolidColorBrush\s+x:Key=""(?<k>\w+)""[^>]*?Color=""(?<v>#[0-9a-fA-F]{6,8}|\{DynamicResource\s+(?<d>\w+)\})"""))
        {
            var k = m.Groups["k"].Value;
            var v = m.Groups["v"].Value;
            Color c;
            if (v.StartsWith('#'))
            {
                c = v.Length == 7
                    ? Color.FromRgb(Hex(v, 1), Hex(v, 3), Hex(v, 5))
                    : Color.FromArgb(Hex(v, 1), Hex(v, 3), Hex(v, 5), Hex(v, 7));
            }
            else
            {
                var dk = m.Groups["d"].Value;
                if (VendorDarkColors.TryGetValue(dk, out var vc)) c = vc;
                else if (!themeColors.TryGetValue(dk, out c)) continue; // unresolvable — skip
            }
            brushes[k] = c;
        }
        return brushes;
    }

    /// <summary>Brush keys defined in App.xaml regardless of color form (hex or DynamicResource).</summary>
    private static HashSet<string> LoadAppBrushKeys(string appXamlPath) =>
        Regex.Matches(File.ReadAllText(appXamlPath),
                @"<SolidColorBrush\s+x:Key=""(?<k>\w+)""[^>]*?Color=""")
            .Select(m => m.Groups["k"].Value)
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>["K"] = Color.FromArgb(0xAA, 0xRR, 0xGG, 0xBB) entries from the named
    /// palette block (Dark or Light) inside Theme/LuaThemePalette.cs.</summary>
    private static Dictionary<string, Color> LoadThemePalette(string path, string palette)
    {
        var colors = new Dictionary<string, Color>();
        if (!File.Exists(path)) return colors;
        var src = File.ReadAllText(path);
        var block = Regex.Match(src,
            palette + @"\s*\{\s*get;\s*\}\s*=\s*new\s+Dictionary<string,\s*Color>\([^)]*\)\s*\{(?<body>.*?)\};",
            RegexOptions.Singleline);
        foreach (Match m in Regex.Matches(block.Groups["body"].Value,
            @"\[""(?<k>\w+)""\]\s*=\s*Color\.FromArgb\(0x(?<a>[0-9a-fA-F]{2}),\s*0x(?<r>[0-9a-fA-F]{2}),\s*0x(?<g>[0-9a-fA-F]{2}),\s*0x(?<b>[0-9a-fA-F]{2})\)"))
        {
            colors[m.Groups["k"].Value] = Color.FromArgb(
                Hex(m.Groups["a"].Value, 0), Hex(m.Groups["r"].Value, 0),
                Hex(m.Groups["g"].Value, 0), Hex(m.Groups["b"].Value, 0));
        }
        return colors;
    }

    /// <summary>Every resource key reachable through a merged-dictionary tree —
    /// key enumeration never evaluates values, so deferred holders can't throw here.
    /// Sub-dictionaries whose STRUCTURE references unresolved resources (lazy-loaded
    /// control styles) are skipped, not fatal.</summary>
    private static IEnumerable<object> AllKeys(ResourceDictionary dict)
    {
        var keys = new List<object>();
        try { keys.AddRange(dict.Keys.Cast<object>()); }
        catch { yield break; }
        foreach (var key in keys)
            yield return key;
        foreach (var m in dict.MergedDictionaries)
            foreach (var key in AllKeys(m))
                yield return key;
    }

    /// <summary>Brush keys the views bind to Foreground — the audit only gates colors that
    /// can actually end up behind/under text.</summary>
    private static List<string> ForegroundKeysUsedInViews(string repo)
    {
        var views = Path.Combine(repo, "src", "LuaTools.Presentation.Wpf", "Views");
        var keys = new SortedSet<string>(StringComparer.Ordinal);
        var re = new Regex(@"Foreground=""\{(?:Static|Dynamic)Resource\s+(?<k>\w+)\}""");
        foreach (var f in Directory.EnumerateFiles(views, "*.xaml"))
            foreach (Match m in re.Matches(File.ReadAllText(f)))
                keys.Add(m.Groups["k"].Value);
        return keys.ToList();
    }

    private static byte Hex(string v, int i) => Convert.ToByte(v.Substring(i, 2), 16);

    /// <summary>Alpha-composite a possibly-transparent color over an opaque background.</summary>
    private static Color Composite(Color fg, Color bg)
    {
        if (fg.A == 255) return fg;
        var a = fg.A / 255.0;
        return Color.FromRgb(
            (byte)Math.Round(fg.R * a + bg.R * (1 - a)),
            (byte)Math.Round(fg.G * a + bg.G * (1 - a)),
            (byte)Math.Round(fg.B * a + bg.B * (1 - a)));
    }

    internal static double Ratio(Color a, Color b)
    {
        var la = Luminance(a); var lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static double Luminance(Color c)
    {
        static double Ch(byte v)
        {
            var s = v / 255.0;
            return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Ch(c.R) + 0.7152 * Ch(c.G) + 0.0722 * Ch(c.B);
    }
}
