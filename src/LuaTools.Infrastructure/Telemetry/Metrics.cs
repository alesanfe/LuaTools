using LuaTools.Domain;

namespace LuaTools.Infrastructure.Telemetry;


/// <summary>
/// Static accessor so hot paths (RetryPolicy, providers) can record without DI plumbing.
/// App assigns <see cref="Current"/> once at startup; everything degrades to no-ops before that.
/// </summary>
public static class Metrics
{
    public static MetricsService? Current { get; set; }

    public static void Increment(string name, params (string Key, object? Value)[] tags) =>
        Current?.Increment(name, tags);

    public static void RecordDuration(string name, double ms, params (string Key, object? Value)[] tags) =>
        Current?.RecordDuration(name, ms, tags);

    public static void SetGauge(string name, double value) => Current?.SetGauge(name, value);
}
