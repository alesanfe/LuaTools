using System.Globalization;
using System.IO;
using LuaTools.Application.Abstractions;
using LuaTools.Application.Sources;
using LuaTools.Domain;
using LuaTools.Domain.Downloads;
using LuaTools.Infrastructure.Network;
using Microsoft.Extensions.Logging;

namespace LuaTools.Infrastructure.Sources;

/// <summary>
/// manifest.steam.run — a public depot-manifest API that needs nothing: no account, no key, and —
/// unlike the pack sources — not even an appid, since it is addressed by depot+manifest id alone.
/// Verified behavior: serves old manifestids (the pinned versions lua installs require), not just
/// latest, and answers repeated requests without throttling.
/// </summary>
/// <remarks>
/// Ranked between the pack sources and the authenticated API: pack mirrors win first (they are
/// the user's explicit choice), but this covers every depot no installed pack names — which is the
/// whole residual of <c>/api/givemethemanifestpunk</c>, now keyless. CLI
/// <c>manifests fetch &lt;depot&gt; &lt;manifest&gt;</c> benefits directly: it passes no appid and
/// this source needs none.
/// </remarks>
public sealed class SteamRunManifestSource(
    GithubProxy gh, DepotDownloaderService depotTool, LuaInstaller installer,
    ILogger<SteamRunManifestSource>? log = null) : IManifestSource
{
    public string Name => "steamrun";
    public int Priority => 7;
    public ManifestSourceCaps Capabilities => ManifestSourceCaps.Remote;

    public async Task<ManifestSourceResult?> TryFetchAsync(ManifestFetchRequest request, CancellationToken ct)
    {
        // Same stale-cache hazard as every other remote source: something unusable under the right
        // name must go before the fetch or InstallManifestFile skips the copy and hands it back.
        depotTool.DiscardCachedManifest(request.DepotId, request.ManifestId);

        string staged = Path.Combine(Path.GetTempPath(),
            $"steamrun-{request.DepotId}_{request.ManifestId}-{Guid.NewGuid():N}.manifest");
        try
        {
            var url = string.Create(CultureInfo.InvariantCulture,
                $"{AppConfig.SteamRunBaseUrl}/api/download_manifest?depot_id={request.DepotId}&manifest_id={Uri.EscapeDataString(request.ManifestId)}");
            await gh.DownloadAsync(url, staged, null, ct).ConfigureAwait(false);

            if (!File.Exists(staged) || new FileInfo(staged).Length == 0) return null;
            if (!ManifestJobFactory.IsSteamManifest(staged)) return null; // verify before it becomes sticky

            var installed = installer.InstallManifestFile(staged);
            if (installed.AnyFailed) return null;

            return new ManifestSourceResult(
                depotTool.ResolveManifestPath(request.DepotId, request.ManifestId)
                    ?? throw new DownloadAbortedException("manifest installed but could not be resolved"),
                "steamrun");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            log?.LogDebug(ex, "steam.run manifest fetch failed {Depot}/{Manifest}",
                request.DepotId, request.ManifestId);
            return null; // a miss just falls through to the API source
        }
        finally
        {
            try { if (File.Exists(staged)) File.Delete(staged); } catch { /* temp cleanup is best-effort */ }
        }
    }
}
