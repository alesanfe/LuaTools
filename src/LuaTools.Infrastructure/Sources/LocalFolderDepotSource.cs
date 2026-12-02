using System.IO;
using LuaTools.Application.Sources;
using LuaTools.Domain;
using LuaTools.Domain.Downloads;
using Microsoft.Extensions.Logging;

namespace LuaTools.Infrastructure.Sources;

/// <summary>
/// Depot manifests from the permanent local folder — <c>DataDir\sources\local\{appid}\
/// {depotid}_{manifestid}.manifest</c>. Ranked just above depotcache: a file the user staged
/// themselves outranks any network source, but the already-installed depotcache answer still wins
/// (it's the same bytes, already in place).
/// </summary>
/// <remarks>
/// Same gates as every other chain source: the file must parse as a real Steam manifest
/// (<see cref="ManifestJobFactory.IsSteamManifest"/>) before it is installed, and it lands through
/// <see cref="LuaInstaller.InstallManifestFile"/>, not a blind copy — a bad file under the local
/// folder can never poison depotcache.
/// </remarks>
public sealed class LocalFolderDepotSource(
    LocalFolderService local, DepotDownloaderService depotTool, LuaInstaller installer,
    ILogger<LocalFolderDepotSource>? log = null, DepotAppIndex? depotIndex = null) : IManifestSource
{
    public string Name => "local-folder";
    public int Priority => 1;
    public ManifestSourceCaps Capabilities => ManifestSourceCaps.Local;

    public async Task<ManifestSourceResult?> TryFetchAsync(ManifestFetchRequest request, CancellationToken ct)
    {
        // Appid narrows the scan to one folder; without it the depot→app index resolves the owner
        // (same answer PackDepotManifestSource gets), and a flat scan is the last resort.
        long? appId = request.AppId;
        if (appId is null && depotIndex is not null)
        {
            appId = depotIndex.ResolveAppId(request.DepotId);
            if (appId is null)
            {
                await depotIndex.EnsureFreshAsync(ct).ConfigureAwait(false);
                appId = depotIndex.ResolveAppId(request.DepotId);
            }
        }

        var path = local.FindDepotManifest(appId, request.DepotId, request.ManifestId);
        if (path is null) return null;

        depotTool.DiscardCachedManifest(request.DepotId, request.ManifestId);
        if (!ManifestJobFactory.IsSteamManifest(path))
        {
            log?.LogDebug("Local manifest {Path} is not a Steam manifest — ignored", path);
            return null;
        }
        if (installer.InstallManifestFile(path).AnyFailed) return null;

        return new ManifestSourceResult(
            depotTool.ResolveManifestPath(request.DepotId, request.ManifestId)
                ?? throw new DownloadAbortedException("manifest installed but could not be resolved"),
            "local-folder");
    }
}
