using System.Globalization;
using System.IO;
using LuaTools.Application.Sources;
using LuaTools.Domain;
using LuaTools.Domain.Downloads;
using LuaTools.Infrastructure.Network;
using Microsoft.Extensions.Logging;

namespace LuaTools.Infrastructure.Sources;

/// <summary>
/// RES-001: depot manifests from pack-declared urls — the keyless middle of the fetch chain.
/// </summary>
/// <remarks>
/// <para>The API source behind this one is the only authenticated hop in a depot download: it needs
/// a signed-in user and every cache miss counts against its 120-per-10-minutes budget. A manifest
/// file is just bytes on a host though — the ManifestHub-style repos carry one
/// <c>&lt;depot&gt;_&lt;manifest&gt;.manifest</c> per depot on the game's branch — so a pack can name
/// where it lives and this source serves it with no account and no quota.</para>
///
/// <para>It cannot take the API source's slot entirely: it only fires when the caller knows the
/// appid (the urls are per-game) and when a pack actually declares depot addresses. Ranked below
/// the local depotcache and above the API so every hit is a miss the quota never sees.</para>
/// </remarks>
public sealed class PackDepotManifestSource(
    GithubProxy gh, DepotDownloaderService depotTool, LuaInstaller installer,
    IPackCatalog? packs = null, ILogger<PackDepotManifestSource>? log = null,
    DepotAppIndex? depotIndex = null) : IManifestSource
{
    public string Name => "pack-depot";
    public int Priority => 5;
    public ManifestSourceCaps Capabilities => ManifestSourceCaps.Remote;

    public async Task<ManifestSourceResult?> TryFetchAsync(ManifestFetchRequest request, CancellationToken ct)
    {
        if (packs is null) return null;

        // The urls are per-app; when the caller can't name it (CLI 'manifests fetch'), the local
        // depot→app index resolves the owning app — the same answer FromAppId gives for shared
        // depots upstream. No mapping at all → this source simply can't serve.
        long? appIdNullable = request.AppId ?? await ResolveAppIdAsync(request.DepotId, ct).ConfigureAwait(false);
        if (appIdNullable is not { } appId) return null;

        // Lazy load like ManifestJobFactory.ResolvePack: a queue-restored depot job can hit the
        // chain before any source resolution ran this session.
        if (packs.Sources.Count == 0)
            packs.Reload(SourceMeta.All.Keys.ToList());
        var sources = packs.Sources;
        if (sources.Count == 0) return null;

        // Something unusable may still sit under the right name; clear it before the fetch or the
        // install below skips the copy and hands the bad file straight back — same hazard the API
        // source discards first.
        depotTool.DiscardCachedManifest(request.DepotId, request.ManifestId);

        string staged = Path.Combine(Path.GetTempPath(),
            $"pack-depot-{request.DepotId}_{request.ManifestId}-{Guid.NewGuid():N}.manifest");
        try
        {
            foreach (var src in sources)
            {
                if (src.Kind is not SourceKind.DepotManifest) continue;
                if (await TrySourceUrlsAsync(src, request, appId, staged, ct).ConfigureAwait(false) is { } hit)
                    return hit;
            }

            return null; // no pack source had it — fall through to the API source
        }
        finally
        {
            try { if (File.Exists(staged)) File.Delete(staged); } catch { /* temp cleanup is best-effort */ }
        }
    }

    /// <summary>Walk one source's url+mirror templates; first verified manifest installed wins.</summary>
    private async Task<ManifestSourceResult?> TrySourceUrlsAsync(
        PackSource src, ManifestFetchRequest request, long appId, string staged, CancellationToken ct)
    {
        foreach (string url in Urls(src, request, appId))
        {
            try
            {
                await gh.DownloadAsync(url, staged, null, ct).ConfigureAwait(false);
                if (!File.Exists(staged) || new FileInfo(staged).Length == 0) continue;

                // A bad file that reaches depotcache is sticky — verify BEFORE installing,
                // the same gate the API source applies.
                if (!ManifestJobFactory.IsSteamManifest(staged)) continue;

                var installed = installer.InstallManifestFile(staged);
                if (installed.AnyFailed) continue;

                return new ManifestSourceResult(
                    depotTool.ResolveManifestPath(request.DepotId, request.ManifestId)
                        ?? throw new DownloadAbortedException("manifest installed but could not be resolved"),
                    $"pack:{src.Name}");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                log?.LogDebug(ex, "Pack depot source {Source} failed {Depot}/{Manifest}",
                    src.Name, request.DepotId, request.ManifestId);
            }
        }
        return null;
    }

    /// <summary>Depot → owning app via the persisted lancache-pics index; refreshes it when absent
    /// or stale. Null when the index can't help (no map, depot unknown to PICS).</summary>
    private async Task<long?> ResolveAppIdAsync(long depotId, CancellationToken ct)
    {
        if (depotIndex is null) return null;
        var hit = depotIndex.ResolveAppId(depotId);
        if (hit is not null) return hit;
        await depotIndex.EnsureFreshAsync(ct).ConfigureAwait(false);
        return depotIndex.ResolveAppId(depotId);
    }

    private static IEnumerable<string> Urls(PackSource src, ManifestFetchRequest req, long appId)
    {
        yield return Fill(src.Url, req, appId);
        foreach (string m in src.Mirrors) yield return Fill(m, req, appId);
    }

    private static string Fill(string template, ManifestFetchRequest req, long appId) =>
        template
            .Replace("{appid}", appId.ToString(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
            .Replace("{depotid}", req.DepotId.ToString(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
            .Replace("{manifestid}", req.ManifestId, StringComparison.OrdinalIgnoreCase);
}
