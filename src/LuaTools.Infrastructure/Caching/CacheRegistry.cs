namespace LuaTools.Infrastructure.Caching;


/// <summary>Registry for the Settings "Caches" section — UI iterates this instead of knowing
/// each cache type.</summary>
public sealed class CacheRegistry
{
    public IReadOnlyList<ICacheAdmin> Caches { get; }

    public CacheRegistry(LuaVault vault, SteamAppInfoCache appInfo, CoverCache covers,
        ThumbnailCache thumbs, NegativeCacheService negative)
    {
        Caches =
        [
            new VaultCacheAdmin(vault),
            new AppInfoCacheAdmin(appInfo),
            new CoverCacheAdmin(covers),
            new ThumbnailCacheAdmin(thumbs),
            new NegativeCacheAdmin(negative),
        ];
    }
}
