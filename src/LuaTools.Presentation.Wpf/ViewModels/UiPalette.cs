namespace LuaTools.Presentation.ViewModels;

/// <summary>
/// E-01: the ONLY place a VM may name a color. StatusBadge/chip borders bind a hex string
/// (BrushConverter resolves it) instead of a resource key — centralized constants keep every
/// semantic color shared with the App.xaml palette, so a recolor touches exactly two files.
/// </summary>
internal static class UiPalette
{
    public const string Muted = "#9ca3af";
    public const string Neutral = "#6b7280";
    public const string Warning = "#fbbf24";
    public const string Danger = "#f87171";
    public const string Info = "#60a5fa";
    public const string InfoLight = "#93c5fd";
    public const string Success = "#34d399";
    public const string SuccessSolid = "#22c55e";
    public const string SuccessLight = "#4ade80";
    public const string Accent = "#a78bfa";
}
