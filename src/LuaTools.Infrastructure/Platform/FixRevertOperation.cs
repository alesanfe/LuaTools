namespace LuaTools.Infrastructure.Platform;

/// <summary>One validated revert operation: restore this backup onto the target, or delete the
/// target (for files the fix added).</summary>
public sealed record FixRevertOperation(string RelativePath, bool RestoreBackup, string? BackupRelativePath);
