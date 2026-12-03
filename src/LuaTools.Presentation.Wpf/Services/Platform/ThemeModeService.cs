using System.Windows;
using System.Windows.Media;
using LuaTools.Application.Abstractions;
using LuaTools.Domain;
using LuaTools.Infrastructure.Configuration;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace LuaTools.Presentation.Services.Platform;

/// <summary>
/// UX-THEME-001/002/003/004: owns the app's Light/Dark/System appearance. "system"
/// hands control to WPF-UI's <see cref="SystemThemeWatcher"/> so OS changes
/// (including high contrast) apply live without restart; "light"/"dark" pin the
/// theme and unwatch.
/// <para>
/// Two resource layers follow the theme: WPF-UI's own dictionary (stock controls)
/// and our <c>LuaTheme*</c> color dictionary (App.xaml brushes resolve their
/// Color via DynamicResource, so one hot-swapped dictionary re-skins every view
/// without touching XAML). Both sync off <see cref="ApplicationThemeManager.Changed"/>,
/// which fires for manual Apply, watcher-driven OS flips, and high contrast alike.
/// The violet accent FILL ramp is theme-independent (<see cref="App.ApplyVioletAccent"/>);
/// only the accent TEXT trio is re-tinted per theme here.
/// </para>
/// </summary>
public sealed class ThemeModeService
{
    private readonly SettingsService _settings;
    private readonly IUiMarshaller _ui;
    private readonly ResourceDictionary _luaColors = new();
    private bool? _luaColorsDark;
    private Window? _window;

    public ThemeModeService(SettingsService settings, IUiMarshaller ui)
    {
        _settings = settings;
        _ui = ui;
        ApplicationThemeManager.Changed += (theme, _) => OnThemeChanged(theme);
    }

    /// <summary>Attach the main window and apply the persisted mode. Call once, after
    /// the window exists but before it is shown — the initial Apply is what prevents
    /// the dark-seed flash on light/system first runs (UX-THEME-005).</summary>
    public void Attach(Window window)
    {
        _window = window;
        System.Windows.Application.Current?.Resources.MergedDictionaries.Add(_luaColors);
        Apply(_settings.ThemeMode);
        // Apply() may no-op when the resolved theme already matches the seed
        // dictionary (Changed never fires) — sync unconditionally so the Lua
        // colors always have a source before the window is shown.
        SyncThemeChrome(ApplicationThemeManager.GetAppTheme());
    }

    /// <summary>Persist + apply a mode change at runtime (no restart needed).</summary>
    public void SetMode(string mode)
    {
        _settings.ThemeMode = ThemeModes.Normalize(mode);
        Apply(_settings.ThemeMode);
    }

    private void Apply(string mode)
    {
        if (_window is null) return;
        switch (mode)
        {
            case ThemeModes.Light:
                SystemThemeWatcher.UnWatch(_window);
                ApplicationThemeManager.Apply(ApplicationTheme.Light, WindowBackdropType.Mica, updateAccent: false);
                break;
            case ThemeModes.Dark:
                SystemThemeWatcher.UnWatch(_window);
                ApplicationThemeManager.Apply(ApplicationTheme.Dark, WindowBackdropType.Mica, updateAccent: false);
                break;
            default: // system — resolve once now, then follow OS changes live
                SystemThemeWatcher.Watch(_window, WindowBackdropType.Mica, updateAccents: false);
                ApplicationThemeManager.ApplySystemTheme(updateAccent: false);
                break;
        }
    }

    /// <summary>Fires inside every ApplicationThemeManager.Apply — manual, watcher,
    /// or system. Syncs our color dictionary and the accent-text brushes to the
    /// RESOLVED theme (GetAppTheme already reflects HighContrast by then).</summary>
    private void OnThemeChanged(ApplicationTheme theme)
    {
        // Watcher callbacks can arrive off the UI thread — marshal defensively.
        if (System.Windows.Application.Current?.Dispatcher?.CheckAccess() == false)
        {
            _ui.Post(() => SyncThemeChrome(theme));
            return;
        }
        SyncThemeChrome(theme);
    }

    private void SyncThemeChrome(ApplicationTheme theme)
    {
        bool dark = IsDarkSurface(theme);
        LoadLuaColors(dark);
        ApplyAccentText(dark);
    }

    /// <summary>Swaps the palette in place on the ALREADY-MERGED dictionary so every
    /// DynamicResource consumer re-resolves live. The colors come from compiled code
    /// (<see cref="LuaThemePalette"/>), never a .Source-loaded dictionary: BAML keeps
    /// values deferred, and a SolidColorBrush's inner DynamicResource evaluated in a
    /// context that can't inflate them (sealed Setter, detached element) receives the
    /// raw "#AARRGGBB" string — the Color DP rejects it and the brush renders
    /// Transparent forever. That is what made the Mode chips empty purple pills.</summary>
    private void LoadLuaColors(bool dark)
    {
        if (_luaColorsDark == dark) return;
        _luaColorsDark = dark;
        _luaColors.Clear();
        foreach (var (key, color) in dark ? LuaThemePalette.Dark : LuaThemePalette.Light)
            _luaColors[key] = color;
    }

    /// <summary>HCBlack keeps the dark palette (light text on black); every other
    /// theme — including HCWhite/HC1/HC2 — uses the light palette.</summary>
    private static bool IsDarkSurface(ApplicationTheme theme) => theme switch
    {
        ApplicationTheme.Dark => true,
        ApplicationTheme.HighContrast =>
            ApplicationThemeManager.GetSystemTheme() == SystemTheme.HCBlack,
        _ => false,
    };

    /// <summary>Accent TEXT must stay readable on the surface: light violet on dark,
    /// deep violet on light. Written to the same dictionary WPF-UI templates resolve
    /// through (see App.ApplyVioletAccent).</summary>
    private static void ApplyAccentText(bool dark)
    {
        var uiRes = Wpf.Ui.UiApplication.Current.Resources;
        uiRes["AccentTextFillColorPrimaryBrush"] =
            new SolidColorBrush(dark ? Color.FromRgb(0xa7, 0x8b, 0xfa) : Color.FromRgb(0x6d, 0x28, 0xd9));
        uiRes["AccentTextFillColorSecondaryBrush"] =
            new SolidColorBrush(dark
                ? Color.FromArgb(0xE6, 0xc4, 0xb5, 0xfd)
                : Color.FromArgb(0xE6, 0x7c, 0x3a, 0xed));
        uiRes["AccentTextFillColorTertiaryBrush"] =
            new SolidColorBrush(dark ? Color.FromRgb(0xa7, 0x8b, 0xfa) : Color.FromRgb(0x7c, 0x3a, 0xed));

        // WPF-UI's tertiary text fill and placeholder brushes are tuned for Fluent surfaces
        // and read dim on our mica cards (download metadata, hints, every TextBox placeholder).
        // Lift them in dark mode only — and REMOVE the overrides on light, since a root-level
        // key would otherwise shadow the stock (correctly dark) light-theme value forever.
        if (dark)
        {
            uiRes["TextFillColorTertiaryBrush"] =
                new SolidColorBrush(Color.FromRgb(0xbf, 0xc3, 0xcc));
            // Placeholders sit one step below tertiary so hints still read as hints.
            var placeholder = new SolidColorBrush(Color.FromRgb(0xa9, 0xb4, 0xc1));
            uiRes["TextPlaceholderColorBrush"] = placeholder;
            uiRes["TextControlPlaceholderForeground"] = placeholder;
        }
        else
        {
            foreach (var key in new[]
                     {
                         "TextFillColorTertiaryBrush", "TextPlaceholderColorBrush",
                         "TextControlPlaceholderForeground",
                     }.Where(k => uiRes.Contains(k)))
            {
                uiRes.Remove(key);
            }
        }
    }
}
