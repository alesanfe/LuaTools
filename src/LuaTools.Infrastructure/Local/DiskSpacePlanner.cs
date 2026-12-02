using System.IO;

namespace LuaTools.Infrastructure.Local;

/// <summary>
/// Pre-operation disk check: required space = payload + temp copy + backup + margin, where the
/// margin is the larger of 10% of required or 5 GB. One cheap DriveInfo read — call it before
/// queueing a download so "disk full" fails before a byte moves.
/// </summary>
public static class DiskSpacePlanner
{
    public sealed record DiskPlan(bool Ok, long FreeBytes, long RequiredBytes, long MarginBytes);

    /// <summary>Plan for <paramref name="requiredBytes"/> on the volume containing
    /// <paramref name="targetPath"/>. Ok=false when free space can't cover required+margin.</summary>
    public static DiskPlan Plan(string targetPath, long requiredBytes) =>
        PlanFreeSpace(FreeFor(targetPath), requiredBytes);

    /// <summary>Pure core — free-space lookup injected so the margin rule is unit-testable.</summary>
    public static DiskPlan PlanFreeSpace(long freeBytes, long requiredBytes)
    {
        long margin = Math.Max(requiredBytes / 10, 5L * 1024 * 1024 * 1024);
        return new DiskPlan(freeBytes >= requiredBytes + margin, freeBytes, requiredBytes, margin);
    }

    /// <summary>Free bytes on the volume containing the path (root resolved from it). 0 when the
    /// path can't be mapped to a drive — callers treat that as "unknown", not "plenty".</summary>
    public static long FreeFor(string targetPath)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(targetPath));
            return root is null ? 0 : new DriveInfo(root).AvailableFreeSpace;
        }
        catch { return 0; }
    }
}
