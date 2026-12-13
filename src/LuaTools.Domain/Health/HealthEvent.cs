namespace LuaTools.Domain.Health;

/// <summary>One recent error surfaced to the user, normalized across notifications and operation history.</summary>
public sealed record HealthEvent(
    string Source,
    string Title,
    string Message,
    DateTimeOffset At,
    string? Code = null);
