using System.Windows.Media;

namespace LuaTools.Presentation.Services.Platform;

/// <summary>
/// UX-THEME-002: the two <c>LuaTheme*</c> palettes, ported from Theme/*ThemeColors.xaml to
/// compiled code. They must NOT live in BAML: a .Source-loaded ResourceDictionary keeps values
/// deferred, and a brush's inner DynamicResource evaluated from a context that cannot inflate
/// them (sealed Setter, detached element) receives the raw "#AARRGGBB" string — the Color DP
/// rejects it and the brush renders Transparent forever (the invisible-chip bug).
/// </summary>
internal static class LuaThemePalette
{
    public static IReadOnlyDictionary<string, Color> Dark { get; } = new Dictionary<string, Color>(StringComparer.Ordinal)
    {
            ["LuaThemeMutedText"] = Color.FromArgb(0xFF, 0xb3, 0xbe, 0xcb),
            ["LuaThemeBodyText"] = Color.FromArgb(0xFF, 0xd1, 0xd5, 0xdb),
            ["LuaThemeHeadingText"] = Color.FromArgb(0xFF, 0xe5, 0xe7, 0xeb),
            ["LuaThemeFaintText"] = Color.FromArgb(0xFF, 0xa9, 0xb4, 0xc1),
            ["LuaThemeGhostIcon"] = Color.FromArgb(0xFF, 0x4b, 0x55, 0x63),
            ["LuaThemeSoftText"] = Color.FromArgb(0xFF, 0xc9, 0xce, 0xd6),
            ["LuaThemeAccentLight"] = Color.FromArgb(0xFF, 0xc4, 0xb5, 0xfd),
            ["LuaThemeAccent"] = Color.FromArgb(0xFF, 0xa7, 0x8b, 0xfa),
            ["LuaThemeAccentTextPrimary"] = Color.FromArgb(0xFF, 0xc4, 0xb5, 0xfd),
            ["LuaThemeAccentTextSecondary"] = Color.FromArgb(0xE6, 0xc4, 0xb5, 0xfd),
            ["LuaThemeAccentTextTertiary"] = Color.FromArgb(0xFF, 0xa7, 0x8b, 0xfa),
            ["LuaThemeSuccessText"] = Color.FromArgb(0xFF, 0x34, 0xd3, 0x99),
            ["LuaThemeWarningText"] = Color.FromArgb(0xFF, 0xf0, 0xa8, 0x68),
            ["LuaThemeDangerText"] = Color.FromArgb(0xFF, 0xf8, 0x71, 0x71),
            ["LuaThemeInfoText"] = Color.FromArgb(0xFF, 0xa7, 0x8b, 0xfa),
            ["LuaThemeGoldText"] = Color.FromArgb(0xFF, 0xd6, 0xb3, 0x6b),
            ["LuaThemeGoldLight"] = Color.FromArgb(0xFF, 0xe8, 0xc0, 0x7a),
            ["LuaThemePeachText"] = Color.FromArgb(0xFF, 0xf0, 0xb4, 0x8b),
            ["LuaThemeMintText"] = Color.FromArgb(0xFF, 0x6e, 0xe7, 0xa0),
            ["LuaThemeOrangeText"] = Color.FromArgb(0xFF, 0xf9, 0x73, 0x16),
            ["LuaThemeCardBg"] = Color.FromArgb(0x0D, 0xFF, 0xFF, 0xFF),
            ["LuaThemeCardBorder"] = Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF),
            ["LuaThemeSubtleBg"] = Color.FromArgb(0x08, 0xFF, 0xFF, 0xFF),
            ["LuaThemeSubtleBorder"] = Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF),
            ["LuaThemeHoverBg"] = Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF),
            ["LuaThemeCardBorderStrong"] = Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF),
            ["LuaThemeMediaSlot"] = Color.FromArgb(0x11, 0xFF, 0xFF, 0xFF),
            ["LuaThemeWhiteTint0A"] = Color.FromArgb(0x0A, 0xFF, 0xFF, 0xFF),
            ["LuaThemeWhiteTint0F"] = Color.FromArgb(0x0F, 0xFF, 0xFF, 0xFF),
            ["LuaThemeWhiteTint10"] = Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF),
            ["LuaThemeWhiteTint18"] = Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF),
            ["LuaThemeWhiteTint1A"] = Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF),
            ["LuaThemeWhiteTint20"] = Color.FromArgb(0x20, 0xFF, 0xFF, 0xFF),
            ["LuaThemeWhiteTint22"] = Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF),
            ["LuaThemeWhiteTint28"] = Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF),
            ["LuaThemeWhiteTint33"] = Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF),
            ["LuaThemeFlyoutBg"] = Color.FromArgb(0xFF, 0x1c, 0x1c, 0x22),
            ["LuaThemePanelBg"] = Color.FromArgb(0xFF, 0x1f, 0x1f, 0x27),
            ["LuaThemeOverlayCardBg"] = Color.FromArgb(0xCc, 0x14, 0x16, 0x1c),
            ["LuaThemeChipBg"] = Color.FromArgb(0xFF, 0x2a, 0x24, 0x40),
            ["LuaThemeWarningCardBg"] = Color.FromArgb(0xFF, 0x3a, 0x33, 0x20),
            ["LuaThemeSuccessCardBg"] = Color.FromArgb(0xCc, 0x16, 0xa3, 0x4a),
            ["LuaThemeSuccessCardMutedBg"] = Color.FromArgb(0xFF, 0x1e, 0x3a, 0x2a),
            ["LuaThemeDangerCardBg"] = Color.FromArgb(0xCc, 0x1f, 0x14, 0x17),
    };

    public static IReadOnlyDictionary<string, Color> Light { get; } = new Dictionary<string, Color>(StringComparer.Ordinal)
    {
            ["LuaThemeMutedText"] = Color.FromArgb(0xFF, 0x4B, 0x55, 0x63),
            ["LuaThemeBodyText"] = Color.FromArgb(0xFF, 0x1F, 0x29, 0x37),
            ["LuaThemeHeadingText"] = Color.FromArgb(0xFF, 0x11, 0x18, 0x27),
            ["LuaThemeFaintText"] = Color.FromArgb(0xFF, 0x54, 0x59, 0x5F),
            ["LuaThemeGhostIcon"] = Color.FromArgb(0xFF, 0x9C, 0xA3, 0xAF),
            ["LuaThemeSoftText"] = Color.FromArgb(0xFF, 0x4B, 0x55, 0x63),
            ["LuaThemeAccentLight"] = Color.FromArgb(0xFF, 0x6D, 0x28, 0xD9),
            ["LuaThemeAccent"] = Color.FromArgb(0xFF, 0x6D, 0x28, 0xD9),
            ["LuaThemeAccentTextPrimary"] = Color.FromArgb(0xFF, 0x6D, 0x28, 0xD9),
            ["LuaThemeAccentTextSecondary"] = Color.FromArgb(0xE6, 0x7C, 0x3A, 0xED),
            ["LuaThemeAccentTextTertiary"] = Color.FromArgb(0xFF, 0x7C, 0x3A, 0xED),
            ["LuaThemeSuccessText"] = Color.FromArgb(0xFF, 0x16, 0x65, 0x34),
            ["LuaThemeWarningText"] = Color.FromArgb(0xFF, 0x92, 0x40, 0x0E),
            ["LuaThemeDangerText"] = Color.FromArgb(0xFF, 0x99, 0x1B, 0x1B),
            ["LuaThemeInfoText"] = Color.FromArgb(0xFF, 0x6D, 0x28, 0xD9),
            ["LuaThemeGoldText"] = Color.FromArgb(0xFF, 0x6B, 0x4F, 0x00),
            ["LuaThemeGoldLight"] = Color.FromArgb(0xFF, 0x6B, 0x4F, 0x00),
            ["LuaThemePeachText"] = Color.FromArgb(0xFF, 0x7C, 0x42, 0x10),
            ["LuaThemeMintText"] = Color.FromArgb(0xFF, 0x16, 0x65, 0x34),
            ["LuaThemeOrangeText"] = Color.FromArgb(0xFF, 0x8F, 0x32, 0x08),
            ["LuaThemeCardBg"] = Color.FromArgb(0x0A, 0x00, 0x00, 0x00),
            ["LuaThemeCardBorder"] = Color.FromArgb(0x14, 0x00, 0x00, 0x00),
            ["LuaThemeSubtleBg"] = Color.FromArgb(0x06, 0x00, 0x00, 0x00),
            ["LuaThemeSubtleBorder"] = Color.FromArgb(0x0F, 0x00, 0x00, 0x00),
            ["LuaThemeHoverBg"] = Color.FromArgb(0x1F, 0x00, 0x00, 0x00),
            ["LuaThemeCardBorderStrong"] = Color.FromArgb(0x2E, 0x00, 0x00, 0x00),
            ["LuaThemeMediaSlot"] = Color.FromArgb(0x0F, 0x00, 0x00, 0x00),
            ["LuaThemeWhiteTint0A"] = Color.FromArgb(0x0A, 0x00, 0x00, 0x00),
            ["LuaThemeWhiteTint0F"] = Color.FromArgb(0x0F, 0x00, 0x00, 0x00),
            ["LuaThemeWhiteTint10"] = Color.FromArgb(0x10, 0x00, 0x00, 0x00),
            ["LuaThemeWhiteTint18"] = Color.FromArgb(0x18, 0x00, 0x00, 0x00),
            ["LuaThemeWhiteTint1A"] = Color.FromArgb(0x1A, 0x00, 0x00, 0x00),
            ["LuaThemeWhiteTint20"] = Color.FromArgb(0x20, 0x00, 0x00, 0x00),
            ["LuaThemeWhiteTint22"] = Color.FromArgb(0x22, 0x00, 0x00, 0x00),
            ["LuaThemeWhiteTint28"] = Color.FromArgb(0x28, 0x00, 0x00, 0x00),
            ["LuaThemeWhiteTint33"] = Color.FromArgb(0x33, 0x00, 0x00, 0x00),
            ["LuaThemeFlyoutBg"] = Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF),
            ["LuaThemePanelBg"] = Color.FromArgb(0xFF, 0xEE, 0xEE, 0xEE),
            ["LuaThemeOverlayCardBg"] = Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF),
            ["LuaThemeChipBg"] = Color.FromArgb(0xFF, 0xEC, 0xE7, 0xFA),
            ["LuaThemeWarningCardBg"] = Color.FromArgb(0xFF, 0xFF, 0xF4, 0xCE),
            ["LuaThemeSuccessCardBg"] = Color.FromArgb(0xFF, 0xDF, 0xF6, 0xDD),
            ["LuaThemeSuccessCardMutedBg"] = Color.FromArgb(0xFF, 0xE8, 0xF4, 0xEC),
            ["LuaThemeDangerCardBg"] = Color.FromArgb(0xFF, 0xFD, 0xE7, 0xE9),
    };
}
