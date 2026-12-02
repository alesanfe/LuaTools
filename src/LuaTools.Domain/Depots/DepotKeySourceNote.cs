namespace LuaTools.Domain.Depots;

/// <summary>Per-provider audit line from a <see cref="DepotKeyResult"/>: which source ran, how it
/// went, how many usable keys it yielded. NEVER carries key material — Diagnostics are safe to log.</summary>
public sealed record DepotKeySourceNote(
    string ProviderId,
    DepotKeySourceStatus Status,
    int KeyCount,
    string? Diagnostic);
