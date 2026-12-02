using System.Windows;
using System.Windows.Media;
using Xunit;

namespace LuaTools.Tests;

/// <summary>
/// UI-0101 regression: the app retints WPF-UI's internal accent via
/// <see cref="App.ApplyVioletAccent"/>. Two non-obvious invariants this locks in:
/// <list type="number">
///   <item>The violet ramp must land in <see cref="Wpf.Ui.UiApplication"/>.Current.Resources —
///   a DIFFERENT dictionary than Application.Resources. If a future refactor writes the
///   accent into the app dictionary, WPF-UI templates keep rendering stock blue.</item>
///   <item>WPF-UI's primary-button recipe pairs the accent fill with the regular
///   TextFillColor* brushes (white in dark theme), so every accent fill a button can rest
///   on must stay dark enough for white text — a light fill fails WCAG AA silently.</item>
/// </list>
/// </summary>
[Collection("WpfSta")] // serializes WPF STA tests — UiApplication.Resources is process-global
public class AccentRampTests
{
    [Fact]
    public void Violet_Accent_Lands_In_UiApplication_And_Keeps_OnAccent_Contrast()
    {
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
        // Application.Current is per-AppDomain: whichever WPF test runs first creates it.
        try { if (System.Windows.Application.Current is null) _ = new System.Windows.Application(); }
        catch (InvalidOperationException) { /* another test already created it on its STA thread */ }
        App.ApplyVioletAccent();

        var res = System.Windows.Application.Current!.Resources;
        res.MergedDictionaries.Add(new Wpf.Ui.Markup.ThemesDictionary { Theme = Wpf.Ui.Appearance.ApplicationTheme.Dark });
        res.MergedDictionaries.Add(new Wpf.Ui.Markup.ControlsDictionary());
        var probe = new FrameworkElement();

        var uiRes = Wpf.Ui.UiApplication.Current.Resources;

        // 1) The violet ramp lives in the WPF-UI dictionary, not stock blue.
        Assert.Equal(Color.FromRgb(0x8b, 0x5c, 0xf6), (Color)uiRes["SystemAccentColor"]!);
        Assert.Equal(Color.FromRgb(0x6d, 0x28, 0xd9), (Color)uiRes["SystemAccentColorSecondary"]!);

        // 2) What the primary-button label actually renders with in the dark theme:
        // the regular text-fill brush (white) on the accent fill — not TextOnAccent*.
        // Gate every accent fill it can rest on (rest/hover) against that white.
        var text = ResolveBrush(probe, "TextFillColorPrimaryBrush");
        var mica = Color.FromRgb(0x20, 0x20, 0x20);
        foreach (var fillKey in new[] { "AccentFillColorDefaultBrush", "AccentFillColorSecondaryBrush", "AccentFillColorTertiaryBrush" })
        {
            var fill = (SolidColorBrush)uiRes[fillKey]!;
            var opaque = fill.Color.A < 255 ? Composite(fill.Color, mica) : fill.Color;
            var ratio = ContrastTests.Ratio(text.Color, opaque);
            Assert.True(ratio >= 4.5,
                $"white button text on {fillKey} ({fill.Color}) is {ratio:F2}:1 — accent ramp too light for the vendor pairing");
        }

        // 3) Accent-colored text (links, emphasis) must stay light enough to read on mica.
        var accentText = (SolidColorBrush)uiRes["AccentTextFillColorPrimaryBrush"]!;
        var onMica = ContrastTests.Ratio(accentText.Color, mica);
        Assert.True(onMica >= 4.5,
            $"AccentTextFillColorPrimaryBrush ({accentText.Color}) on mica is {onMica:F2}:1");
    }

    private static SolidColorBrush ResolveBrush(FrameworkElement probe, string key) =>
        Assert.IsType<SolidColorBrush>(probe.TryFindResource(key));

    private static Color Composite(Color fg, Color bg)
    {
        var a = fg.A / 255.0;
        return Color.FromRgb(
            (byte)Math.Round(fg.R * a + bg.R * (1 - a)),
            (byte)Math.Round(fg.G * a + bg.G * (1 - a)),
            (byte)Math.Round(fg.B * a + bg.B * (1 - a)));
    }
}
