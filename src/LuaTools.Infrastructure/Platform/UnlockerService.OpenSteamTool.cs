using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LuaTools.Domain;

using System.Globalization;
namespace LuaTools.Infrastructure.Platform;

public partial class UnlockerService {
    // ── OpenSteamTool config ─────────────────────────────────────────

    private const string OstLuaPath = "config/stplug-in";

    /// <summary>
    /// Ensure &lt;Steam&gt;/opensteamtool.toml's [lua] paths array contains "config/stplug-in" so our luas
    /// are loaded. Creates the file/section/array if missing; appends without removing existing paths.
    /// Targeted text edit (preserves comments and other sections). Commented-out lines are ignored.
    /// </summary>
    private void EnsureOpenSteamToolLuaPath(string steamRoot)
    {
        string tomlPath = Path.Combine(steamRoot, "opensteamtool.toml");

        // No file → create a minimal one (schema_version first — REL-005 contract).
        if (!_fs.FileExists(tomlPath))
        {
            _fs.WriteAllText(tomlPath, $"schema_version = 1\n\n[lua]\npaths = [\"{OstLuaPath}\"]\n");
            return;
        }

        var lines = _fs.ReadAllLines(tomlPath).ToList();
        EnsureSchemaVersionLine(lines);

        // Find the active (uncommented) [lua] section header and the bounds of that section.
        int luaHeader = lines.FindIndex(l => IsActiveTableHeader(l, "lua"));
        if (luaHeader < 0)
        {
            AppendLuaSection(tomlPath, lines);
            return;
        }

        // Section runs until the next active table header (or EOF).
        int sectionEnd = lines.FindIndex(luaHeader + 1, IsActiveAnyTableHeader);
        if (sectionEnd < 0) sectionEnd = lines.Count;

        // Look for an active `paths` key within the section. The array may span multiple lines.
        int pathsStart = FindActivePathsKey(lines, luaHeader + 1, sectionEnd);
        if (pathsStart < 0)
        {
            // [lua] exists but no active paths key → insert one right under the header.
            lines.Insert(luaHeader + 1, $"paths = [\"{OstLuaPath}\"]");
            _fs.WriteAllLines(tomlPath, lines);
            return;
        }

        // Find where the array closes (']'), scanning from pathsStart (handles multi-line arrays).
        int pathsEnd = pathsStart;
        while (pathsEnd < sectionEnd && !lines[pathsEnd].Contains(']')) pathsEnd++;
        if (pathsEnd >= sectionEnd) pathsEnd = sectionEnd - 1; // malformed/unclosed. Best effort

        string block = string.Join("\n", lines.GetRange(pathsStart, pathsEnd - pathsStart + 1));

        // Already present (compare the path token, slashes normalized)? Nothing to do.
        if (PathsArrayContains(block))
            return;

        // Insert our entry just before the closing ']' on the line that has it.
        InsertPathIntoArray(lines, pathsEnd);

        _fs.WriteAllLines(tomlPath, lines);
    }

    /// <summary>REL-005: insert `schema_version = 1` at the top of an existing file that
    /// lacks it (before the first table header). No-op when already present — commented
    /// or otherwise.</summary>
    private static void EnsureSchemaVersionLine(List<string> lines)
    {
        if (lines.Any(l => !l.TrimStart().StartsWith('#')
                && l.TrimStart().StartsWith("schema_version", StringComparison.OrdinalIgnoreCase)))
            return;
        int insertAt = lines.FindIndex(IsActiveAnyTableHeader);
        if (insertAt < 0) insertAt = lines.Count;
        // Keep a blank line between the key and the first section for readability.
        lines.Insert(insertAt, "schema_version = 1");
        if (insertAt < lines.Count - 1 && lines[insertAt + 1].Trim().Length > 0)
            lines.Insert(insertAt + 1, "");
    }

    /// <summary>Append a fresh [lua] section (blank-line separated) carrying just our path.</summary>
    private void AppendLuaSection(string tomlPath, List<string> lines)
    {
        // No active [lua] section → append one.
        if (lines.Count > 0 && lines[^1].Trim().Length > 0) lines.Add("");
        lines.Add("[lua]");
        lines.Add($"paths = [\"{OstLuaPath}\"]");
        _fs.WriteAllLines(tomlPath, lines);
    }

    /// <summary>Index of the active (uncommented) `paths` key line within [start, end), or -1.</summary>
    private static int FindActivePathsKey(List<string> lines, int start, int end)
    {
        for (int i = start; i < end; i++)
        {
            string t = lines[i].TrimStart();
            if (t.StartsWith('#')) continue;                       // commented → ignore
            if (PathsKeyRegex.IsMatch(t)) return i;
        }
        return -1;
    }

    /// <summary>True if the paths-array text already contains our path token (slashes normalized).</summary>
    private static bool PathsArrayContains(string block) =>
        new Regex(@"[""']\s*" + Regex.Escape(OstLuaPath).Replace("/", @"[/\\]+") + @"\s*[""']",
            RegexOptions.IgnoreCase, RegexTimeout).IsMatch(block);

    /// <summary>Insert our entry just before the closing ']' on the line that has it.</summary>
    private static void InsertPathIntoArray(List<string> lines, int closeLine)
    {
        string line = lines[closeLine];
        int bracket = line.LastIndexOf(']');

        // Insert our entry just before the ']'. Add a comma after existing content unless the array
        // is empty (text before ']' ends right after the opening '[').
        string before = line[..bracket].TrimEnd();
        bool arrayEmpty = BracketEndRegex.IsMatch(before);
        string newBefore = arrayEmpty
            ? before + $" \"{OstLuaPath}\""
            : before + $", \"{OstLuaPath}\"";
        lines[closeLine] = newBefore + line[bracket..];
    }

    /// <summary>True if the line is an active (uncommented) [name] table header.</summary>
    private static bool IsActiveTableHeader(string line, string name)
    {
        string t = line.TrimStart();
        return !t.StartsWith('#') && new Regex($@"^\[\s*{Regex.Escape(name)}\s*\]", RegexOptions.None, RegexTimeout).IsMatch(t);
    }

    /// <summary>True if the line is any active (uncommented) [..] table header.</summary>
    private static bool IsActiveAnyTableHeader(string line)
    {
        string t = line.TrimStart();
        return !t.StartsWith('#') && AnyTableHeaderRegex.IsMatch(t);
    }

    // ── CloudRedirect add-on (a feature of the OpenSteamTool Nightly build) ──────────
    // Not a mutually-exclusive mode: it drops cloud_redirect.dll into the Steam root and toggles
    // [cloud] enabled in opensteamtool.toml (parallel to how BST install writes [lua] paths). Only
    // meaningful when the Nightly BST mode is active.

    private const string CloudRedirectDll = "cloud_redirect.dll";
    private (GithubRelease release, string repo, DateTime fetchedAt)? _crReleaseCache;

    private async Task<GithubRelease?> FetchCloudRedirectReleaseAsync(bool forceRefresh, CancellationToken ct)
    {
        if (!forceRefresh && _crReleaseCache is { } c && _clock.UtcNow.UtcDateTime - c.fetchedAt < CacheTtl)
            return c.release;

        // RES-002: ordered repo candidates — Selectively11 404s upstream; the active fork is next.
        var found = await gh.LatestReleaseAsync(AppConfig.CloudRedirectRepoCandidates, ct).ConfigureAwait(false);
        if (found is not null) _crReleaseCache = (found.Release, found.Repo, _clock.UtcNow.UtcDateTime);
        return found?.Release;
    }

    /// <summary>Add-on state from disk (dll present + [cloud] enabled) plus, when <paramref name="checkUpdate"/>
    /// and installed, whether a newer cloud_redirect.dll is published.</summary>
    public async Task<CloudRedirectAddonState> GetCloudRedirectStateAsync(
        bool checkUpdate, bool forceRefresh = false, CancellationToken ct = default)
    {
        string? root = steam.EffectivePath;
        if (root is null || !steam.IsValid)
            return new CloudRedirectAddonState(false, false, false, null);

        string dll = Path.Combine(root, CloudRedirectDll);
        bool installed = _fs.FileExists(dll);
        bool enabled = ReadOpenSteamToolCloudEnabled(root);

        bool updateAvailable = false;
        string? latest = null;
        if (checkUpdate && installed)
        {
            var release = await FetchCloudRedirectReleaseAsync(forceRefresh, ct).ConfigureAwait(false);
            if (release is not null)
            {
                latest = release.TagName;
                string? wanted = AssetDigest(release, CloudRedirectDll);
                string? dllHash = wanted is not null ? AssetHash.TryOfFile(dll) : null;
                if (wanted is not null && dllHash is not null
                    && !dllHash.Equals(wanted, StringComparison.OrdinalIgnoreCase))
                    updateAvailable = true;
            }
        }
        return new CloudRedirectAddonState(installed, enabled, updateAvailable, latest);
    }

    /// <summary>Enable: download cloud_redirect.dll if missing (verified), then set [cloud] enabled = true.
    /// Takes effect on the next Steam launch.</summary>
    public async Task<ModeInstallResult> EnableCloudRedirectAsync(IProgress<double?>? progress = null, CancellationToken ct = default)
    {
        string? root = steam.EffectivePath;
        if (root is null || !steam.IsValid)
            return ModeInstallResult.Fail(_strings.Get(StringKey.Err_SteamNotFound));

        if (!_fs.FileExists(Path.Combine(root, CloudRedirectDll)))
        {
            var dl = await DownloadCloudRedirectDllAsync(root, progress, ct).ConfigureAwait(false);
            if (!dl.Success) return dl;
        }
        try { SetOpenSteamToolCloudEnabled(root, true); }
        catch (Exception ex) { return ModeInstallResult.Fail(ex.Message); }
        return ModeInstallResult.Ok();
    }

    /// <summary>Disable: flip [cloud] enabled = false (keeps the dll on disk).</summary>
    public ModeInstallResult DisableCloudRedirect()
    {
        string? root = steam.EffectivePath;
        if (root is null || !steam.IsValid)
            return ModeInstallResult.Fail(_strings.Get(StringKey.Err_SteamNotFound));
        try { SetOpenSteamToolCloudEnabled(root, false); return ModeInstallResult.Ok(); }
        catch (Exception ex) { return ModeInstallResult.Fail(ex.Message); }
    }

    /// <summary>Update: replace cloud_redirect.dll with the latest (verified). Works while Steam has the dll
    /// loaded; the new one takes effect on the next Steam launch.</summary>
    public async Task<ModeInstallResult> UpdateCloudRedirectAsync(IProgress<double?>? progress = null, CancellationToken ct = default)
    {
        string? root = steam.EffectivePath;
        if (root is null || !steam.IsValid)
            return ModeInstallResult.Fail(_strings.Get(StringKey.Err_SteamNotFound));
        return await DownloadCloudRedirectDllAsync(root, progress, ct).ConfigureAwait(false);
    }

    private async Task<ModeInstallResult> DownloadCloudRedirectDllAsync(string root, IProgress<double?>? progress, CancellationToken ct)
    {
        var release = await FetchCloudRedirectReleaseAsync(forceRefresh: true, ct).ConfigureAwait(false);
        if (release is null) return ModeInstallResult.Fail(_strings.Get(StringKey.Err_GithubUnreachable));
        var asset = FindAsset(release, CloudRedirectDll);
        if (asset is null) return ModeInstallResult.Fail(_strings.Format(StringKey.Err_ReleaseMissingFile, CloudRedirectDll));

        string staging = Path.Combine(Path.GetTempPath(), "LuaToolsGui", "cloud", Guid.NewGuid().ToString("N"));
        try
        {
            _fs.CreateDirectory(staging);
            string tmp = Path.Combine(staging, CloudRedirectDll);
            await DownloadToFileAsync(asset.DownloadUrl, tmp, progress, ct).ConfigureAwait(false);
            if (AssetHash.ParseDigest(asset.Digest) is { } want && !AssetHash.OfFile(tmp).Equals(want, StringComparison.OrdinalIgnoreCase))
                return ModeInstallResult.Fail(_strings.Format(StringKey.Err_VerifyFailedFile, CloudRedirectDll));

            try { InstallLoadedDll(tmp, Path.Combine(root, CloudRedirectDll)); }
            catch
            {
                // Rare: the swap itself failed (e.g. permissions). Surface the same write-failed message.
                return ModeInstallResult.Fail(_strings.Format(StringKey.Err_WriteFailedFile, CloudRedirectDll));
            }
            return ModeInstallResult.Ok();
        }
        catch (OperationCanceledException) { return ModeInstallResult.Fail(_strings.Get(StringKey.Err_Cancelled)); }
        catch (Exception ex) { return ModeInstallResult.Fail(ex.Message); }
        finally { try { _fs.DeleteDirectory(staging, recursive: true); } catch { /* best effort */ } }
    }

    /// <summary>Put <paramref name="src"/> at <paramref name="dest"/> even while Steam has dest loaded.
    /// Windows refuses to overwrite a loaded dll but allows renaming it, so the live copy moves aside
    /// (Steam keeps using it until it restarts) and the new one takes its name, loading on the next
    /// launch. The same swap CloudRedirect's own updater does.</summary>
    private void InstallLoadedDll(string src, string dest)
    {
        string staged = dest + ".new";
        string old = dest + ".old";
        // A .old still loaded from an earlier swap can't be replaced; park this one under a unique name.
        try { if (_fs.FileExists(old)) _fs.DeleteFile(old); }
        catch { old = $"{dest}.old.{Guid.NewGuid():N}"; }

        _fs.CopyFile(src, staged, overwrite: true);
        bool movedAside = false;
        try
        {
            if (_fs.FileExists(dest)) { _fs.MoveFile(dest, old); movedAside = true; }
            _fs.MoveFile(staged, dest);
        }
        catch
        {
            if (movedAside && !_fs.FileExists(dest)) _fs.MoveFile(old, dest); // put the working dll back
            try { _fs.DeleteFile(staged); } catch { /* best effort */ }
            throw;
        }
        StampNow(dest, _clock.Now);
    }

    /// <summary>True for builds of <see cref="AppConfig.CloudRedirectRepo"/>: they embed its releases URL
    /// (UTF-16, as passed to WinHttp) for their own auto-updater. Upstream builds point at upstream.</summary>
    internal static bool IsForkBuild(byte[] dll) =>
        dll.AsSpan().IndexOf(Encoding.Unicode.GetBytes($"/repos/{AppConfig.CloudRedirectRepo}/releases")) >= 0;

    private static readonly string[] LegacyUpstreamCloudRedirectRepos =
    [
        "crghofficial/cloudredirect",
        "Selectively11/CloudRedirect",
    ];

    /// <summary>True only for retired upstream CloudRedirect builds that no longer sync on current Steam.
    /// Other forks (e.g. custom/third-party builds) are left untouched. (Vigno04 PR upstream)</summary>
    internal static bool IsLegacyUpstreamBuild(byte[] dll)
    {
        if (IsForkBuild(dll)) return false;
        var span = dll.AsSpan();
        foreach (var repo in LegacyUpstreamCloudRedirectRepos)
        {
            if (span.IndexOf(Encoding.Unicode.GetBytes($"/repos/{repo}/releases")) >= 0)
                return true;
        }
        return false;
    }

    /// <summary>Startup migration: replace a retired upstream cloud_redirect.dll with the fork's latest
    /// release. Upstream builds only ever update from upstream, which doesn't sync on current Steam, so this
    /// is the only way to move those installs over. Works with Steam running (the new dll loads on the next
    /// Steam start). Fork builds are left alone: they update themselves, and a newer local build must never
    /// be downgraded. Silent; a failure is logged and retried on the next startup.</summary>
    public async Task MigrateLegacyCloudRedirectAsync(CancellationToken ct = default)
    {
        string? root = steam.EffectivePath;
        if (root is null || !steam.IsValid) return;

        if (!ReadOpenSteamToolCloudEnabled(root)) return;

        string dll = Path.Combine(root, CloudRedirectDll);
        if (!_fs.FileExists(dll) || !IsLegacyUpstreamBuild(_fs.ReadAllBytes(dll))) return;

        var result = await DownloadCloudRedirectDllAsync(root, progress: null, ct).ConfigureAwait(false);
        PluginLog.Log(result.Success
            ? $"CloudRedirect: replaced a legacy upstream build with {AppConfig.CloudRedirectRepo} latest release (loads on next Steam start)"
            : $"CloudRedirect: migration to {AppConfig.CloudRedirectRepo} failed: {result.Error}");
    }

    /// <summary>
    /// OST is retired. A user whose stored mode was "Ost" lands here via ModeMigration (which rewrites it
    /// to Bst) plus <see cref="CacheService.OstMigrationPending"/>: reinstall BST over the OST files — the
    /// filenames are shared, so installing over IS the swap. Silent, retried every launch until it succeeds.
    /// </summary>
    public async Task MigrateLegacyOstAsync(CancellationToken ct = default)
    {
        if (!cache.OstMigrationPending) return;
        if (SelectedMode is not UnlockerMode.Bst) { cache.OstMigrationPending = false; return; } // user moved on

        var result = await InstallAsync(UnlockerMode.Bst, progress: null, ct).ConfigureAwait(false);
        if (result.Success) cache.OstMigrationPending = false;
        PluginLog.Log(result.Success
            ? "OpenSteamTools: replaced with BetterSteamTools (loads on next Steam start)"
            : $"OpenSteamTools: migration to BetterSteamTools failed: {result.Error}");
    }

    /// <summary>Ensure opensteamtool.toml has an active [cloud] section with enabled = true|false. Mirrors
    /// EnsureOpenSteamToolLuaPath's targeted, comment-preserving editing.</summary>
    private void SetOpenSteamToolCloudEnabled(string steamRoot, bool enabled)
    {
        string tomlPath = Path.Combine(steamRoot, "opensteamtool.toml");
        string val = enabled ? "true" : "false";

        if (!_fs.FileExists(tomlPath))
        {
            _fs.WriteAllText(tomlPath, $"schema_version = 1\n\n[cloud]\nenabled = {val}\n");
            return;
        }

        var lines = _fs.ReadAllLines(tomlPath).ToList();
        EnsureSchemaVersionLine(lines);

        int header = lines.FindIndex(l => IsActiveTableHeader(l, "cloud"));
        if (header < 0)
        {
            if (lines.Count > 0 && lines[^1].Trim().Length > 0) lines.Add("");
            lines.Add("[cloud]");
            lines.Add($"enabled = {val}");
            _fs.WriteAllLines(tomlPath, lines);
            return;
        }

        int sectionEnd = lines.FindIndex(header + 1, IsActiveAnyTableHeader);
        if (sectionEnd < 0) sectionEnd = lines.Count;

        for (int i = header + 1; i < sectionEnd; i++)
        {
            string t = lines[i].TrimStart();
            if (t.StartsWith('#')) continue;                       // commented → ignore
            if (EnabledKeyRegex.IsMatch(t))
            {
                string indent = lines[i][..(lines[i].Length - lines[i].TrimStart().Length)];
                lines[i] = $"{indent}enabled = {val}";
                _fs.WriteAllLines(tomlPath, lines);
                return;
            }
        }

        // [cloud] exists but no active enabled key → insert one under the header.
        lines.Insert(header + 1, $"enabled = {val}");
        _fs.WriteAllLines(tomlPath, lines);
    }

    /// <summary>Read opensteamtool.toml's active [cloud] enabled value (false if the file/section/key is
    /// absent).</summary>
    private bool ReadOpenSteamToolCloudEnabled(string steamRoot)
    {
        string tomlPath = Path.Combine(steamRoot, "opensteamtool.toml");
        if (!_fs.FileExists(tomlPath)) return false;

        var lines = _fs.ReadAllLines(tomlPath);
        int header = Array.FindIndex(lines, l => IsActiveTableHeader(l, "cloud"));
        if (header < 0) return false;

        for (int i = header + 1; i < lines.Length; i++)
        {
            if (IsActiveAnyTableHeader(lines[i])) break;            // next section → done
            string t = lines[i].TrimStart();
            if (t.StartsWith('#')) continue;                       // commented → ignore
            var m = EnabledValueRegex.Match(t);
            if (m.Success) return m.Groups["val"].Value.Equals("true", StringComparison.OrdinalIgnoreCase);
        }
        return false;
    }
}
