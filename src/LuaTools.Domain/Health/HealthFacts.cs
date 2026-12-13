namespace LuaTools.Domain.Health;

/// <summary>
/// Raw, already-collected inputs for the unified health projection. Collecting facts is infrastructure;
/// reducing them to subsystem states is pure domain logic so the decision table is testable without
/// Steam, GitHub, WPF, or disk access.
/// </summary>
public sealed record HealthFacts
{
    public bool SteamValid { get; init; }
    public string? SteamPath { get; init; }
    public bool SignedIn { get; init; }
    public string? AccountDisplayName { get; init; }
    public HealthNetworkState Network { get; init; } = HealthNetworkState.Unknown;
    public UnlockerMode? SelectedMode { get; init; }
    public string? SelectedModeName { get; init; }
    public ModeStatus? ModeStatus { get; init; }
    public string? ModeLatestVersion { get; init; }
    public PluginStatus? Plugin { get; init; }
    public int ActiveDownloads { get; init; }
    public int ActionRequiredDownloads { get; init; }
    public int RecentFailedDownloads { get; init; }
    public IReadOnlyList<HealthOperation> Operations { get; init; } = [];
    public int CorruptStores { get; init; }
    public int LegacyStores { get; init; }
    public int TooNewStores { get; init; }
    public HealthUpdateCheckState AppUpdateState { get; init; } = HealthUpdateCheckState.Unknown;
    public string? AppUpdateVersion { get; init; }
    public IReadOnlyList<HealthEvent> RecentErrors { get; init; } = [];
}
