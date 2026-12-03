namespace LuaTools.Domain.Linux;

/// <summary>
/// Decision core of the Linux shim watchdog: Steam started outside LuaTools comes up without
/// <c>LD_AUDIT</c>, licenses silently stop working, and users read it as "LuaTools broke". The
/// watchdog notices and restarts Steam through the shimmed path — but Steam spawns many helper
/// processes during startup, so acting on the first unshimmed sighting would kill a client that is
/// still loading its shim. Pure decision logic with injected clock: the process probing and the
/// restart itself are the host's IO. Pattern ported from Kanax01/LuaTools-Linux (MIT)
/// SteamShimWatchService — settle/cooldown timings included, ADR-0018 slice 6.
/// </summary>
public static class LinuxShimWatchdog
{
    /// <summary>How long an unshimmed Steam must be continuously observed before acting — long
    /// enough for slow shim loads, short enough that users aren't left licenseless.</summary>
    public static readonly TimeSpan Settle = TimeSpan.FromSeconds(8);

    /// <summary>Minimum gap between restart actions — breaks the loop when something prevents the
    /// shim from ever loading (corrupt install, user launches vanilla Steam on purpose).</summary>
    public static readonly TimeSpan CooldownPeriod = TimeSpan.FromMinutes(2);

    /// <summary>Decide what to do this tick.</summary>
    /// <param name="now">Current time (injected — testable).</param>
    /// <param name="steamRunning">A steam process exists.</param>
    /// <param name="shimLoaded">The shim is in the process's environment/maps.</param>
    /// <param name="unshimmedSince">When continuous unshimmed observation began; null when the
    /// previous tick saw no unshimmed Steam. The caller persists this across ticks.</param>
    /// <param name="lastRestartAt">When the last restart action fired; null if never.</param>
    /// <returns>The action plus the updated <c>unshimmedSince</c> the caller must store.</returns>
    public static (ShimWatchdogAction Action, DateTimeOffset? UnshimmedSince) Decide(
        DateTimeOffset now,
        bool steamRunning,
        bool shimLoaded,
        DateTimeOffset? unshimmedSince,
        DateTimeOffset? lastRestartAt)
    {
        // no problem to track: either no Steam, or the shim is there — reset observation
        if (!steamRunning || shimLoaded)
            return (ShimWatchdogAction.Idle, null);

        var since = unshimmedSince ?? now;
        if (now - since < Settle)
            return (ShimWatchdogAction.Idle, since); // still settling — keep watching

        if (lastRestartAt is { } last && now - last < CooldownPeriod)
            return (ShimWatchdogAction.Cooldown, since);

        return (ShimWatchdogAction.RestartSteam, since);
    }
}
