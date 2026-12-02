namespace LuaTools.Infrastructure.Platform;

/// <summary>What a dry-run vs. an applied appmanifest update reports back: the leaf-level change
/// list (always populated when the mutation differs), the backup path when a write happened, and
/// content hashes before/after for audit and retry decisions.</summary>
public sealed record AcfUpdateResult(
    bool Applied,
    IReadOnlyList<string> Changes,
    string? BackupPath,
    string? HashBefore,
    string? HashAfter,
    string OperationId);
