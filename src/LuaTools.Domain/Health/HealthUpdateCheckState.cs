namespace LuaTools.Domain.Health;

/// <summary>Truthful result of the app's own automatic update probe.</summary>
public enum HealthUpdateCheckState
{
    /// <summary>No probe result is available yet.</summary>
    Unknown,
    /// <summary>This build is not Velopack-managed (for example a development checkout).</summary>
    Unmanaged,
    /// <summary>A reachable feed confirmed no newer update.</summary>
    UpToDate,
    /// <summary>An update is downloaded and staged.</summary>
    Staged,
    /// <summary>Every configured feed/probe failed, so the update state cannot be known.</summary>
    Failed,
}
