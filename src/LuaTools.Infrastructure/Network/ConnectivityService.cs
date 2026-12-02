using System.Net.Http;

namespace LuaTools.Infrastructure.Network;

// ── RES-004: degraded mode / connectivity awareness ─────────────────────────
// Tri-state reachability so the UI can say plainly "offline" vs "the lua.tools
// backend is down" vs "fine" instead of showing raw network exceptions.
// Local features (LuaVault, history, integrity snapshots, diagnostics) keep
// working regardless — the service never gates them.

public sealed class ConnectivityService : IDisposable
{
    /// <summary>Primary backend endpoint.</summary>
    public static readonly string BackendProbeUrl = AppConfig.ApiBaseUrl;
    /// <summary>Neutral third-party probe — distinguishes "backend down" from "no network".</summary>
    public static readonly string NeutralProbeUrl =
        new Uri(AppConfig.SteamStoreSearchUrl).GetLeftPart(UriPartial.Authority);
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(60);

    private readonly Func<string, CancellationToken, Task<ProbeResult>> _probe;
    private readonly Timer _timer;
    private readonly IClock _clock;
    private int _checkInFlight;

    public event EventHandler? StatusChanged;
    public ConnectivityStatus Status { get; private set; } = ConnectivityStatus.Online; // optimistic until first check
    public DateTimeOffset? LastCheckedUtc { get; private set; }

    public ConnectivityService() : this(DefaultProbeAsync)
    {
    }

    // Test hook: fake probes, no timer.
    internal ConnectivityService(Func<string, CancellationToken, Task<ProbeResult>> probe, bool noTimer = false,
                                 IClock? clock = null)
    {
        _probe = probe;
        _clock = clock ?? SystemClock.Instance;
        if (!noTimer)
            _timer = new Timer(__ => _ = CheckNowAsync(), null, Interval, Interval);
        else
            _timer = null!;
    }

    /// <summary>First check — call once after the host starts (non-blocking).</summary>
    public void Start() => _ = CheckNowAsync();

    /// <summary>Immediate re-check. Coalesced so a hammering caller can't stack probes.</summary>
    public async Task CheckNowAsync(CancellationToken ct = default)
    {
        if (Interlocked.Exchange(ref _checkInFlight, 1) == 1) return;
        try
        {
            var backend = await _probe(BackendProbeUrl, ct).ConfigureAwait(false);
            ConnectivityStatus next;
            if (backend == ProbeResult.Reachable)
                next = ConnectivityStatus.Online;
            else if (backend is ProbeResult.ServerFault or ProbeResult.CircuitOpen)
                // The host answered or the breaker tripped on real faults: the network works,
                // the backend doesn't — no need for the neutral probe.
                next = ConnectivityStatus.BackendUnavailable;
            else
                next = await _probe(NeutralProbeUrl, ct).ConfigureAwait(false) == ProbeResult.Reachable
                    ? ConnectivityStatus.BackendUnavailable
                    : ConnectivityStatus.Offline;

            LastCheckedUtc = _clock.UtcNow;
            if (next != Status)
            {
                Status = next;
                Metrics.Increment("connectivity.changed", ("status", next.ToString()));
                StatusChanged?.Invoke(this, EventArgs.Empty);
            }
            Metrics.SetGauge("connectivity.offline", next == ConnectivityStatus.Offline ? 1 : 0);
        }
        finally { Interlocked.Exchange(ref _checkInFlight, 0); }
    }

    private static async Task<ProbeResult> DefaultProbeAsync(string url, CancellationToken ct)
    {
        try
        {
            using var http = AppHttp.CreateSecure(TimeSpan.FromSeconds(8));
            using var res = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
            // 2xx-4xx = healthy answer. A 5xx still proves the NETWORK works (the host
            // answered!) but signals backend trouble — classify it separately so status
            // becomes BackendUnavailable, not Online.
            return (int)res.StatusCode >= 500 ? ProbeResult.ServerFault : ProbeResult.Reachable;
        }
        catch (CircuitOpenException) { return ProbeResult.CircuitOpen; }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return ProbeResult.Unreachable; }
    }

    public void Dispose() => _timer?.Dispose();
}
