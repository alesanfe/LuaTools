using System.IO;

namespace LuaTools.Infrastructure.Platform;

/// <summary>
/// Single resolution point for the app-owned data root: <c>LUATOOLS_DATA_DIR</c> when set
/// (isolated profile for e2e/portable mode), else <c>%AppData%\LuaToolsGui</c>. Evaluated per
/// call, not cached — callers that keep it in static fields still see the process-start env.
/// PORT-001: every service that used to hardcode the %AppData% path goes through here so an
/// e2e profile can't leak into the real user profile.
/// </summary>
public static class AppData
{
    public static string Dir =>
        Environment.GetEnvironmentVariable("LUATOOLS_DATA_DIR") is { Length: > 0 } override_
            ? override_
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LuaToolsGui");

    /// <summary>Path under the data root — same shape as <see cref="PlatformPaths"/> but for the
    /// many services whose layout is a static readonly field DI can't reach.</summary>
    public static string Combine(params string[] parts) => Path.Combine([Dir, .. parts]);
}
