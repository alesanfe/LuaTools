namespace LuaTools.Infrastructure.Platform;

/// <summary>Options for <see cref="AppManifestStore.UpdateAsync"/>.</summary>
/// <param name="DryRun">Compute the change list and hashes without touching disk.</param>
/// <param name="LockTimeout">How long to wait for the per-file lock (default 30 s).</param>
/// <param name="KeepBackups">How many timestamped <c>.bak</c> siblings to retain (0 = keep all).</param>
public sealed record AcfUpdateOptions(
    bool DryRun = false,
    TimeSpan? LockTimeout = null,
    int KeepBackups = 5);
