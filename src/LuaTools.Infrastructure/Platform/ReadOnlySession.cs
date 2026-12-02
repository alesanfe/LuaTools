namespace LuaTools.Infrastructure.Platform;

/// <summary>
/// LT-LOCK-002: ambient flag for a "viewer" second instance — one that lost the
/// single-instance mutex but was explicitly allowed to run (<c>--read-only</c> or
/// <c>LUATOOLS_READONLY=1</c>). The owning instance holds the data dir's truth; a viewer may
/// read everything but must never write the shared stores. Every mutating store checks
/// <see cref="Enabled"/> and turns its write into a logged no-op rather than racing the owner.
/// Set once at process start by Program; never flipped mid-session.
/// </summary>
public static class ReadOnlySession
{
    public static bool Enabled { get; set; }

    /// <summary>Short reason for logs/UI — why writes are being skipped.</summary>
    public const string Reason = "viewer instance — another LuaTools owns the data dir";
}
