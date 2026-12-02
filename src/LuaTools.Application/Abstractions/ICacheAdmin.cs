using LuaTools.Domain;

namespace LuaTools.Application.Abstractions;


/// <summary>Uniform admin surface every cache implements. <see cref="Clear"/> exists per cache so one
/// can be emptied without touching the others; caches holding user data set <see cref="CanClear"/> false
/// (the LuaVault is a store, not a cache — presets and builds are user content).</summary>
public interface ICacheAdmin
{
    string Id { get; }
    string DisplayName { get; }
    CachePolicy Policy { get; }
    bool CanClear { get; }
    CacheStats GetStats();
    void Clear();
}
