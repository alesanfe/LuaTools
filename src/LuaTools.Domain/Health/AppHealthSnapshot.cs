namespace LuaTools.Domain.Health;

/// <summary>Immutable health snapshot consumed by the dashboard.</summary>
public sealed record AppHealthSnapshot(
    DateTimeOffset CapturedAt,
    IReadOnlyList<SubsystemHealth> Subsystems,
    IReadOnlyList<HealthOperation> Operations,
    IReadOnlyList<HealthEvent> RecentErrors,
    IReadOnlyList<HealthUpdate> Updates,
    HealthRecommendation Recommendation,
    HealthSeverity OverallSeverity)
{
    public int AttentionCount => Subsystems.Count(s => s.Severity is HealthSeverity.Warning or HealthSeverity.Error);

    public SubsystemHealth? For(HealthSubsystem subsystem) =>
        Subsystems.FirstOrDefault(s => s.Subsystem == subsystem);
}
