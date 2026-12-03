using System.IO;

namespace LuaTools.Infrastructure.Platform;

/// <summary>
/// Locates the Steam installation root on Linux. Pure logic with injected seams — no direct filesystem
/// or environment access — so the full matrix (native, both Flatpak layouts, XDG overrides, manual
/// paths, relative-XDG rejection) is testable on any OS and the type compiles into the platform-neutral
/// <c>net8.0</c> target.
/// </summary>
/// <remarks>
/// Semantics ported from nicetrykiddo/LuaToolsLinux (MIT) `AppPaths`/`SteamLibrary` — see
/// adr/ADR-0018-incorporacion-ports-linux.md. Candidate order matters: the XDG data dir is the canonical
/// native install, the <c>~/.steam/root|steam</c> entries are legacy symlinks pointing at the same
/// tree, and the two Flatpak layouts cover the current (<c>.local/share/Steam</c>) and the older
/// (<c>data/Steam</c>) sandbox structures. An XDG variable is only honored when absolute, per the
/// base-directory spec — a relative one is malformed and falls back to the default.
/// </remarks>
public static class LinuxSteamLocator
{
    /// <summary>Finds the Steam root. All probes go through the injected delegates.</summary>
    /// <param name="directoryExists">Filesystem probe — in production <c>Directory.Exists</c>.</param>
    /// <param name="getEnv">Environment lookup — in production <c>Environment.GetEnvironmentVariable</c>.</param>
    /// <param name="home">User profile dir — in production <c>Environment.SpecialFolder.UserProfile</c>.</param>
    /// <param name="manualPath">Optional user-configured path; validated like any candidate and wins first.</param>
    public static LinuxSteamLocation Locate(
        Func<string, bool> directoryExists,
        Func<string, string?> getEnv,
        string home,
        string? manualPath = null)
    {
        var tried = new List<string>();

        if (!string.IsNullOrWhiteSpace(manualPath))
        {
            tried.Add(manualPath);
            if (IsSteamRoot(directoryExists, manualPath))
                return new(true, manualPath, LinuxSteamFlavor.Manual, tried);
            // A configured path that doesn't validate must not silently fall through to autodetect:
            // the user told us where Steam lives — if that path is wrong they need to know, not be
            // surprised by writes into a different installation.
            return new(false, null, null, tried);
        }

        var xdgData = Xdg(getEnv, "XDG_DATA_HOME", PosixJoin(home, ".local", "share"));
        var flatpakBase = PosixJoin(home, ".var", "app", "com.valvesoftware.Steam");

        (string Path, LinuxSteamFlavor Flavor)[] candidates =
        [
            (PosixJoin(xdgData, "Steam"), LinuxSteamFlavor.Native),
            (PosixJoin(home, ".steam", "root"), LinuxSteamFlavor.Native),
            (PosixJoin(home, ".steam", "steam"), LinuxSteamFlavor.Native),
            (PosixJoin(flatpakBase, ".local", "share", "Steam"), LinuxSteamFlavor.Flatpak),
            (PosixJoin(flatpakBase, "data", "Steam"), LinuxSteamFlavor.Flatpak),
        ];

        foreach (var (path, flavor) in candidates)
        {
            tried.Add(path);
            if (IsSteamRoot(directoryExists, path))
                return new(true, path, flavor, tried);
        }

        return new(false, null, null, tried);
    }

    /// <summary>A directory is a Steam root when it has the layout markers. <c>steamapps</c> appears on
    /// first client run; <c>config</c> exists even earlier — either is sufficient, matching the
    /// upstream probe so a fresh install is still detected before any game downloads.</summary>
    private static bool IsSteamRoot(Func<string, bool> directoryExists, string root) =>
        directoryExists(PosixJoin(root, "steamapps")) ||
        directoryExists(PosixJoin(root, "config"));


    /// <summary>These paths are always Linux paths regardless of the host running the code (tests
    /// exercise this on Windows), so joining must not depend on <c>Path.Combine</c> host semantics.</summary>
    private static string PosixJoin(string first, params string[] rest) =>
        rest.Aggregate(first.TrimEnd('/'), (acc, part) => acc + '/' + part);

    /// <summary>XDG base-directory resolution: the variable wins only when set AND fully qualified;
    /// empty or relative values fall back, per spec.</summary>
    private static string Xdg(Func<string, string?> getEnv, string variable, string fallback)
    {
        var value = getEnv(variable);
        return !string.IsNullOrWhiteSpace(value) && value.StartsWith('/') ? value : fallback;
    }
}
