using System.Windows;
using System.Windows.Media;

namespace LuaTools.Presentation;

/// <summary>
/// Semantic color names emitted by view-models and infrastructure status properties
/// ("muted", "warning", …) resolved to the app's theme-aware brush resources. The returned
/// brush carries its own DynamicResource, so it follows light/dark swaps without the VM
/// knowing the theme — replacing the old literal-hex path whose colors were dark-tuned and
/// read dim on mica (and washed out on light).
/// </summary>
internal static class SemanticColors
{
    private static readonly IReadOnlyDictionary<string, string> Keys =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["muted"] = "MutedTextBrush",
            ["neutral"] = "MutedTextBrush",
            ["faint"] = "FaintTextBrush",
            ["warning"] = "WarningBrush",
            ["danger"] = "DangerBrush",
            ["info"] = "InfoBrush",
            ["infoLight"] = "AccentLightBrush",
            ["accent"] = "AccentBrush",
            ["success"] = "SuccessBrush",
        };

    /// <summary>Token → the live theme brush; null when <paramref name="token"/> isn't known
    /// or the resource isn't available yet (early startup, headless tests).</summary>
    public static Brush? TokenBrush(string? token) =>
        token is not null
        && Keys.TryGetValue(token, out var key)
        && System.Windows.Application.Current?.TryFindResource(key) is Brush brush
            ? brush
            : null;
}
