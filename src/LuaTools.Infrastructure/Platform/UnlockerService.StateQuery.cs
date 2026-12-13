using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using LuaTools.Domain;

using System.Globalization;
namespace LuaTools.Infrastructure.Platform;

public partial class UnlockerService
{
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

        return new ModeState(mode, ModeStatus.Unknown, active, null);
    }

    /// <summary>
    /// Status for a manifest-backed mode: the manifest names one payload file and its hash (for BST,
    /// OpenSteamTool.dll: the real change indicator; dwmapi/xinput are loaders that rarely move, so
    /// they're placed but not compared).
    /// </summary>
    private ModeStatus ManifestStatus(UpdateManifest manifest, string root)
    {
        // INT-002: an update this client must not apply is not "UpdateAvailable" — offering it
        // would dead-end the user in an install error. Incompatible is its own honest state.
        if (!ManifestCompatibility.IsCompatibleWithThisApp(manifest)) return ModeStatus.Incompatible;
        string local = Path.Combine(root, manifest.File);
        if (!_fs.FileExists(local)) return ModeStatus.NotInstalled;
        return AssetHash.TryOfFile(local)?.Equals(manifest.Sha256, StringComparison.OrdinalIgnoreCase) switch
        {
            true => ModeStatus.UpToDate,
            false => ModeStatus.UpdateAvailable,
            null => ModeStatus.Unknown, // can't verify what we can't read (AV/denied) — not "outdated"
        };
    }

}
