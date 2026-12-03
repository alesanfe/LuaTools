namespace LuaTools.Domain.Linux;

/// <summary>What the shim watchdog decided this tick.</summary>
public enum ShimWatchdogAction
{
    /// <summary>Nothing to do — shim loaded, Steam absent, or still settling.</summary>
    Idle,

    /// <summary>Steam is running without the shim past the settle window — restart it through the
    /// shimmed launcher so licenses work.</summary>
    RestartSteam,

    /// <summary>Steam runs unshimmed but a restart happened too recently — wait out the cooldown
    /// instead of looping restarts the user can't escape.</summary>
    Cooldown,
}
