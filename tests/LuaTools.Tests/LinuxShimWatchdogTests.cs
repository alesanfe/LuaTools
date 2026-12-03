using LuaTools.Domain.Linux;
using Xunit;

namespace LuaTools.Tests;

/// <summary>Decision-matrix tests for the shim watchdog (ADR-0018 slice 6) — the anti-loop
/// settle/cooldown pattern is the whole point, so every timing boundary is exercised.</summary>
public sealed class LinuxShimWatchdogTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Shimmed_Steam_Is_Idle_And_Resets_Observation()
    {
        var (action, since) = LinuxShimWatchdog.Decide(T0, steamRunning: true, shimLoaded: true, T0, null);

        Assert.Equal(ShimWatchdogAction.Idle, action);
        Assert.Null(since);
    }

    [Fact]
    public void Absent_Steam_Is_Idle()
    {
        var (action, _) = LinuxShimWatchdog.Decide(T0, steamRunning: false, shimLoaded: false, null, null);

        Assert.Equal(ShimWatchdogAction.Idle, action);
    }

    [Fact]
    public void First_Unshimmed_Sighting_Starts_Settling_Without_Acting()
    {
        // Steam spawns many helpers at startup — acting now could kill a client still loading its shim
        var (action, since) = LinuxShimWatchdog.Decide(T0, steamRunning: true, shimLoaded: false, null, null);

        Assert.Equal(ShimWatchdogAction.Idle, action);
        Assert.Equal(T0, since);
    }

    [Fact]
    public void Unshimmed_Past_Settle_Travels_To_Restart()
    {
        var since = T0 - LinuxShimWatchdog.Settle - TimeSpan.FromSeconds(1);
        var (action, _) = LinuxShimWatchdog.Decide(T0, steamRunning: true, shimLoaded: false, since, null);

        Assert.Equal(ShimWatchdogAction.RestartSteam, action);
    }

    [Fact]
    public void Recent_Restart_Converts_Action_To_Cooldown()
    {
        // the anti-loop: something prevents the shim from loading — don't restart every 8 seconds
        var since = T0 - LinuxShimWatchdog.Settle - TimeSpan.FromSeconds(1);
        var lastRestart = T0 - TimeSpan.FromSeconds(30);
        var (action, _) = LinuxShimWatchdog.Decide(T0, steamRunning: true, shimLoaded: false, since, lastRestart);

        Assert.Equal(ShimWatchdogAction.Cooldown, action);
    }

    [Fact]
    public void Expired_Cooldown_Allows_Restart_Again()
    {
        var since = T0 - LinuxShimWatchdog.Settle - TimeSpan.FromSeconds(1);
        var lastRestart = T0 - LinuxShimWatchdog.CooldownPeriod - TimeSpan.FromSeconds(1);
        var (action, _) = LinuxShimWatchdog.Decide(T0, steamRunning: true, shimLoaded: false, since, lastRestart);

        Assert.Equal(ShimWatchdogAction.RestartSteam, action);
    }

    [Fact]
    public void Observation_Survives_Settle_Boundary_Continuously()
    {
        // exactly at the boundary: still inside the window (strict less-than)
        var since = T0 - LinuxShimWatchdog.Settle;
        var (action, kept) = LinuxShimWatchdog.Decide(T0, steamRunning: true, shimLoaded: false, since, null);

        Assert.Equal(ShimWatchdogAction.RestartSteam, action); // boundary reached = act
        Assert.Equal(since, kept);
    }
}
