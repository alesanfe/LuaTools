namespace LuaTools.Application.Abstractions;

/// <summary>
/// PORT-001: the system clock behind a seam. Services never read <see cref="DateTime.Now"/>/
/// <see cref="DateTimeOffset.UtcNow"/> directly, so tests can freeze time (cache TTLs, history
/// timestamps, rate-limit bookkeeping) and a port has exactly one type to reimplement.
/// </summary>
public interface IClock
{
    /// <summary>Current UTC instant.</summary>
    DateTimeOffset UtcNow { get; }

    /// <summary>Current local instant.</summary>
    DateTimeOffset Now { get; }
}
