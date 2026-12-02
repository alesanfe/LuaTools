using LuaTools.Domain.Lua;

namespace LuaTools.Application.Abstractions;


/// <summary>
/// Bounded-store admin surface of the Lua vault: read-only accounting + the groom that
/// enforces the byte cap. The vault is a store, not a cache — this is the narrow port the
/// settings row and the `cache` CLI verbs orchestrate, kept separate from
/// <see cref="ICacheAdmin"/> (disposable caches) because presets and pinned builds are user
/// data that no admin verb may evict.
/// </summary>
public interface IVaultAdmin
{
    /// <summary>Size/orphan/corruption accounting. Pure read; <see cref="Groom"/> does the deleting.</summary>
    VaultStats CollectStats(CancellationToken cancellationToken = default);

    /// <summary>Bound the vault to <paramref name="maxBytes"/>: delete orphans, quarantine
    /// corrupt files, then LRU-evict eligible variants until under the cap. Never removes the
    /// active variant, manifest-pinned builds or presets.</summary>
    VaultGroomResult Groom(long maxBytes, CancellationToken cancellationToken = default);
}
