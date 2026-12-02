using System.Runtime.InteropServices;

namespace LuaTools.Domain.Depots;


/// <summary>What a migration pass did. All counts, no exceptions: the pass is best-effort by design.</summary>
/// <param name="Moved">Manifests relocated into the real depotcache, where Steam can finally see them.</param>
/// <param name="AlreadyPresent">Skipped because the real folder already had that exact file.</param>
/// <param name="Rejected">Skipped because the file is not a valid manifest matching its own name.</param>
/// <param name="Failed">Tried and failed (locked, permissions, disk).</param>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct DepotCacheMigrationResult(int Moved, int AlreadyPresent, int Rejected, int Failed)
{
    /// <summary>True when nothing at all was found to consider, so there is nothing worth reporting.</summary>
    public bool IsEmpty => Moved == 0 && AlreadyPresent == 0 && Rejected == 0 && Failed == 0;
}
