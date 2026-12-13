namespace LuaTools.Domain.Health;

/// <summary>Presentation-neutral copy of the connectivity states the health model understands.</summary>
public enum HealthNetworkState
{
    Unknown,
    Online,
    BackendUnavailable,
    Offline,
}
