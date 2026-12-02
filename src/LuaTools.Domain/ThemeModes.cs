namespace LuaTools.Domain;

/// <summary>
/// UX-THEME-001: the three theme modes. "system" follows Windows (including high
/// contrast) live; "light"/"dark" pin the app regardless of OS. Normalization is
/// total — an unrecognized stored value falls back to "system" so a hand-edited
/// settings file can never strand the user on a broken theme.
/// </summary>
public static class ThemeModes
{
    public const string System = "system";
    public const string Light = "light";
    public const string Dark = "dark";

    public static string Normalize(string? mode) => mode?.ToLowerInvariant() switch
    {
        Light => Light,
        Dark => Dark,
        _ => System,
    };
}
