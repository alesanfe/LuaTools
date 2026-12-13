namespace LuaTools.Domain.Health;

/// <summary>The single next action the health model considers most important.</summary>
public sealed record HealthRecommendation(
    string Code,
    HealthSubsystem Subsystem,
    HealthSeverity Severity,
    string ActionId,
    IReadOnlyDictionary<string, string>? Facts = null);
