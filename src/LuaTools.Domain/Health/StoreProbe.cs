namespace LuaTools.Domain.Health;

/// <summary>
/// LT-DATA-001: one persistent store to audit — a display name, the file (or a glob dir),
/// and the schemaVersion this build writes. <paramref name="Glob"/> probes every match
/// a null Glob probes the single <paramref name="Path"/>.
/// </summary>
public sealed record StoreProbe(
    string Name,
    string Path,
    int MaxVersion,
    string? Glob = null);
