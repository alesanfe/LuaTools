using System.Collections.Concurrent;
using LuaTools.Domain;

namespace LuaTools.Infrastructure.Network;

/// <summary>
/// Per-provider health + scoring. Every remote service reports its outcomes here; the registry
/// derives a state (<see cref="ProviderState"/>) and a 0..1 score used for diagnostics and future
/// source selection. Sticky states: Unauthorized needs an explicit clear (credential changed), and
/// Quarantined is a human decision — neither self-heals.
/// </summary>
public sealed class ProviderRegistry
{
    private readonly ConcurrentDictionary<string, Counters> _providers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Func<DateTimeOffset> _now;

    public ProviderRegistry() : this(() => DateTimeOffset.UtcNow) { }
    internal ProviderRegistry(Func<DateTimeOffset> now) => _now = now;

    private sealed class Counters
    {
        public int ConsecutiveFailures;
        public int TotalFailures;
        public DateTimeOffset? LastSuccessUtc;
        public DateTimeOffset? LastFailureUtc;
        public DateTimeOffset? RateLimitedUntilUtc;
        public ProviderState? StickyState; // Unauthorized / Quarantined / Disabled — set explicitly
        public double? LastLatencyMs;
        public string? LastError;
    }

    /// <summary>Record one call outcome. Cheap and thread-safe — call it from every provider.
    /// <paramref name="latencyMs"/> is optional; pass the measured call time when known.</summary>
    public void Report(string provider, ProviderOutcome outcome, string? error = null,
        double? latencyMs = null)
    {
        var c = _providers.GetOrAdd(provider, _ => new Counters());
        lock (c)
        {
            c.LastError = error;
            if (latencyMs is not null) c.LastLatencyMs = latencyMs;
            switch (outcome)
            {
                case ProviderOutcome.Success:
                    c.ConsecutiveFailures = 0;
                    c.LastSuccessUtc = _now();
                    break;
                case ProviderOutcome.RateLimited:
                    c.ConsecutiveFailures++;
                    c.TotalFailures++;
                    c.LastFailureUtc = _now();
                    c.RateLimitedUntilUtc = _now() + TimeSpan.FromMinutes(1);
                    break;
                case ProviderOutcome.Unauthorized:
                    c.StickyState = ProviderState.Unauthorized;
                    c.LastFailureUtc = _now();
                    break;
                default: // Transient + Invalid — plain failure
                    c.ConsecutiveFailures++;
                    c.TotalFailures++;
                    c.LastFailureUtc = _now();
                    break;
            }
        }
    }

    /// <summary>Set/clear a sticky state (Quarantined, Disabled) or lift Unauthorized after the
    /// credential changed (pass <see cref="ProviderState.Healthy"/> to clear).</summary>
    public void SetState(string provider, ProviderState state)
    {
        var c = _providers.GetOrAdd(provider, _ => new Counters());
        lock (c)
            c.StickyState = state is ProviderState.Healthy ? null : state;
    }

    /// <summary>Current state of one provider.</summary>
    public ProviderState State(string provider) => Health(provider).State;

    /// <summary>Health record for one provider (synthesizes a Healthy entry when never reported).</summary>
    public ProviderHealth Health(string provider)
    {
        var c = _providers.GetOrAdd(provider, _ => new Counters());
        lock (c) return Build(provider, c);
    }

    /// <summary>Snapshot of every reported provider, sorted worst-first — the health dashboard feed.</summary>
    public IReadOnlyList<ProviderHealth> Snapshot()
    {
        var list = new List<ProviderHealth>(_providers.Count);
        foreach (var kv in _providers)
            lock (kv.Value) list.Add(Build(kv.Key, kv.Value));
        list.Sort((a, b) => a.Score.CompareTo(b.Score));
        return list;
    }

    private ProviderHealth Build(string name, Counters c)
    {
        var now = _now();
        ProviderState state;
        if (c.StickyState is { } sticky)
            state = sticky;
        else if (c.RateLimitedUntilUtc is { } until && until > now)
            state = ProviderState.RateLimited;
        else if (c.ConsecutiveFailures >= 5)
            state = ProviderState.Offline;
        else if (c.ConsecutiveFailures >= 2)
            state = ProviderState.Degraded;
        else
            state = ProviderState.Healthy;

        // Score: 1.0 healthy and recently successful; decays with failures and staleness.
        double score = 1.0 / (1.0 + c.ConsecutiveFailures + (0.1 * c.TotalFailures));
        if (c.LastSuccessUtc is { } ok) score *= Math.Min(1.0, 0.5 + (0.5 / (1.0 + (now - ok).TotalDays)));
        if (c.StickyState is not null) score = 0; // unauthorized/disabled/quarantined can't serve
        return new ProviderHealth(name, state, c.ConsecutiveFailures,
            c.LastSuccessUtc, c.LastFailureUtc, score, c.LastLatencyMs, c.LastError);
    }
}
