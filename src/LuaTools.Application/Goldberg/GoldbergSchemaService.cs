using LuaTools.Application.Abstractions;
using LuaTools.Domain;

namespace LuaTools.Application.Goldberg;

/// <summary>
/// Chains <see cref="IGoldbergSchemaProvider"/>s in the contract order — cache → backend →
/// webapi → manual — and returns the FIRST provider reporting
/// <see cref="GoldbergSchemaResult.Complete"/>. No provider may merge partial data into a
/// "complete" answer; when nothing completes, the most actionable miss status is reported.
/// </summary>
/// <remarks>
/// A <see cref="GoldbergSchemaStatus.StaleSchema"/> result is a complete-but-old payload: it
/// never wins outright (a fresher source may still answer), but it is kept as the fallback so
/// an offline session still gets usable data with the staleness flag intact.
/// </remarks>
public sealed class GoldbergSchemaService
{
    private readonly IReadOnlyList<IGoldbergSchemaProvider> _providers;

    public GoldbergSchemaService(IEnumerable<IGoldbergSchemaProvider> providers)
    {
        _providers = providers.OrderBy(p => Rank(p.Source)).ToList();
    }

    /// <summary>The providers in chain order — exposed for diagnostics/tests.</summary>
    public IReadOnlyList<IGoldbergSchemaProvider> Providers => _providers;

    public async Task<GoldbergSchemaResult> GetSchemaAsync(long appId, CancellationToken ct = default)
    {
        GoldbergSchemaResult? stale = null;
        GoldbergSchemaResult? bestMiss = null;
        foreach (var provider in _providers)
        {
            var result = await provider.GetSchemaAsync(appId, ct).ConfigureAwait(false);
            if (result.Status == GoldbergSchemaStatus.StaleSchema)
            {
                stale ??= result;
                continue;
            }
            if (result.Complete) return result;
            bestMiss = PreferMiss(bestMiss, result);
        }
        return stale ?? bestMiss
            ?? GoldbergSchemaResult.Missing(GoldbergSchemaStatus.UnavailableNotFound);
    }

    /// <summary>Contract order from the port's doc comment; unknown sources sort last.</summary>
    private static int Rank(string source) => source switch
    {
        "cache" => 0,
        "backend" => 1,
        "webapi" => 2,
        "manual" => 3,
        _ => 99,
    };

    /// <summary>When every provider misses, surface the status a user can most plausibly act
    /// on: a denied credential beats a missing endpoint beats a generic "not found".</summary>
    private static int MissRank(GoldbergSchemaStatus status) => status switch
    {
        GoldbergSchemaStatus.UnavailableAccessDenied => 0,
        GoldbergSchemaStatus.InvalidSchema => 1,
        GoldbergSchemaStatus.UnavailableBackendMissing => 2,
        GoldbergSchemaStatus.UnavailableUpstreamError => 3,
        GoldbergSchemaStatus.UnavailableNoCredentials => 4,
        GoldbergSchemaStatus.UnavailableNotFound => 5,
        _ => 6,
    };

    private static GoldbergSchemaResult PreferMiss(GoldbergSchemaResult? current, GoldbergSchemaResult next) =>
        current is null || MissRank(next.Status) < MissRank(current.Status) ? next : current;
}
