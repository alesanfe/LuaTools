namespace LuaTools.Infrastructure.Caching;


internal sealed class VaultCacheAdmin(LuaVault vault) : ICacheAdmin
{
    public string Id => "luavault";
    public string DisplayName => "Lua vault";
    public bool CanClear => false; // user content — Groom handles bounds, never bulk delete
    public CachePolicy Policy => new(
        KeyType: "(appId, sha256) content-addressed",
        ValueType: "lua text + variant metadata (index.json)",
        Ttl: null,
        MaxBytes: SettingsService.VaultLimitDefaultBytes,
        Eviction: "LRU over non-active, non-pinned, non-preset variants; presets and pins are never auto-evicted",
        NegativeSemantics: "none — absence is just 'not captured'",
        Invalidation: "sha256 mismatch → quarantine; explicit Delete() refuses the active variant",
        Persistence: "%AppData%\\LuaToolsGui\\luavault",
        Provenance: "downloaded luas, Steam live file, user edits");

    public CacheStats GetStats()
    {
        var s = vault.CollectStats();
        return new(s.LuaFiles, s.TotalBytes, null);
    }
    public void Clear() { /* CanClear=false */ }
}
