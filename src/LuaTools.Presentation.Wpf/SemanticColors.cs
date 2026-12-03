using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;

namespace LuaTools.Presentation;

/// <summary>
/// Semantic color names emitted by view-models and infrastructure status properties
/// ("muted", "warning", …) resolved to the app's theme-aware resources. Consumers bind by
/// KEY wherever possible (<see cref="TokenKey"/> → SetResourceReference / DynamicResource):
/// the shared brush resources carry a DynamicResource inside, and once a sealed Setter or a
/// detached element claims them as inheritance context, the object reads Transparent forever —
/// so the shared brush OBJECT must never be handed between elements in code.
/// </summary>
internal static class SemanticColors
{
    // token → (brush resource key for live binding, theme color key for concrete snapshots)
    private static readonly IReadOnlyDictionary<string, (string Brush, string Color)> Keys =
        new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase)
        {
            ["muted"] = ("MutedTextBrush", "LuaThemeMutedText"),
            ["neutral"] = ("MutedTextBrush", "LuaThemeMutedText"),
            ["faint"] = ("FaintTextBrush", "LuaThemeFaintText"),
            ["warning"] = ("WarningBrush", "LuaThemeWarningText"),
            ["danger"] = ("DangerBrush", "LuaThemeDangerText"),
            ["info"] = ("InfoBrush", "LuaThemeInfoText"),
            ["infoLight"] = ("AccentLightBrush", "LuaThemeAccentLight"),
            ["accent"] = ("AccentBrush", "LuaThemeAccent"),
            ["success"] = ("SuccessBrush", "LuaThemeSuccessText"),
        };

    /// <summary>Token → the brush RESOURCE KEY; bind it with SetResourceReference/DynamicResource
    /// so the brush resolves in the consuming element's own context (live theme tracking and immune
    /// to the dead-anchor problem). Null when <paramref name="token"/> isn't known.</summary>
    public static string? TokenKey(string? token) =>
        token is not null && Keys.TryGetValue(token, out var k) ? k.Brush : null;

    /// <summary>Token → a FRESH SolidColorBrush whose Color holds its own live DynamicResource
    /// (built by parsing — the public API has no SetResourceReference for Freezables). Anchored to
    /// whichever element consumes it, so it always resolves in the right context and follows theme
    /// swaps — unlike the shared resource brush, which reads Transparent once dead-anchored.
    /// Fallback: a concrete snapshot of the theme color; null only when the token is unknown.</summary>
    public static Brush? TokenBrush(string? token)
    {
        if (token is null || !Keys.TryGetValue(token, out var k)) return null;
        try
        {
            return (SolidColorBrush)XamlReader.Parse(
                "<SolidColorBrush xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
                $"Color='{{DynamicResource {k.Color}}}'/>");
        }
        catch (XamlParseException) { /* fall through to the concrete snapshot */ }

        return System.Windows.Application.Current?.TryFindResource(k.Color) is Color color
            ? new SolidColorBrush(color)
            : null;
    }
}
