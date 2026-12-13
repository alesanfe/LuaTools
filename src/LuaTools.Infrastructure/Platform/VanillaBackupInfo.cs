namespace LuaTools.Infrastructure.Platform;

/// <summary>Summary of the current backup state for UI display.</summary>
public sealed record VanillaBackupInfo(bool HasBackup, DateTimeOffset? CreatedAtUtc, int FileCount);
