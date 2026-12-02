namespace LuaTools.Presentation.ViewModels;

/// <summary>
/// E-01: the ONLY place a VM may name a color. Status properties carry SEMANTIC TOKENS
/// ("muted", "warning", …) that <see cref="SemanticColors"/>, <see cref="ThemeColorConverter"/>
/// and StatusBadge resolve to theme brushes — never literal hex. The old hex constants were
/// dark-tuned: they read dim on mica in dark mode and washed out on light.
/// </summary>
internal static class UiPalette
{
    public const string Muted = "muted";
    public const string Neutral = "neutral";
    public const string Warning = "warning";
    public const string Danger = "danger";
    public const string Info = "info";
    public const string InfoLight = "infoLight";
    public const string Success = "success";
    public const string SuccessSolid = "success";
    public const string SuccessLight = "success";
    public const string Accent = "accent";
}
