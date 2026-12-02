using LuaTools.Application.Abstractions;
using LuaTools.Domain;

namespace LuaTools.Infrastructure.Goldberg;

/// <summary>
/// First link in the schema chain: the last-good cache under
/// <c>{DataDir}\goldberg-schemas\</c>. Fresh entries report
/// <see cref="GoldbergSchemaStatus.AvailableFromLocalCache"/>; entries past the TTL report
/// <see cref="GoldbergSchemaStatus.StaleSchema"/> (complete payload, flagged old — the
/// composite keeps looking for something fresher and only falls back to this).
/// </summary>
public sealed class LocalSchemaCacheProvider : IGoldbergSchemaProvider
{
    private readonly GoldbergSchemaCache _cache;

    public LocalSchemaCacheProvider(IPlatformPaths paths, IFileSystem? fs = null,
        IClock? clock = null, TimeSpan? ttl = null)
        : this(new GoldbergSchemaCache(GoldbergSchemaCache.DefaultDir(paths), fs, clock, ttl)) { }

    internal LocalSchemaCacheProvider(GoldbergSchemaCache cache) => _cache = cache;

    public string Source => "cache";
    public bool RequiresCredentials => false;

    public Task<GoldbergSchemaResult> GetSchemaAsync(long appId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (!_cache.TryRead(appId, GoldbergLanguage.Name(), out var json, out var fetched))
            return Task.FromResult(GoldbergSchemaResult.Missing(
                GoldbergSchemaStatus.UnavailableNotFound, Source));

        var status = _cache.IsFresh(fetched)
            ? GoldbergSchemaStatus.AvailableFromLocalCache
            : GoldbergSchemaStatus.StaleSchema;
        return Task.FromResult(GoldbergSchemaResult.Hit(status, json!, Source, fetched));
    }
}
