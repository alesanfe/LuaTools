namespace LuaTools.Domain.Health;

/// <summary>Update state for one managed component (app, plugin, or unlocker mode).</summary>
public sealed record HealthUpdate(
    string Component,
    HealthSeverity Severity,
    string Code,
    string? CurrentVersion,
    string? LatestVersion);
