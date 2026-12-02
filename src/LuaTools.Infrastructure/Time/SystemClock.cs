namespace LuaTools.Infrastructure.Time;

/// <summary>The real wall clock. Singleton — it holds no state.</summary>
public sealed class SystemClock : IClock
{
    public static readonly SystemClock Instance = new();
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
    public DateTimeOffset Now => DateTimeOffset.Now;
}
