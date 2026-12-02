using System.IO;
using LuaTools.Domain.Downloads;

namespace LuaTools.Infrastructure.Sources;

/// <summary>RES-001: depotcache + Steam's own copy — already on disk, zero network.</summary>
public sealed class DepotCacheManifestSource(DepotDownloaderService depotTool) : IManifestSource
{
    public string Name => "depotcache";
    public int Priority => 0;
    public ManifestSourceCaps Capabilities => ManifestSourceCaps.Local;

    public Task<ManifestSourceResult?> TryFetchAsync(ManifestFetchRequest request, CancellationToken ct)
    {
        // ResolveManifestPath only accepts a file that actually parses as this depot's manifest —
        // a corrupt cache file falls through to the remote sources.
        return Task.FromResult<ManifestSourceResult?>(
            depotTool.ResolveManifestPath(request.DepotId, request.ManifestId) is { } path
                ? new ManifestSourceResult(path, "depotcache")
                : null);
    }
}

