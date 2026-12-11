using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace LuaTools.Infrastructure.Platform;

/// <summary>
/// Resolves the Steam install location: auto-detected from the registry, or a user override.
/// Detection confirms the folder actually contains steam.exe.
/// </summary>
public class SteamService(SettingsService settings, IRegistryService? registry = null,
    IFileSystem? fs = null)
{
    // PORT-001: registry access goes through the seam — tests feed a fake, a port reimplements it.
    private readonly IRegistryService _registry =
        registry ?? WindowsRegistryService.Instance;

    private readonly IFileSystem _fs = fs ?? PhysicalFileSystem.Instance;

    /// <summary>Port fallback for the static helpers (public surface called without an instance).</summary>
    private static readonly IFileSystem StaticFs = PhysicalFileSystem.Instance;

    // Known 64-bit Steam registry locations, in priority order.
    private static readonly (RegistryHive Hive, RegistryView View, string SubKey, string Value)[] RegistryLocations =
    [
        (RegistryHive.CurrentUser, RegistryView.Registry64, @"SOFTWARE\Valve\Steam", "SteamPath"),
        (RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath"),
        (RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\Valve\Steam", "InstallPath"),
    ];

    /// <summary>Steam path detected from the registry (confirmed via steam.exe), or null.</summary>
    public string? AutoDetectedPath => DetectFromRegistry();

    /// <summary>The effective path: user override if set, otherwise the auto-detected one.</summary>
    public string? EffectivePath
    {
        get
        {
            string? overridePath = settings.SteamPathOverride;
            return !string.IsNullOrWhiteSpace(overridePath) ? Normalize(overridePath) : AutoDetectedPath;
        }
    }

    public bool IsOverridden => !string.IsNullOrWhiteSpace(settings.SteamPathOverride);

    /// <summary>
    /// The Steam client's UI language ("english", "schinese", "brazilian", ...), or null if unreadable.
    /// </summary>
    /// <remarks>
    /// This is the same vocabulary a depot's <c>config.language</c> uses — verified against steamcmd's
    /// app info, where the registry's "english" matches the depot value verbatim, and against the
    /// <c>baselanguages</c> list ("english,german,french,..."). So it can be compared to depot languages
    /// directly, with no mapping table.
    ///
    /// Read fresh each time rather than cached: a user can change Steam's language without restarting
    /// this app, and the read is a single registry lookup.
    ///
    /// Lowercased on the way out — the depot values are lowercase, and relying on every future call site
    /// to remember OrdinalIgnoreCase is the kind of thing that breaks once and is never noticed.
    /// </remarks>
    public static string? SteamLanguage => ReadLanguage(WindowsRegistryService.Instance);

    /// <summary>PORT-001: the read itself, routable through any registry seam.</summary>
    internal static string? ReadLanguage(IRegistryService registry)
    {
        string? s = registry.ReadValue(RegistryHive.CurrentUser, RegistryView.Registry64,
            @"SOFTWARE\Valve\Steam", "Language");
        return s is { Length: > 0 } ? s.Trim().ToLowerInvariant() : null;
    }

    /// <summary>True when the effective path exists and contains steam.exe.</summary>
    public bool IsValid => EffectivePath is not null && _fs.FileExists(SteamExePathFor(EffectivePath));

    public static string SteamExePathFor(string steamPath) => Path.Combine(steamPath, "steam.exe");

    /// <summary>Full path to config\stplug-in, or null if Steam isn't located.</summary>
    public string? StPlugInDir =>
        EffectivePath is { } p ? Path.Combine(p, "config", "stplug-in") : null;

    /// <summary>The signed-in account's SteamID64, parsed from <c>config/loginusers.vdf</c> — the
    /// entry flagged <c>MostRecent=1</c>, else the first block. Keyed WebAPI features
    /// (GetOwnedGames) need it; null when Steam or the file can't be read.</summary>
    public string? TryGetMostRecentSteamId64()
    {
        try
        {
            if (EffectivePath is not { } path) return null;
            var file = Path.Combine(path, "config", "loginusers.vdf");
            if (!_fs.FileExists(file)) return null;
            var text = _fs.ReadAllText(file);
            var blocks = LoginUserBlockRegex.Matches(text);
            return blocks
                .Where(m => MostRecentRegex.IsMatch(m.Groups["body"].Value))
                .Select(m => m.Groups["id"].Value)
                .FirstOrDefault()
                ?? blocks.Select(m => m.Groups["id"].Value).FirstOrDefault();
        }
        catch { return null; }
    }

    // loginusers.vdf: "<steamid64>" { "AccountName" … "MostRecent" "1" … } — flat blocks, no nesting.
    private static readonly Regex LoginUserBlockRegex =
        new("\"(?<id>\\d{17})\"\\s*\\{(?<body>[^}]*)\\}", RegexOptions.None, TimeSpan.FromMilliseconds(200));
    private static readonly Regex MostRecentRegex =
        new("\"MostRecent\"\\s+\"1\"", RegexOptions.None, TimeSpan.FromMilliseconds(200));

    /// <summary>
    /// Full path to depotcache (where .manifest files go), or null if Steam isn't located.
    /// </summary>
    /// <remarks>
    /// This is <c>&lt;Steam&gt;\depotcache</c>, a SIBLING of steamapps — NOT <c>config\depotcache</c>.
    /// Only stplug-in lives under config; that folder is SteamTools'. depotcache is Steam's own, and
    /// Steam builds the path as <c>%s/depotcache/%d_%llu.manifest</c> off the install root
    /// (the literal is in steamclient64.dll, listed beside /common, /downloading, /temp and /workshop).
    ///
    /// This was wrong until 2026-09-09 and it silently broke downloads: a manifest written to
    /// config\depotcache is invisible to Steam, so a pinned depot resolves to nothing and the download
    /// never starts, with no error anywhere. Measured on a real install — of 2,314 files in
    /// config\depotcache, 2,313 were byte-identical copies of the real depotcache with mtimes preserved
    /// (a stale one-off mirror), and the single file that was ONLY there was the manifest for the one
    /// app that would not download. Meanwhile 394 manifests Steam had fetched itself existed only in
    /// the real folder. So the read side was as wrong as the write side: cache hits on files Steam
    /// cannot see, cache misses on files it already has.
    /// </remarks>
    public string? DepotCacheDir =>
        EffectivePath is { } p ? Path.Combine(p, "depotcache") : null;

    /// <summary>
    /// The old, wrong location. Read-only fallback so manifests already sitting there still count as
    /// cached instead of every install re-fetching its whole depot list once. Never written to.
    /// </summary>
    public string? LegacyDepotCacheDir =>
        EffectivePath is { } p ? Path.Combine(p, "config", "depotcache") : null;

    /// <summary>
    /// Full path to appcache\appinfo.vdf, or null if Steam isn't located. Every app's install metadata
    /// lives here, including <c>config.installdir</c> and the launch executables.
    /// </summary>
    public string? AppInfoPath =>
        EffectivePath is { } p ? Path.Combine(p, "appcache", "appinfo.vdf") : null;

    /// <summary>Open a URL with the shell (browser, Steam client). Scheme allow-list — a raw string
    /// with UseShellExecute can launch local files, so only web + steam:// schemes get through.</summary>
    public static void OpenUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https" or "steam"))
        {
            PluginLog.Log($"SteamService.OpenUrl rejected non-web scheme: '{url}'");
            return;
        }
        using var urlProc = Process.Start(new ProcessStartInfo(uri.ToString()) { UseShellExecute = true });
    }

    /// <summary>Open Explorer with the given file selected.</summary>
    public static void RevealInExplorer(string filePath)
    {
        using var revealProc = Process.Start(new ProcessStartInfo(SystemTools.ExplorerExe, $"/select,\"{filePath}\"") { UseShellExecute = true });
    }

    /// <summary>
    /// Show a path in Explorer, picking the right gesture for what it is: a file gets selected inside
    /// its folder, a folder is opened. Returns false when the path is missing or Explorer refuses.
    /// </summary>
    /// <remarks>
    /// <see cref="RevealInExplorer"/> always passes <c>/select</c>, which for a directory highlights it
    /// in its PARENT rather than opening it — wrong for the depot output folder and a game's install
    /// directory, which are the two most common targets. Callers hand over whichever they have and let
    /// this sort it out, so no call site has to probe the filesystem itself.
    /// </remarks>
    public static bool ShowInExplorer(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            if (StaticFs.FileExists(path)) { RevealInExplorer(path); return true; }
            if (StaticFs.DirectoryExists(path))
            {
                using var dirProc = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
                return true;
            }
            return false; // deleted since the row was created
        }
        catch { return false; } // no shell association, or Explorer is wedged
    }

    /// <summary>Kill any running steam.exe (and its tree) and wait for it to exit. Safe to call when
    /// Steam isn't running. Use before changing Steam's files so they aren't locked.</summary>
    /// <summary>True while a Steam client process is running. Appinfo.vdf can't be edited under it.</summary>
    public static bool IsSteamRunning()
    {
        var procs = Process.GetProcessesByName("steam");
        try { return procs.Length > 0; }
        finally { foreach (var p in procs) p.Dispose(); }
    }

    public static void StopSteam()
    {
        foreach (var proc in Process.GetProcessesByName("steam"))
        {
            try { proc.Kill(entireProcessTree: true); proc.WaitForExit(8000); }
            catch { /* already gone / access denied */ }
            finally { proc.Dispose(); }
        }
    }

    /// <summary>Launch Steam from the effective path. Returns false if it can't be located/launched.</summary>
    public bool StartSteam()
    {
        string? path = EffectivePath;
        if (path is null) return false;
        string exe = SteamExePathFor(path);
        if (!_fs.FileExists(exe)) return false;

        try
        {
            using var exeProc = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
            return true;
        }
        catch { return false; }
    }

    /// <summary>
    /// Kill any running steam.exe and relaunch it from the effective path. lua changes only take
    /// effect after a Steam restart. Returns false if Steam can't be located/launched.
    /// </summary>
    public bool RestartSteam()
    {
        StopSteam();
        return StartSteam();
    }

    private string? DetectFromRegistry()
    {
        foreach (var (hive, view, subKey, value) in RegistryLocations)
        {
            try
            {
                if (_registry.ReadValue(hive, view, subKey, value) is not string raw ||
                    string.IsNullOrWhiteSpace(raw)) continue;

                string path = Normalize(raw);
                if (_fs.FileExists(SteamExePathFor(path))) return path;
            }
            catch
            {
                // Inaccessible key: try the next one
            }
        }
        return null;
    }

    /// <summary>Registry values vary (forward vs back slashes, casing). Canonicalize to a Windows path.</summary>
    private static string Normalize(string path)
    {
        try { return Path.GetFullPath(path.Trim().Replace('/', '\\')); }
        catch { return path.Trim().Replace('/', '\\'); }
    }
}
