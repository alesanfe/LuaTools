namespace LuaTools.Infrastructure.Platform;

/// <summary>Per-file outcome of a restore pass.</summary>
public sealed record VanillaRestoreOutcome(
    IReadOnlyList<string> Restored,
    IReadOnlyList<string> Failed,
    IReadOnlyList<string> HashMismatch);
