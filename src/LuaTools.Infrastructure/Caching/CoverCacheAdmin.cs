namespace LuaTools.Infrastructure.Caching;


public sealed class CoverCacheAdmin(CoverCache cache) : ICacheAdmin
{
    public string Id => "covers";
    public string DisplayName => "Cover images";
    public bool CanClear => true;
    public CachePolicy Policy => new(
        KeyType: "appid",
        ValueType: "JPEG bytes (<appid>.jpg)",
        Ttl: null,
        MaxBytes: null,
        Eviction: "none — bounded by library size; placeholders never cached",
        NegativeSemantics: "_noCover set for the session (appids with no usable art)",
        Invalidation: "manual Clear; JPEG magic + placeholder fingerprint re-checks on read",
        Persistence: "%AppData%\\LuaToolsGui\\covers",
        Provenance: "cdn.cloudflare.steamstatic.com + appdetails header_image");

    public CacheStats GetStats() => CoverCache.GetAdminStats();
    public void Clear() => cache.ClearAll();
}
