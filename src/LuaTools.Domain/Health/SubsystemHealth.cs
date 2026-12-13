namespace LuaTools.Domain.Health;

/// <summary>
/// DEBT-001: one subsystem reduced to the shared health contract. <paramref name="Code"/> is a stable
/// machine-readable state key (for example <c>plugin.update-available</c>); presentation owns localization.
/// <paramref name="Facts"/> carries small display values (counts, versions, names) for interpolation.
/// </summary>
public sealed record SubsystemHealth(
    HealthSubsystem Subsystem,
    HealthSeverity Severity,
    string Code,
    IReadOnlyDictionary<string, string>? Facts = null);
