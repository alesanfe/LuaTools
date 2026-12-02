namespace LuaTools.Domain.Lua;


/// <summary>Everything the storage row needs to show: totals plus what Groom could free.</summary>
public sealed record VaultStats(
    long TotalBytes, int LuaFiles,
    long OrphanBytes, int OrphanFiles,
    long CorruptBytes, int CorruptFiles,
    long EvictableBytes, int EvictableVariants)
{
    /// <summary>Bytes Groom frees without touching a single variant.</summary>
    public long RecoverableBytes => OrphanBytes + CorruptBytes;
}


/// <summary>Totals from one groom pass.</summary>
public sealed record VaultGroomResult(
    int OrphansDeleted, int CorruptQuarantined, int VariantsEvicted, long BytesFreed);
