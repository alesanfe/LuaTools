using LuaTools.Domain;
using LuaTools.Domain.Downloads;
using LuaTools.Infrastructure.Network;

namespace LuaTools.Infrastructure.Sources;

/// <summary>
/// RES-001: ordered fan-out over the registered <see cref="IManifestSource"/>s. One source failing
/// (non-user-facing) logs and falls through to the next; a <see cref="DownloadAbortedException"/>
/// propagates because it carries a user-facing reason (signed out, no manifest). Provenance rides
/// along in <see cref="ManifestSourceResult"/>.
/// </summary>
public sealed class ManifestFetchChain
{
    private readonly IReadOnlyList<IManifestSource> _ordered;
    private readonly IAppStrings _strings;
    private readonly ProviderRegistry? _registry;

    public ManifestFetchChain(IEnumerable<IManifestSource> sources, IAppStrings? strings = null,
        ProviderRegistry? registry = null)
    {
        _ordered = sources.OrderBy(s => s.Priority).ToList();
        _strings = strings ?? NullAppStrings.Instance;
        _registry = registry;
    }

    public IReadOnlyList<IManifestSource> Sources => _ordered;

    /// <summary>First source to serve the manifest wins. Throws <see cref="DownloadAbortedException"/>
    /// when no source can — either a real failure bubbled up, or every source returned null.</summary>
    public async Task<ManifestSourceResult> FetchAsync(ManifestFetchRequest request, CancellationToken ct)
    {
        Exception? userError = null;
        foreach (var source in _ordered)
        {
            ct.ThrowIfCancellationRequested();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                if (await source.TryFetchAsync(request, ct).ConfigureAwait(false) is { } result)
                {
                    _registry?.Report(source.Name, ProviderOutcome.Success,
                        latencyMs: sw.Elapsed.TotalMilliseconds);
                    return result;
                }
                _registry?.Report(source.Name, ProviderOutcome.Transient, "no result",
                    sw.Elapsed.TotalMilliseconds);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) when (userError is null)
            {
                // Remember the first real failure, but keep trying: a local-cache parse error or a
                // backend hiccup shouldn't mask a source further down that can still serve us.
                _registry?.Report(source.Name, Classify(ex), ex.Message,
                    sw.Elapsed.TotalMilliseconds);
                userError = ex;
            }
            catch (Exception ex)
            {
                _registry?.Report(source.Name, Classify(ex), ex.Message,
                    sw.Elapsed.TotalMilliseconds);
            }
        }
        // Callers catch DownloadAbortedException specifically — wrap any other remembered
        // exception so a source's raw HttpRequestException/ApiException can't escape the contract.
        throw userError switch
        {
            null => new DownloadAbortedException(_strings.Get(StringKey.Depot_Err_NoManifest)),
            DownloadAbortedException => userError,
            _ => new DownloadAbortedException(userError.Message),
        };
    }

    /// <summary>Status-code-aware outcome: 429 → RateLimited, 401/403 → Unauthorized (sticky),
    /// everything else → Transient.</summary>
    private static ProviderOutcome Classify(Exception ex) => ex switch
    {
        ApiException { Status: System.Net.HttpStatusCode.TooManyRequests } => ProviderOutcome.RateLimited,
        ApiException
        {
            Status: System.Net.HttpStatusCode.Unauthorized
            or System.Net.HttpStatusCode.Forbidden
        } => ProviderOutcome.Unauthorized,
        _ => ProviderOutcome.Transient,
    };
}
