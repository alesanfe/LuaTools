namespace LuaTools.Domain;


public sealed record MetricsSnapshot(
    IReadOnlyDictionary<string, long> Counters,
    IReadOnlyDictionary<string, TimingStat> Timings,
    IReadOnlyDictionary<string, double> Gauges);
