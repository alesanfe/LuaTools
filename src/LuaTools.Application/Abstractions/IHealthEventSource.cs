using LuaTools.Domain.Health;

namespace LuaTools.Application.Abstractions;

/// <summary>Read-only feed of recent user-facing errors, used by the unified health projection.</summary>
public interface IHealthEventSource
{
    /// <summary>At most <paramref name="max"/> newest error events.</summary>
    IReadOnlyList<HealthEvent> RecentErrors(int max);
}
