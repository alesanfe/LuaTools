using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LuaTools.Domain;
using LuaTools.Domain.Downloads;

namespace LuaTools.Domain.Depots;


/// <summary>One depot to fetch: which depot, which version, where its manifest is, and how big it is.</summary>
/// <param name="ManifestPath">
/// Absolute path to the <c>.manifest</c> in Steam's depotcache, or null when it isn't there yet. Null is
/// normal at pick time: the run loop resolves it, fetching from the API if needed, and rewrites the
/// record with <c>sel with { ManifestPath = … }</c> before handing it to
/// <see cref="DepotDownloaderService.RunAsync"/>.
/// </param>
/// <param name="ManifestId">
/// Null for a shared redistributable: its gid lives under <paramref name="FromAppId"/>, not the game's
/// app-info, and is resolved at download time along with the real size.
/// </param>
public record DepotSelection(long DepotId, string? ManifestId, string? ManifestPath, long Size)
{
    /// <summary>Owning app for a shared depot (see <see cref="ContentDepot.FromAppId"/>), else null.</summary>
    public long? FromAppId { get; init; }
}
