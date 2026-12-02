using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;

namespace LuaTools.Infrastructure.Network;


/// <summary>
/// Per-host failure accounting with an injectable clock for tests. Register once as a
/// singleton; <see cref="CircuitBreakers.Current"/> lets the static <see cref="AppHttp"/>
/// pipeline reach it without DI plumbing.
/// </summary>
public sealed class CircuitBreakerService
{
    public const int FailureThreshold = 5;
    public static readonly TimeSpan OpenDuration = TimeSpan.FromSeconds(60);

    private readonly ConcurrentDictionary<string, HostCircuit> _hosts = new(StringComparer.Ordinal);
    private readonly Func<DateTimeOffset> _clock;

    public CircuitBreakerService() : this(() => DateTimeOffset.UtcNow) { }

    // Test hook: simulated clock.
    internal CircuitBreakerService(Func<DateTimeOffset> clock) => _clock = clock;

    /// <summary>May a request to <paramref name="host"/> proceed right now?</summary>
    /// <exception cref="CircuitOpenException">Circuit open — includes when to retry.</exception>
    public void Acquire(string host)
    {
        var c = _hosts.GetOrAdd(host, _ => new HostCircuit());
        lock (c.Gate)
        {
            switch (c.State)
            {
                case CircuitState.Closed:
                    return;
                case CircuitState.Open:
                    var remaining = c.OpenedAt + OpenDuration - _clock();
                    if (remaining > TimeSpan.Zero)
                        throw new CircuitOpenException(host, remaining);
                    c.State = CircuitState.HalfOpen;
                    c.HalfOpenInFlight = 1;
                    return;
                case CircuitState.HalfOpen:
                    // Single probe at a time; concurrent callers fail fast.
                    if (c.HalfOpenInFlight > 0)
                        throw new CircuitOpenException(host, TimeSpan.FromSeconds(1));
                    c.HalfOpenInFlight = 1;
                    return;
            }
        }
    }

    /// <summary>2xx/3xx/4xx response — the host answered, count it healthy.</summary>
    public void ReportSuccess(string host)
    {
        var c = _hosts.GetOrAdd(host, _ => new HostCircuit());
        lock (c.Gate)
        {
            c.State = CircuitState.Closed;
            c.ConsecutiveFailures = 0;
            c.HalfOpenInFlight = 0;
        }
    }

    /// <summary>5xx/timeout/DNS/connect failure — the host may be down.</summary>
    public void ReportFault(string host)
    {
        var c = _hosts.GetOrAdd(host, _ => new HostCircuit());
        lock (c.Gate)
        {
            c.HalfOpenInFlight = 0;
            c.ConsecutiveFailures++;
            if (c.ConsecutiveFailures >= FailureThreshold && c.State != CircuitState.Open)
            {
                c.State = CircuitState.Open;
                c.OpenedAt = _clock();
                Metrics.Increment("circuit.opened", ("host", host));
            }
            else if (c.State == CircuitState.HalfOpen)
            {
                // Probe failed → reopen immediately.
                c.State = CircuitState.Open;
                c.OpenedAt = _clock();
            }
        }
    }

    /// <summary>Per-host states for diagnostics — "closed" hosts omitted to keep it short.</summary>
    public IReadOnlyDictionary<string, string> Snapshot()
    {
        var snap = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (host, c) in _hosts)
            lock (c.Gate)
            {
                if (c.State != CircuitState.Closed || c.ConsecutiveFailures > 0)
                    snap[host] = $"{c.State.ToString().ToLowerInvariant()} (failures: {c.ConsecutiveFailures})";
            }
        return snap;
    }

    private sealed class HostCircuit
    {
        public readonly object Gate = new();
        public CircuitState State = CircuitState.Closed;
        public int ConsecutiveFailures;
        public int HalfOpenInFlight;
        public DateTimeOffset OpenedAt;
    }
}
