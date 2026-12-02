using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using LuaTools.Domain;

using System.Globalization;
namespace LuaTools.Infrastructure.Platform;

public partial class UnlockerService {
    // ── Install / switch ─────────────────────────────────────────────

    /// <summary>Download + verify a mode's files, place them in the Steam root, remove the other mode's
    /// unique files, and persist the selection. Best-effort per file (locked files land in Failed).</summary>
    public async Task<ModeInstallResult> InstallAsync(
        UnlockerMode mode, IProgress<double?>? progress = null, CancellationToken ct = default)
    {
        var def = Def(mode);

        // Custom: selecting it is the whole operation. Nothing is downloaded, nothing is written to
        // the Steam root, and whatever the user has installed is left exactly as it is.
        if (def.Kind == ModeKind.Manual)
        {
            settings.SelectedMode = mode.ToString();
            return ModeInstallResult.Ok();
        }

        string? root = steam.EffectivePath;
        if (root is null || !steam.IsValid)
            return ModeInstallResult.Fail(_strings.Get(StringKey.Err_SteamNotFound));

        var (release, manifest, version, resolveFail) = await ResolveBuildAsync(def, ct).ConfigureAwait(false);
        if (resolveFail is not null) return resolveFail;

        string staging = Path.Combine(Path.GetTempPath(), "LuaToolsGui", "mode", Guid.NewGuid().ToString("N"));
        try
        {
            _fs.CreateDirectory(staging);

            // 1. Stage + verify into temp.
            var stagedOutcome = await StageZipAsync(manifest, release, def, staging, progress, ct).ConfigureAwait(false);
            if (stagedOutcome.Failure is { } stageFail) return stageFail;
            Dictionary<string, string> staged = stagedOutcome.Staged!; // filename → staged path
            string? zipDigest = stagedOutcome.ZipDigest;

            // 2. Copy verified files into the Steam root (overwrite). Locked files → Failed (Steam running).
            var failed = CopyStagedFilesToRoot(def, staged, root);

            // 3. This mode is now the active one. (No cleanup of other modes' files. Just overwrite.)
            ActivateInstalledMode(mode, root, zipDigest, version);

            return failed.Count > 0
                ? new ModeInstallResult(false, _strings.Format(StringKey.Err_WriteFailedCount, failed.Count), failed)
                : ModeInstallResult.Ok();
        }
        catch (OperationCanceledException)
        {
            return ModeInstallResult.Fail(_strings.Get(StringKey.Err_Cancelled));
        }
        catch (Exception ex)
        {
            return ModeInstallResult.Fail(ex.Message);
        }
        finally
        {
            try { _fs.DeleteDirectory(staging, recursive: true); } catch { /* best effort */ }
        }
    }

    /// <summary>
    /// Resolve the build to install: manifest-backed modes (BST) name their own version and payload
    /// hash; the rest use the same (cached) release the card's status was based on, so what installs
    /// matches what was shown.
    /// </summary>
    private async Task<(GithubRelease? Release, UpdateManifest? Manifest, string? Version, ModeInstallResult? Failure)>
        ResolveBuildAsync(ModeDefinition def, CancellationToken ct)
    {
        if (def.UpdateManifestUrl is not null)
        {
            var manifest = await FetchUpdateManifestAsync(def, forceRefresh: false, ct).ConfigureAwait(false);
            if (manifest is null)
                return (null, null, null, ModeInstallResult.Fail(_strings.Get(StringKey.Err_UpdateServerUnreachable)));
            return (null, manifest, manifest.Version, null);
        }

        var release = await FetchReleaseAsync(def, forceRefresh: false, ct).ConfigureAwait(false);
        if (release is null)
            return (null, null, null, ModeInstallResult.Fail(_strings.Get(StringKey.Err_GithubUnreachable)));
        return (release, null, release.TagName, null);
    }

    /// <summary>Stage + verify into temp: resolve the zip URL (manifest-reported version or release
    /// asset), download, verify digest(s), extract only the wanted files.</summary>
    private async Task<(Dictionary<string, string>? Staged, string? ZipDigest, ModeInstallResult? Failure)>
        StageZipAsync(UpdateManifest? manifest, GithubRelease? release, ModeDefinition def,
            string staging, IProgress<double?>? progress, CancellationToken ct)
    {
        // Manifest modes build the asset URL from the reported version; release modes read it
        // off the release. Either way we land on the same "<name>-<version>-Release.zip" shape.
        string zipUrl, zipName;
        string? wantedZipDigest = null;
        if (manifest is not null)
        {
            zipName = (def.ZipAssetPattern ?? "").Replace("{version}", manifest.Version);
            zipUrl = $"https://github.com/{def.Owner}/{def.Repo}/releases/download/{manifest.Version}/{zipName}";
        }
        else
        {
            var asset = FindZipAsset(def, release!);
            if (asset is null)
                return (null, null, ModeInstallResult.Fail(_strings.Get(StringKey.Err_ReleaseMissingDownload)));
            zipName = asset.Name;
            zipUrl = asset.DownloadUrl;
            wantedZipDigest = AssetHash.ParseDigest(asset.Digest);
        }

        string zipPath = Path.Combine(staging, zipName);
        await DownloadToFileAsync(zipUrl, zipPath, progress, ct).ConfigureAwait(false);

        string zipDigest = AssetHash.OfFile(zipPath);
        if (wantedZipDigest is { } want && !zipDigest.Equals(want, StringComparison.OrdinalIgnoreCase))
            return (null, null, ModeInstallResult.Fail(_strings.Get(StringKey.Err_VerifyFailed)));

        var staged = ExtractWanted(zipPath, def.PlaceFiles, staging);
        var missing = def.PlaceFiles.Where(f => !staged.ContainsKey(f)).ToList();
        if (missing.Count > 0)
            return (null, null, ModeInstallResult.Fail(_strings.Format(StringKey.Err_DownloadMissingFiles, string.Join(", ", missing))));

        // Manifest modes don't publish a zip digest, so verify the payload file the manifest
        // DOES vouch for, once it's out of the archive.
        if (manifest is not null && staged.TryGetValue(manifest.File, out string? payload)
            && !AssetHash.OfFile(payload).Equals(manifest.Sha256, StringComparison.OrdinalIgnoreCase))
            return (null, null, ModeInstallResult.Fail(_strings.Format(StringKey.Err_VerifyFailedFile, manifest.File)));

        return (staged, zipDigest, null);
    }

    /// <summary>Copy verified staged files into the Steam root (overwrite). Locked files land in the
    /// returned failure list (Steam running). Best-effort per file.</summary>
    private List<string> CopyStagedFilesToRoot(ModeDefinition def, Dictionary<string, string> staged, string root)
    {
        var failed = new List<string>();
        foreach (string file in def.PlaceFiles)
        {
            try
            {
                string dest = Path.Combine(root, file);
                _fs.CopyFile(staged[file], dest, overwrite: true);
                StampNow(dest, _clock.Now);
            }
            catch
            {
                failed.Add(file);
            }
        }
        return failed;
    }

    /// <summary>Persist the just-installed mode as the active selection, record the installed zip
    /// digest/version for reference (the up-to-date check uses per-DLL hashes, not this), and point
    /// the unlocker's config at stplug-in. Both remaining install modes are OpenSteamTool-derived,
    /// so both want their config pointed at stplug-in.</summary>
    private void ActivateInstalledMode(UnlockerMode mode, string root, string? zipDigest, string? version)
    {
        settings.SelectedMode = mode.ToString();
        cache.OpenSteamToolsInstalledZipDigest = zipDigest;
        cache.OpenSteamToolsInstalledVersion = version;
        try { EnsureOpenSteamToolLuaPath(root); } catch { /* config tweak is best-effort */ }
    }

    // ── First-run auto-detect ────────────────────────────────────────

    /// <summary>
    /// One-time detection of an already-installed mode when none is selected yet. Hashes the on-disk
    /// DLLs against published digests, in priority order:
    ///   1. Bst: OpenSteamTool.dll vs the BST update manifest's sha256.
    ///   2. Ost (nightly): OpenSteamTool.dll vs any madoiscool/OST-Nightly release asset.
    ///   3. Ost (stable): dwmapi.dll AND xinput1_4.dll vs mendy-tools tag "ost-" (loose-DLL mirror;
    ///      OST ships a zip whose API digest isn't per-DLL, so we mirror the DLLs for hash-matching).
    ///      Still OST, just the other channel: GetStateAsync will offer the move to nightly.
    ///
    /// EVERY branch requires an EXACT hash match. Do not relax this to "the file exists": SteamTools
    /// shipped the same dwmapi.dll / xinput1_4.dll filenames, so a presence check would silently claim
    /// ex-SteamTools users as OST. Exactly the users ModeMigration deliberately routes to onboarding.
    /// Never auto-selects <see cref="UnlockerMode.Custom"/>; that's an explicit user choice.
    ///
    /// Persists the match as the active mode. Returns the detected mode, or null if nothing matched.
    /// </summary>
    public async Task<UnlockerMode?> DetectActiveModeAsync(CancellationToken ct = default)
    {
        string? root = steam.EffectivePath;
        if (root is null || !steam.IsValid) return null;

        UnlockerMode? detected = null;

        // The loader DLLs (dwmapi/xinput) are often byte-identical across builds, so the payload
        // OpenSteamTool.dll is what actually distinguishes BST from OST-nightly.
        string ostDll = Path.Combine(root, "OpenSteamTool.dll");
        if (_fs.FileExists(ostDll))
        {
            string? ostHash = AssetHash.TryOfFile(ostDll);

            var bstManifest = await FetchUpdateManifestAsync(Def(UnlockerMode.Bst), forceRefresh: false, ct).ConfigureAwait(false);
            if (bstManifest is not null
                && bstManifest.File.Equals("OpenSteamTool.dll", StringComparison.OrdinalIgnoreCase)
                && ostHash is not null
                && ostHash.Equals(bstManifest.Sha256, StringComparison.OrdinalIgnoreCase))
                detected = UnlockerMode.Bst;

            if (detected is null)
            {
                var nightly = await FetchAllReleasesAsync("madoiscool", "OST-Nightly", null, ct).ConfigureAwait(false);
                if (nightly is not null && nightly.Any(r => string.Equals(AssetDigest(r, "OpenSteamTool.dll"), ostHash)))
                    detected = UnlockerMode.Ost;
            }
        }

        // Stable OST via the loose-DLL mirror. Both DLLs must be present and each must hash-match SOME
        // ost- release. The two ship in SEPARATE releases, so they're matched independently.
        if (detected is null)
        {
            string dwmapi = Path.Combine(root, "dwmapi.dll");
            string xinput = Path.Combine(root, "xinput1_4.dll");
            if (_fs.FileExists(dwmapi) && _fs.FileExists(xinput))
            {
                var mirror = await FetchAllReleasesAsync(MirrorRepoOwner, MirrorRepo, null, ct).ConfigureAwait(false);
                var tagged = mirror?
                    .Where(r => r.TagName.StartsWith("ost-", StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (tagged is { Count: > 0 })
                {
                    string? dwmHash = AssetHash.TryOfFile(dwmapi);
                    string? xinHash = AssetHash.TryOfFile(xinput);
                    if (tagged.Any(r => string.Equals(AssetDigest(r, "dwmapi.dll"), dwmHash))
                        && tagged.Any(r => string.Equals(AssetDigest(r, "xinput1_4.dll"), xinHash)))
                        detected = UnlockerMode.Ost;
                }
            }
        }

        if (detected is { } m) settings.SelectedMode = m.ToString();
        return detected;
    }

    /// <summary>Digest (hex, no prefix) of a release's same-named asset, or null if absent.</summary>
    private static string? AssetDigest(GithubRelease r, string assetName) =>
        AssetHash.ParseDigest(r.Assets.FirstOrDefault(a => a.Name.Equals(assetName, StringComparison.OrdinalIgnoreCase))?.Digest);

    /// <summary>The same-named asset, or null if this release doesn't have it.</summary>
    private static GithubAsset? FindAsset(GithubRelease r, string assetName) =>
        r.Assets.FirstOrDefault(a => a.Name.Equals(assetName, StringComparison.OrdinalIgnoreCase));

    /// <summary>Fetch every release for a repo (per_page=100). If <paramref name="tag"/> is set, only
    /// that one release (wrapped in a list). Null on failure/offline.</summary>
    private async Task<List<GithubRelease>?> FetchAllReleasesAsync(string owner, string repo, string? tag, CancellationToken ct)
    {
        string url = tag is not null
            ? $"https://api.github.com/repos/{owner}/{repo}/releases/tags/{tag}"
            : $"https://api.github.com/repos/{owner}/{repo}/releases?per_page=100";
        try
        {
            // Routed via GithubProxy: direct, then mirrors (for blocked/throttled regions).
            using var res = await gh.SendAsync(url, ct).ConfigureAwait(false);
            if (res is null || !res.IsSuccessStatusCode) return null;
            string body = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (tag is not null)
            {
                var one = JsonSerializer.Deserialize<GithubRelease>(body, JsonOpts);
                return one is null ? null : [one];
            }
            return JsonSerializer.Deserialize<List<GithubRelease>>(body, JsonOpts);
        }
        catch
        {
            return null;
        }
    }
}
