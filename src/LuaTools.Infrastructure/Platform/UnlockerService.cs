using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using LuaTools.Domain;

using System.Globalization;
namespace LuaTools.Infrastructure.Platform;

/// <summary>
/// Manages the mutually-exclusive Steam unlockers (OpenSteamTools / BetterSteamTools / Custom). Only
/// one is active at a time. Each managed mode resolves its own build, verifies files by sha256, and
/// installs into the Steam root; Custom downloads and verifies nothing, since the user owns those
/// files. Switching overwrites shared files but doesn't delete the previous mode's leftovers. The
/// active mode persists in settings.
/// </summary>
public class UnlockerService(SteamService steam, SettingsService settings, CacheService cache, GithubProxy gh,
    IClock? clock = null, IFileSystem? fs = null, IAppStrings? strings = null)
{
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    // S6444: config files are user-controlled input — bound every match so a hostile toml can't ReDoS the UI thread.
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(200);
    private static readonly Regex PathsKeyRegex = new(@"^paths\s*=", RegexOptions.None, RegexTimeout);
    private static readonly Regex BracketEndRegex = new(@"\[\s*$", RegexOptions.None, RegexTimeout);
    private static readonly Regex AnyTableHeaderRegex = new(@"^\[[^\[].*\]", RegexOptions.None, RegexTimeout);
    private static readonly Regex EnabledKeyRegex = new(@"^enabled\s*=", RegexOptions.None, RegexTimeout);
    private static readonly Regex EnabledValueRegex = new(@"^enabled\s*=\s*(?<val>\w+)", RegexOptions.None, RegexTimeout);

    // Per-mode cache of the GitHub release so re-opening the page doesn't hammer the API
    // (unauthenticated GitHub allows only 60 req/hr per IP). The "Check for updates" button forces a
    // fresh fetch (30s cooldown) for anyone who wants certainty sooner.
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(5);
    private readonly IClock _clock = clock ?? SystemClock.Instance;
    private readonly IFileSystem _fs = fs ?? PhysicalFileSystem.Instance;
    private readonly IAppStrings _strings = strings ?? NullAppStrings.Instance;

    private readonly Dictionary<UnlockerMode, (GithubRelease release, DateTime fetchedAt)> _releaseCache = new();
    private readonly Dictionary<UnlockerMode, (UpdateManifest manifest, DateTime fetchedAt)> _manifestCache = new();

    /// <summary>BetterSteamTools publishes its version + payload hash here instead of via the releases
    /// API. See <see cref="FetchUpdateManifestAsync"/>.</summary>
    private const string BstManifestUrl = AppConfig.BstManifestUrl;

    private IReadOnlyList<ModeDefinition>? _modes;

    /// <summary>Mode catalog with localized names/descriptions — built on first access so the
    /// <see cref="IAppStrings"/> seam (resolved in the ctor) is already in place.</summary>
    public IReadOnlyList<ModeDefinition> Modes => _modes ??= BuildModes();

    private IReadOnlyList<ModeDefinition> BuildModes() =>
    [
        // The nightly channel of upstream OpenSteamTool, built from main into our own OST-Nightly repo.
        // Carries native CloudRedirect support (see the add-on below).
        new ModeDefinition(UnlockerMode.Ost, "OpenSteamTools",
            Description: _strings.Get(StringKey.Mode_Desc_Ost),
            Kind: ModeKind.Zip,
            Owner: "madoiscool", Repo: "OST-Nightly",
            FixedTag: null,
            PlaceFiles: ["dwmapi.dll", "xinput1_4.dll", "OpenSteamTool.dll"],
            ZipAssetPattern: "OpenSteamTool-{version}-Release.zip"),

        // Our fork of OpenSteamTool. The dll/zip identifiers stay the upstream "OpenSteamTool" names.
        // They're real download and file targets inherited from the fork, and renaming them breaks
        // install. Only the mode's DisplayName is the new brand.
        new ModeDefinition(UnlockerMode.Bst, "BetterSteamTools",
            Description: _strings.Get(StringKey.Mode_Desc_Bst),
            Kind: ModeKind.Zip,
            Owner: "madoiscool", Repo: "BetterSteamTools",
            FixedTag: null,
            PlaceFiles: ["dwmapi.dll", "xinput1_4.dll", "OpenSteamTool.dll"],
            ZipAssetPattern: "OpenSteamTool-{version}-Release.zip",
            UpdateManifestUrl: BstManifestUrl),

        // Opt-out: the user installs and updates their own unlocker, and we place/verify nothing.
        new ModeDefinition(UnlockerMode.Custom, _strings.Get(StringKey.Mode_Name_Custom),
            Description: _strings.Get(StringKey.Mode_Desc_Custom),
            Kind: ModeKind.Manual,
            Owner: "", Repo: "",
            FixedTag: null,
            PlaceFiles: [],
            ZipAssetPattern: null),
    ];

    private ModeDefinition Def(UnlockerMode mode) => Modes.First(m => m.Mode == mode);

    /// <summary>The currently-active mode (the last one installed/selected), or null if none yet.</summary>
    public UnlockerMode? SelectedMode =>
        Enum.TryParse(settings.SelectedMode, out UnlockerMode m) ? m : null;

    /// <summary>Short display name of the active mode for status UI; null if none selected/detected yet.</summary>
    public string? SelectedModeDisplayName =>
        SelectedMode is { } m ? Def(m).DisplayName : null;

    /// <summary>
    /// Make sure the active OST/BST install is watching <c>config/stplug-in</c>, so luas written there
    /// hot-reload instead of needing a Steam restart.
    /// </summary>
    /// <remarks>
    /// The app no longer tells users to restart Steam after a lua change, because OST/BST re-read any
    /// directory listed in <c>opensteamtool.toml</c>'s <c>[lua] paths</c>. That makes this registration
    /// load-bearing rather than a nicety: previously it ran only inside <see cref="InstallAsync"/>, so a
    /// user who set their unlocker up outside this app got neither hot-reload nor restart advice.
    ///
    /// Safe to call repeatedly — the underlying edit is targeted, comment-preserving and append-only, and
    /// no-ops when the path is already present. Skipped for <c>Custom</c>, whose unlocker we know nothing
    /// about, and when no mode is selected.
    /// </remarks>
    public void EnsureLuaPathRegistered()
    {
        if (SelectedMode is not (UnlockerMode.Ost or UnlockerMode.Bst)) return;
        if (steam.EffectivePath is not { } root) return;
        try { EnsureOpenSteamToolLuaPath(root); } catch { /* config tweak is best-effort */ }
    }

    // ── State query ─────────────────────────────────────────────────

    /// <summary>Query GitHub + local files → this mode's status. Returns Unknown on any failure/offline.
    /// Cached briefly unless <paramref name="forceRefresh"/>.</summary>
    public async Task<ModeState> GetStateAsync(UnlockerMode mode, bool forceRefresh = false, CancellationToken ct = default)
    {
        var def = Def(mode);
        bool active = SelectedMode == mode;

        // Custom: the user owns their files. Nothing to fetch, nothing to compare.
        if (def.Kind == ModeKind.Manual)
            return new ModeState(mode, ModeStatus.UserManaged, active, null);

        string? root = steam.EffectivePath;
        if (root is null || !steam.IsValid)
            return new ModeState(mode, ModeStatus.Unknown, active, null);

        // BST publishes version + payload hash in a raw-hosted manifest, no releases API call.
        if (def.UpdateManifestUrl is not null)
        {
            var manifest = await FetchUpdateManifestAsync(def, forceRefresh, ct).ConfigureAwait(false);
            if (manifest is null) return new ModeState(mode, ModeStatus.Unknown, active, null);
            return new ModeState(mode, ManifestStatus(manifest, root), active, manifest.Version);
        }

        // OST: recognise BOTH channels. An exact match against the nightly release means up to date;
        // an exact match against the stable "ost-" mirror means the user is on stable OST, which is
        // still OST, but this mode ships nightly, so offer them the move.
        if (mode == UnlockerMode.Ost)
        {
            var (ostStatus, latestTag) = await OstStatusAsync(def, root, forceRefresh, ct).ConfigureAwait(false);
            return new ModeState(mode, ostStatus, active, latestTag);
        }

        return new ModeState(mode, ModeStatus.Unknown, active, null);
    }

    /// <summary>
    /// Status for a manifest-backed mode: the manifest names one payload file and its hash (for BST,
    /// OpenSteamTool.dll: the real change indicator; dwmapi/xinput are loaders that rarely move, so
    /// they're placed but not compared).
    /// </summary>
    private ModeStatus ManifestStatus(UpdateManifest manifest, string root)
    {
        string local = Path.Combine(root, manifest.File);
        if (!_fs.FileExists(local)) return ModeStatus.NotInstalled;
        return AssetHash.TryOfFile(local)?.Equals(manifest.Sha256, StringComparison.OrdinalIgnoreCase) switch
        {
            true => ModeStatus.UpToDate,
            false => ModeStatus.UpdateAvailable,
            null => ModeStatus.Unknown, // can't verify what we can't read (AV/denied) — not "outdated"
        };
    }

    /// <summary>
    /// OST status across both channels. Nightly builds differ per build in OpenSteamTool.dll, so that's
    /// the nightly indicator; stable OST is detected via the mendy-tools "ost-" mirror's per-DLL hashes
    /// (upstream only publishes a zip digest, not per-file ones).
    /// </summary>
    private async Task<(ModeStatus status, string? latestTag)> OstStatusAsync(
        ModeDefinition def, string root, bool forceRefresh, CancellationToken ct)
    {
        var nightly = await FetchReleaseAsync(def, forceRefresh, ct).ConfigureAwait(false);
        string ostDll = Path.Combine(root, "OpenSteamTool.dll");

        if (nightly is not null && _fs.FileExists(ostDll)
            && string.Equals(AssetDigest(nightly, "OpenSteamTool.dll"), AssetHash.OfFile(ostDll)))
            return (ModeStatus.UpToDate, nightly.TagName);

        // Not the current nightly. Fall back to the stable mirror to tell "on stable OST" apart from
        // "nothing installed": both end up as UpdateAvailable, but only the former is really OST.
        var (mirrorStatus, mirrorTag) = await OstMirrorStatusAsync(root, ct).ConfigureAwait(false);
        string? tag = nightly?.TagName ?? mirrorTag;

        if (mirrorStatus == ModeStatus.NotInstalled && !_fs.FileExists(ostDll))
            return (ModeStatus.NotInstalled, tag);
        if (nightly is null && mirrorStatus == ModeStatus.Unknown)
            return (ModeStatus.Unknown, tag);
        return (ModeStatus.UpdateAvailable, tag);
    }

    private const string MirrorRepoOwner = "mendy-tools";
    private const string MirrorRepo = "verynotsusdllsthataredefnotstrelated";

    /// <summary>
    /// OpenSteamTools status via the mendy-tools "ost-" mirror (real per-DLL hashes). Hash the on-disk
    /// dwmapi.dll against the mirror: matches the LATEST ost- release (by published_at) → UpToDate;
    /// matches an older ost- release (or files present but no match) → UpdateAvailable; absent → NotInstalled.
    /// Returns the latest ost- tag for display.
    /// </summary>
    private async Task<(ModeStatus status, string? latestTag)> OstMirrorStatusAsync(string root, CancellationToken ct)
    {
        string dwmapi = Path.Combine(root, "dwmapi.dll");
        if (!_fs.FileExists(dwmapi)) return (ModeStatus.NotInstalled, null);

        var releases = await FetchAllReleasesAsync(MirrorRepoOwner, MirrorRepo, null, ct).ConfigureAwait(false);
        if (releases is null) return (ModeStatus.Unknown, null);

        var ost = releases.Where(r => r.TagName.StartsWith("ost-", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(r => r.PublishedAt ?? DateTimeOffset.MinValue).ToList();
        if (ost.Count == 0) return (ModeStatus.Unknown, null);

        var latest = ost[0];
        string? dwmHash = AssetHash.TryOfFile(dwmapi);

        if (string.Equals(AssetDigest(latest, "dwmapi.dll"), dwmHash)) return (ModeStatus.UpToDate, latest.TagName);
        // Matches an older ost- release, or is present but unrecognized → an update exists.
        return (ModeStatus.UpdateAvailable, latest.TagName);
    }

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

        // No file → create a minimal one.
        if (!_fs.FileExists(tomlPath))
        {
            _fs.WriteAllText(tomlPath, $"[lua]\npaths = [\"{OstLuaPath}\"]\n");
            return;
        }

        var lines = _fs.ReadAllLines(tomlPath).ToList();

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

    /// <summary>Update: replace cloud_redirect.dll with the latest (verified). Fails with a "close Steam"
    /// message if Steam holds the existing dll open.</summary>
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

            try
            {
                string dest = Path.Combine(root, CloudRedirectDll);
                _fs.CopyFile(tmp, dest, overwrite: true);
                StampNow(dest, _clock.Now);
            }
            catch
            {
                // Steam has the loaded dll locked: surface a close-Steam message (same as mode install).
                return ModeInstallResult.Fail(_strings.Format(StringKey.Err_WriteFailedFile, CloudRedirectDll));
            }
            return ModeInstallResult.Ok();
        }
        catch (OperationCanceledException) { return ModeInstallResult.Fail(_strings.Get(StringKey.Err_Cancelled)); }
        catch (Exception ex) { return ModeInstallResult.Fail(ex.Message); }
        finally { try { _fs.DeleteDirectory(staging, recursive: true); } catch { /* best effort */ } }
    }

    /// <summary>Ensure opensteamtool.toml has an active [cloud] section with enabled = true|false. Mirrors
    /// EnsureOpenSteamToolLuaPath's targeted, comment-preserving editing.</summary>
    private void SetOpenSteamToolCloudEnabled(string steamRoot, bool enabled)
    {
        string tomlPath = Path.Combine(steamRoot, "opensteamtool.toml");
        string val = enabled ? "true" : "false";

        if (!_fs.FileExists(tomlPath))
        {
            _fs.WriteAllText(tomlPath, $"[cloud]\nenabled = {val}\n");
            return;
        }

        var lines = _fs.ReadAllLines(tomlPath).ToList();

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

    // ── Helpers ──────────────────────────────────────────────────────

    private async Task<GithubRelease?> FetchReleaseAsync(ModeDefinition def, bool forceRefresh, CancellationToken ct)
    {
        // Serve from cache within the TTL unless a forced refresh is requested.
        if (!forceRefresh
            && _releaseCache.TryGetValue(def.Mode, out var cached)
            && _clock.UtcNow.UtcDateTime - cached.fetchedAt < CacheTtl)
            return cached.release;

        string url = def.FixedTag is not null
            ? $"https://api.github.com/repos/{def.Owner}/{def.Repo}/releases/tags/{def.FixedTag}"
            : $"https://api.github.com/repos/{def.Owner}/{def.Repo}/releases/latest";
        try
        {
            // Routed via GithubProxy: direct, then mirrors (for blocked/throttled regions).
            using var res = await gh.SendAsync(url, ct).ConfigureAwait(false);
            if (res is null || !res.IsSuccessStatusCode) return null;
            var release = JsonSerializer.Deserialize<GithubRelease>(await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false), JsonOpts);
            if (release is not null) _releaseCache[def.Mode] = (release, _clock.UtcNow.UtcDateTime);
            return release;
        }
        catch
        {
            return null; // offline / rate-limited / parse error → caller maps to Unknown
        }
    }

    /// <summary>
    /// Fetch a mode's <c>latest.toml</c> update manifest. Version + payload filename + sha256.
    ///
    /// This is deliberately NOT an api.github.com call: it's a raw-hosted file, so a manifest-backed
    /// mode never spends any of the 60 req/hr unauthenticated GitHub API budget. It also gives a real
    /// per-file hash, which is the problem the "ost-" mirror repo exists to work around for the
    /// release-API modes. Routed through GithubProxy all the same. IsGithub covers
    /// raw.githubusercontent.com, so blocked regions still fall through to the mirrors.
    ///
    /// Shares the release cache's TTL, keyed by mode.
    /// </summary>
    private async Task<UpdateManifest?> FetchUpdateManifestAsync(ModeDefinition def, bool forceRefresh, CancellationToken ct)
    {
        if (def.UpdateManifestUrl is null) return null;
        if (!forceRefresh
            && _manifestCache.TryGetValue(def.Mode, out var cached)
            && _clock.UtcNow.UtcDateTime - cached.fetchedAt < CacheTtl)
            return cached.manifest;

        try
        {
            using var res = await gh.SendAsync(def.UpdateManifestUrl, ct).ConfigureAwait(false);
            if (res is null || !res.IsSuccessStatusCode) return null;
            var manifest = ParseUpdateManifest(await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            if (manifest is not null) _manifestCache[def.Mode] = (manifest, _clock.UtcNow.UtcDateTime);
            return manifest;
        }
        catch
        {
            return null; // offline / parse error → caller maps to Unknown
        }
    }

    /// <summary>
    /// Read the three keys we care about out of a flat <c>key = "value"</c> TOML. Hand-rolled on
    /// purpose. The file has no tables, arrays or nesting, so a TOML package would be a dependency
    /// bought for three lines of parsing.
    /// </summary>
    private static UpdateManifest? ParseUpdateManifest(string toml)
    {
        string? version = null, path = null, sha = null;
        foreach (string raw in toml.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            int eq = line.IndexOf('=');
            if (eq < 0) continue;

            string key = line[..eq].Trim();
            string value = line[(eq + 1)..].Trim().Trim('"');
            switch (key)
            {
                case "version": version = value; break;
                case "path": path = value; break;
                case "sha256": sha = value; break;
            }
        }

        if (version is null or "" || path is null or "" || sha is null or "") return null;
        // `path` is repo-relative ("opensteamtool/v1.0.0/OpenSteamTool.dll"); only the filename matters
        // to us, since that's what gets compared in the Steam root.
        return new UpdateManifest(version, Path.GetFileName(path), sha.ToLowerInvariant());
    }

    /// <summary>Find the small Release zip (matches the pattern, excludes any Debug build).</summary>
    private static GithubAsset? FindZipAsset(ModeDefinition def, GithubRelease release)
    {
        string wanted = (def.ZipAssetPattern ?? "").Replace("{version}", release.TagName);
        return release.Assets.FirstOrDefault(a =>
                   a.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase) &&
                   !a.Name.Contains("Debug", StringComparison.OrdinalIgnoreCase))
               ?? release.Assets.FirstOrDefault(a =>
                   a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                   a.Name.Contains("Release", StringComparison.OrdinalIgnoreCase) &&
                   !a.Name.Contains("Debug", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Extract just the wanted files from an archive into <paramref name="destDir"/>
    /// (flattened). Goes through ArchiveReader — same format detection and bounded copies as
    /// every other archive consumer; destination names come from the trusted wanted list,
    /// never from entry paths.</summary>
    private static Dictionary<string, string> ExtractWanted(string zipPath, string[] wanted, string destDir)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var reader = ArchiveReader.Open(zipPath);
        foreach (var entry in reader.Entries)
        {
            if (entry.IsDirectory || entry.LinkTarget is not null) continue;
            string? match = wanted.FirstOrDefault(w => w.Equals(entry.LeafName, StringComparison.OrdinalIgnoreCase));
            if (match is null || result.ContainsKey(match)) continue;
            string dest = Path.Combine(destDir, match);
            ArchiveEntryIO.CopyToFile(entry, dest);
            result[match] = dest;
        }
        return result;
    }

    // Asset download routed via GithubProxy: direct, then mirrors (for blocked/throttled regions).
    private Task DownloadToFileAsync(string url, string destPath, IProgress<double?>? progress, CancellationToken ct) =>
        gh.DownloadAsync(url, destPath, progress, ct);

    private void StampNow(string path, DateTimeOffset now)
    {
        try
        {
            _fs.SetCreationTime(path, now.LocalDateTime);
            _fs.SetLastWriteTime(path, now.LocalDateTime);
        }
        catch { /* cosmetic */ }
    }
}
