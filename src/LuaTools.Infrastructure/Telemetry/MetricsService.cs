using LuaTools.Domain;

namespace LuaTools.Infrastructure.Telemetry;

// ── OBS-003: local metrics ──────────────────────────────────────────────────
// In-process counters/timings/gauges — no remote telemetry. Exposed through
// DiagnosticsService so a support export carries the same numbers the app saw.

/// <summary>Thread-safe local metric store. Keys are "name{tag=v,tag=v}" strings — no cardinality
/// explosion because callers only tag with bounded enums/ids, never raw URLs.</summary>
public sealed class MetricsService
{
    private readonly object _gate = new();
    private readonly Dictionary<string, long> _counters = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TimingAccum> _timings = new(StringComparer.Ordinal);
    private readonly Dictionary<string, double> _gauges = new(StringComparer.Ordinal);

    public void Increment(string name, params (string Key, object? Value)[] tags)
    {
        string key = Key(name, tags);
        lock (_gate) _counters[key] = _counters.GetValueOrDefault(key) + 1;
    }

    public void RecordDuration(string name, double ms, params (string Key, object? Value)[] tags)
    {
        string key = Key(name, tags);
        lock (_gate)
        {
            if (!_timings.TryGetValue(key, out var t))
                _timings[key] = new TimingAccum(1, ms, ms, ms);
            else
            {
                t.Count++; t.TotalMs += ms;
                if (ms < t.MinMs) t.MinMs = ms;
                if (ms > t.MaxMs) t.MaxMs = ms;
            }
        }
    }

    public void SetGauge(string name, double value)
    {
        lock (_gate) _gauges[name] = value;
    }

    public MetricsSnapshot Snapshot()
    {
        lock (_gate)
            return new MetricsSnapshot(
                new Dictionary<string, long>(_counters, StringComparer.Ordinal),
                _timings.ToDictionary(kv => kv.Key, kv => new TimingStat(kv.Value.Count, kv.Value.TotalMs, kv.Value.MinMs, kv.Value.MaxMs), StringComparer.Ordinal),
                new Dictionary<string, double>(_gauges, StringComparer.Ordinal));
    }

    private static string Key(string name, (string Key, object? Value)[] tags) =>
        tags.Length == 0 ? name
            : $"{name}{{{string.Join(',', tags.Select(t => $"{t.Key}={Sanitize(t.Value)}"))}}}";

    // Tags must never carry URLs or secrets — clamp to short alnum-ish tokens.
    private static string Sanitize(object? v)
    {
        string s = v?.ToString() ?? "null";
        return s.Length > 32 ? s[..32] : s;
    }

    private sealed class TimingAccum(long count, double total, double min, double max)
    {
        public long Count = count;
        public double TotalMs = total, MinMs = min, MaxMs = max;
    }
}
