using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using LuaTools.Domain;

using System.Globalization;
namespace LuaTools.Infrastructure.Platform;

public partial class UnlockerService {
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
}
