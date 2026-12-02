namespace LuaTools.Infrastructure.Caching;


public sealed class ThumbnailCacheAdmin(ThumbnailCache cache) : ICacheAdmin
{
    public string Id => "thumbs";
    public string DisplayName => "Remote thumbnails";
    public bool CanClear => true;
    public CachePolicy Policy => new(
        KeyType: "sha256(remote URL)[:16]",
        ValueType: "image bytes (*.img — jpeg/png/gif/webp by magic)",
        Ttl: null,
        MaxBytes: null,
        Eviction: "none — bounded by the catalog pages actually browsed",
        NegativeSemantics: "_dead set for the session (404/bad bytes/unreachable)",
        Invalidation: "manual Clear; image magic re-checks on write",
        Persistence: "%AppData%\\LuaToolsGui\\modthumbs",
        Provenance: "provider APIs — steam preview_url");

    public CacheStats GetStats() => ThumbnailCache.GetAdminStats();
    public void Clear() => cache.ClearAll();
}
