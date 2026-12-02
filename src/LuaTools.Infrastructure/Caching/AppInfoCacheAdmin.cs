namespace LuaTools.Infrastructure.Caching;


public sealed class AppInfoCacheAdmin(SteamAppInfoCache cache) : ICacheAdmin
{
    public string Id => "appinfo";
    public string DisplayName => "Steam app info";
    public bool CanClear => true;
    public CachePolicy Policy => new(
        KeyType: "appid",
        ValueType: "appdetails JSON blob (name, header image)",
        Ttl: null, // store metadata ages gracefully; delisted markers are self-healing
        MaxBytes: null,
        Eviction: "none — bounded by the Steam catalog actually browsed",
        NegativeSemantics: "empty/unparseable blob memoized as miss for the session",
        Invalidation: "manual Clear; corrupt blob reads as absent",
        Persistence: "%AppData%\\LuaToolsGui\\details",
        Provenance: "store.steampowered.com/api/appdetails");

    public CacheStats GetStats() => SteamAppInfoCache.GetAdminStats();
    public void Clear() => cache.ClearAll();
}
