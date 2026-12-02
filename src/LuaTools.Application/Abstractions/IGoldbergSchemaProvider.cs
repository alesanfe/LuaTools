using LuaTools.Domain;

namespace LuaTools.Application.Abstractions;

/// <summary>
/// Source of Goldberg achievement/stat schemas. Providers are tried in a fixed order —
/// local cache first (offline-friendly), then the LuaTools backend, then a user-supplied
/// Steam Web API key, then manual import — and the FIRST provider reporting
/// <see cref="GoldbergSchemaResult.Complete"/> wins. No provider may synthesize a "complete"
/// schema by merging partial sources.
/// </summary>
public interface IGoldbergSchemaProvider
{
    /// <summary>Stable identifier for logs/diagnostics ("cache", "backend", "webapi", "manual").</summary>
    string Source { get; }

    /// <summary>True when this provider needs credentials that may not be configured
    /// (e.g. a Steam Web API key). Providers that don't need credentials return false.</summary>
    bool RequiresCredentials { get; }

    /// <summary>Fetch the schema for <paramref name="appId"/>. Must return a typed
    /// <see cref="GoldbergSchemaStatus"/> — never throw for expected unavailability
    /// (offline, 404, denied); throw only for programmer error.</summary>
    Task<GoldbergSchemaResult> GetSchemaAsync(long appId, CancellationToken ct = default);
}
