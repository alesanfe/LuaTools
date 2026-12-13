namespace LuaTools.Domain.Health;

/// <summary>DEBT-001: the single severity vocabulary shared by every subsystem health probe.</summary>
public enum HealthSeverity
{
    /// <summary>The subsystem is working and needs no attention.</summary>
    Ok,
    /// <summary>Normal noteworthy state (for example work in progress or an optional sign-in).</summary>
    Info,
    /// <summary>The subsystem could not be evaluated truthfully.</summary>
    Unknown,
    /// <summary>The subsystem keeps working, but the user should act.</summary>
    Warning,
    /// <summary>The subsystem is broken or leaves user data/Steam in an unsafe state.</summary>
    Error,
}
