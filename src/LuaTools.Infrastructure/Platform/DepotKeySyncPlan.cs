namespace LuaTools.Infrastructure.Platform;

/// <summary>Outcome of a depot-key sync computation. Pure data — no IO happened yet.</summary>
/// <param name="Added">Keys missing from config.vdf that the modified text includes.</param>
/// <param name="AlreadyPresent">Keys already in config.vdf with the same value (case-insensitive).</param>
/// <param name="Error">Null on success; otherwise a user-facing reason and nothing was computed.</param>
/// <param name="ModifiedText">The full byte-equivalent replacement text when keys were added.</param>
public sealed record DepotKeySyncPlan(
    int Added,
    int AlreadyPresent,
    string? Error,
    string? ModifiedText)
{
    /// <summary>True when the computation produced a write or a clean no-op.</summary>
    public bool Success => Error is null;
}
