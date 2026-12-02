namespace LuaTools.Presentation.Views;

/// <summary>How a <see cref="ChipButton"/> renders its active/inactive states.</summary>
public enum ChipActiveKind
{
    /// <summary>ChipBg + muted text → ChipBg + accent-light text.</summary>
    AccentText,
    /// <summary>Tinted outline → solid accent fill.</summary>
    Filled,
    /// <summary>Accent text → struck-out muted ("provider hidden").</summary>
    AccentOrStrike,
}
