using System.IO;
using System.Text.RegularExpressions;

using System.Globalization;
namespace LuaTools.Infrastructure.Platform;

/// <summary>
/// Resolves where a Steam game is installed on disk by walking Valve's KeyValues files:
/// registry Steam root → steamapps\libraryfolders.vdf (every library, possibly across drives) →
/// per-library steamapps\appmanifest_&lt;appid&gt;.acf (the game's installdir) → common\&lt;installdir&gt;.
/// Best-effort: returns null if Steam/the game can't be located. Used to apply Denuvo "fix" zips.
/// </summary>
public partial class SteamLibraryService(SteamService steam, IFileSystem? fs = null)
{
    private readonly IFileSystem _fs = fs ?? PhysicalFileSystem.Instance;

    // "path"        "D:\\SteamLibrary"     → the library root (libraryfolders.vdf)
    // "installdir"  "Elden Ring"           → folder under steamapps\common (appmanifest_*.acf)
    // Values are quoted; backslashes are escaped (\\). One key per line.
    [GeneratedRegex(@"""path""\s*""(?<path>[^""]+)""", RegexOptions.IgnoreCase, 500)]
    private static partial Regex PathRegex();

    [GeneratedRegex(@"""installdir""\s*""(?<dir>[^""]+)""", RegexOptions.IgnoreCase, 500)]
    private static partial Regex InstallDirRegex();

    [GeneratedRegex(@"""appid""\s*""(?<appid>\d+)""", RegexOptions.IgnoreCase, 500)]
    private static partial Regex AppIdRegex();

    [GeneratedRegex(@"""name""\s*""(?<name>[^""]*)""", RegexOptions.IgnoreCase, 500)]
    private static partial Regex NameRegex();

    [GeneratedRegex(@"""SizeOnDisk""\s*""(?<size>\d+)""", RegexOptions.IgnoreCase, 500)]
    private static partial Regex SizeRegex();

    [GeneratedRegex(@"""LastPlayed""\s*""(?<played>\d+)""", RegexOptions.IgnoreCase, 500)]
    private static partial Regex LastPlayedRegex();

    /// <summary>An installed game, as its appmanifest describes it. <c>SizeOnDiskBytes</c> and
    /// <c>LastPlayedUnix</c> are 0 when the manifest doesn't carry them (never played / old format).</summary>
    public record InstalledGame(long AppId, string Name, string InstallDir,
        long SizeOnDiskBytes = 0, long LastPlayedUnix = 0);

    /// <summary>
    /// Full path to the game's install folder (…\steamapps\common\&lt;installdir&gt;) if it exists on
    /// disk, else null (game not installed / Steam not found / unreadable).
    /// </summary>
    public string? GetInstallDir(long appId)
    {
        try
        {
            string? steamRoot = steam.EffectivePath;
            if (steamRoot is null) return null;

            foreach (string library in GetLibraryRoots(steamRoot))
            {
                string acf = Path.Combine(library, "steamapps", $"appmanifest_{appId}.acf");
                if (!_fs.FileExists(acf)) continue;

                var m = InstallDirRegex().Match(_fs.ReadAllText(acf));
                if (!m.Success) continue;

                string installDir = Unescape(m.Groups["dir"].Value);
                string full = Path.Combine(library, "steamapps", "common", installDir);
                if (_fs.DirectoryExists(full)) return full;
            }
        }
        catch { /* unreadable VDF/ACF or odd path. Treat as not found */ }
        return null;
    }

    /// <summary>
    /// Full path to <c>steamapps\appmanifest_&lt;appId&gt;.acf</c> in whichever library holds it,
    /// or null when the app isn't installed/Steam can't be located. Existence only — parsing and
    /// mutating the file is <see cref="AppManifestStore"/>'s job.
    /// </summary>
    public string? FindAppManifestPath(long appId)
    {
        try
        {
            string? steamRoot = steam.EffectivePath;
            if (steamRoot is null) return null;

            foreach (string library in GetLibraryRoots(steamRoot))
            {
                string acf = Path.Combine(library, "steamapps", $"appmanifest_{appId}.acf");
                if (_fs.FileExists(acf)) return acf;
            }
        }
        catch { /* odd path/registry state. Treat as not found */ }
        return null;
    }

    /// <summary>
    /// Every installed game across every library, from the appmanifests. Lazy, and skips anything whose
    /// folder isn't actually on disk.
    /// </summary>
    /// <remarks>
    /// Enumerating the .acf files is the cheap part (~39 ms across three drives here); what costs is
    /// whatever the caller then does per game. Yields rather than returning a list so a caller looking
    /// for one thing can stop early.
    /// </remarks>
    public IEnumerable<InstalledGame> EnumerateInstalled()
    {
        string? steamRoot = steam.EffectivePath;
        if (steamRoot is null) yield break;

        foreach (string library in GetLibraryRoots(steamRoot))
        {
            string steamapps = Path.Combine(library, "steamapps");
            string[] acfs;
            try
            {
                if (!_fs.DirectoryExists(steamapps)) continue;
                acfs = _fs.EnumerateFiles(steamapps, "appmanifest_*.acf").ToArray();
            }
            catch { continue; }

            foreach (string acf in acfs)
            {
                InstalledGame? game = null;
                try
                {
                    string text = _fs.ReadAllText(acf);

                    var idm = AppIdRegex().Match(text);
                    var dirm = InstallDirRegex().Match(text);
                    if (!idm.Success || !dirm.Success) continue;
                    if (!long.TryParse(idm.Groups["appid"].Value, CultureInfo.InvariantCulture, out long appId)) continue;

                    string full = Path.Combine(steamapps, "common", Unescape(dirm.Groups["dir"].Value));
                    if (!_fs.DirectoryExists(full)) continue;

                    var nm = NameRegex().Match(text);
                    var sm = SizeRegex().Match(text);
                    var pm = LastPlayedRegex().Match(text);
                    long size = sm.Success && long.TryParse(sm.Groups["size"].Value, CultureInfo.InvariantCulture, out long sz) ? sz : 0;
                    long played = pm.Success && long.TryParse(pm.Groups["played"].Value, CultureInfo.InvariantCulture, out long pl) ? pl : 0;
                    game = new InstalledGame(appId, nm.Success ? nm.Groups["name"].Value : appId.ToString(CultureInfo.InvariantCulture), full, size, played);
                }
                catch { /* unreadable or malformed acf: skip this one, not the whole library */ }

                if (game is not null) yield return game;
            }
        }
    }

    /// <summary>
    /// LT-ACF-004: every <c>appmanifest_*.acf</c> across every library —
    /// <c>(appId, acfPath, libraryRoot)</c> — including manifests whose game dir is gone.
    /// Unlike <see cref="EnumerateInstalled"/> this deliberately does NOT filter on the install
    /// dir existing: a removed game folder is itself a change worth seeing.
    /// </summary>
    public IEnumerable<(long AppId, string AcfPath, string LibraryRoot)> EnumerateManifests()
    {
        string? steamRoot = steam.EffectivePath;
        if (steamRoot is null) yield break;

        foreach (string library in GetLibraryRoots(steamRoot))
        {
            string steamapps = Path.Combine(library, "steamapps");
            string[] acfs;
            try
            {
                if (!_fs.DirectoryExists(steamapps)) continue;
                acfs = _fs.EnumerateFiles(steamapps, "appmanifest_*.acf").ToArray();
            }
            catch { continue; }

            foreach (string acf in acfs)
            {
                long appId;
                try
                {
                    string file = Path.GetFileName(acf);
                    if (!long.TryParse(
                            file["appmanifest_".Length..^".acf".Length],
                            CultureInfo.InvariantCulture, out appId)) continue;
                }
                catch { continue; }
                yield return (appId, acf, library);
            }
        }
    }

    /// <summary>A game folder that Steam has no install row for, but which is plainly the game.</summary>
    /// <param name="SteamAppsDir">The library's <c>steamapps</c> folder, where an appmanifest would go.</param>
    /// <param name="FullPath">The install folder itself.</param>
    public sealed record AdoptCandidate(string SteamAppsDir, string FullPath);

    /// <summary>
    /// The folder this app is sitting in with no appmanifest pointing at it, if there is one.
    /// The matching rule lives in <see cref="InstallDirMatcher"/>; this only supplies the candidates.
    /// </summary>
    public AdoptCandidate? FindAdoptable(string? installDir, string? launchExe)
    {
        if (steam.EffectivePath is not { } steamRoot) return null;

        foreach (string library in GetLibraryRoots(steamRoot))
        {
            string steamapps = Path.Combine(library, "steamapps");
            string common = Path.Combine(steamapps, "common");

            string[] dirs;
            try
            {
                if (!_fs.DirectoryExists(common)) continue;
                dirs = _fs.EnumerateDirectories(common).ToArray();
            }
            catch { continue; }

            if (InstallDirMatcher.Match(installDir, launchExe, dirs, _fs) is { } match)
                return new AdoptCandidate(steamapps, match);
        }

        return null;
    }

    /// <summary>Every Steam library root (the main install plus any added libraries).</summary>
    public IEnumerable<string> GetLibraryRoots(string steamRoot)
    {
        // The main install is always a library.
        yield return steamRoot;

        string vdf = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
        if (!_fs.FileExists(vdf)) yield break;

        string text;
        try { text = _fs.ReadAllText(vdf); } catch { yield break; }

        foreach (Match m in PathRegex().Matches(text))
        {
            string path = Unescape(m.Groups["path"].Value);
            // The main root often appears here too; harmless duplicate (we just probe each).
            if (!string.Equals(path, steamRoot, StringComparison.OrdinalIgnoreCase) && _fs.DirectoryExists(path))
                yield return path;
        }
    }

    /// <summary>VDF strings escape backslashes as "\\"; collapse to a real path.</summary>
    private static string Unescape(string s) => s.Replace(@"\\", @"\");
}
