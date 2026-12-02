using LuaTools.Infrastructure.Network;

namespace LuaTools.Infrastructure.Caching;


public sealed class NegativeCacheAdmin(NegativeCacheService cache) : ICacheAdmin
{
    public string Id => "negative";
    public string DisplayName => "Negative cache (404/429)";
    public bool CanClear => true;
    public CachePolicy Policy => new(
        KeyType: "full request URL (per mirror candidate)",
        ValueType: "negated-until timestamp",
        Ttl: TimeSpan.FromMinutes(10), // 404 policy TTL; 429 uses Retry-After clamped to 30 min
        MaxBytes: null,
        Eviction: "lazy expiry on read — entries re-probe after TTL",
        NegativeSemantics: "404 → 10 min; 429 → Retry-After (≤30 min); 5xx/network NEVER cached",
        Invalidation: "per-key Invalidate() or Clear all",
        Persistence: "in-memory only — restart re-probes (conservative for a miss-cache)",
        Provenance: "GithubProxy response classification");

    public CacheStats GetStats() => new(cache.Count, 0, null);
    public void Clear() => cache.ClearAll();
}
