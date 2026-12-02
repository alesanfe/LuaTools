using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using LuaTools.Application.Abstractions;

namespace LuaTools.Infrastructure.Network;

// ── CACHE-003: negative caching ─────────────────────────────────────────────
// A definitive "this URL does not exist" (404) shouldn't be re-probed on every
// call, and a 429 must respect Retry-After. Transient errors (5xx, network) are
// NEVER cached as absences — the circuit breaker owns those.

/// <summary>
/// Per-key "known-bad until" store. Thread-safe; persisted to <c>DataDir\negcache.json</c> when a
/// paths service is supplied so a restart honors in-flight Retry-After windows instead of hammering
/// the rate-limited host again. Only future expiry times are written — an entry dead at load is
/// dropped rather than resurrected.
/// </summary>
public sealed class NegativeCacheService
{
    /// <summary>Policy TTL for a definitive 404.</summary>
    public static readonly TimeSpan NotFoundTtl = TimeSpan.FromMinutes(10);
    /// <summary>Upper bound for a 429 Retry-After we honor (a hostile header can't bench us for days).</summary>
    public static readonly TimeSpan MaxRetryAfter = TimeSpan.FromMinutes(30);

    private readonly ConcurrentDictionary<string, DateTimeOffset> _until = new(StringComparer.Ordinal);
    private readonly Func<DateTimeOffset> _clock;
    private readonly IFileSystem _fs;
    private readonly string? _path;
    private readonly object _ioLock = new();
    private bool _loaded;

    public NegativeCacheService(IPlatformPaths? paths = null, IFileSystem? fs = null)
        : this(() => DateTimeOffset.UtcNow, fs,
              paths is null ? null : Path.Combine(paths.DataDir, "negcache.json"))
    { }

    internal NegativeCacheService(Func<DateTimeOffset> clock) : this(clock, null, null) { }

    /// <summary>Test seam: fixed clock plus an optional persist path (null → memory only).</summary>
    internal NegativeCacheService(Func<DateTimeOffset> clock, IFileSystem? fs, string? persistPath)
    {
        _clock = clock;
        _fs = fs ?? FileSystem.PhysicalFileSystem.Instance;
        _path = persistPath;
    }

    /// <summary>True while <paramref name="key"/> is in its negative TTL.</summary>
    public bool IsNegated(string key)
    {
        EnsureLoaded();
        if (!_until.TryGetValue(key, out var t)) return false;
        if (t > _clock()) { Metrics.Increment("negcache.hit"); return true; }
        _until.TryRemove(key, out _); // expired — let it be re-probed
        return false;
    }

    /// <summary>Record a definitive not-found for <paramref name="key"/>.</summary>
    public void RecordNotFound(string key)
    {
        EnsureLoaded();
        _until[key] = _clock() + NotFoundTtl;
        Persist();
    }

    /// <summary>Record a rate-limit response, honoring the server's Retry-After (clamped).</summary>
    public void RecordRateLimited(string key, TimeSpan? retryAfter)
    {
        EnsureLoaded();
        var ttl = retryAfter is { } r && r > TimeSpan.Zero
            ? TimeSpan.FromMilliseconds(Math.Min(r.TotalMilliseconds, MaxRetryAfter.TotalMilliseconds))
            : NotFoundTtl;
        _until[key] = _clock() + ttl;
        Persist();
    }

    /// <summary>
    /// Map a response to the negative-cache policy. Returns true when the status is a
    /// cacheable absence (and records it); 5xx/network failures return false so they are
    /// never remembered as absences.
    /// </summary>
    public bool RecordIfAbsence(string key, HttpResponseMessage response)
    {
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            RecordNotFound(key);
            Metrics.Increment("negcache.store", ("kind", "404"));
            return true;
        }
        if ((int)response.StatusCode == 429)
        {
            RecordRateLimited(key, response.Headers.RetryAfter?.Delta);
            Metrics.Increment("negcache.store", ("kind", "429"));
            return true;
        }
        return false;
    }

    /// <summary>Manual invalidation (a republished item, a user refresh).</summary>
    public void Invalidate(string key)
    {
        EnsureLoaded();
        if (_until.TryRemove(key, out _)) Persist();
    }

    /// <summary>Remaining negative TTL, or null when the key may be probed.</summary>
    public TimeSpan? Remaining(string key)
    {
        EnsureLoaded();
        return _until.TryGetValue(key, out var t) && t > _clock() ? t - _clock() : null;
    }

    /// <summary>Live entries, for diagnostics.</summary>
    public int Count
    {
        get
        {
            EnsureLoaded();
            return _until.Count(kv => kv.Value > _clock());
        }
    }

    /// <summary>Drop every negated key (CACHE-001 admin surface).</summary>
    public void ClearAll()
    {
        EnsureLoaded();
        _until.Clear();
        Persist();
    }

    /// <summary>Lazy-load the persisted file once; entries already expired are dropped at load.</summary>
    private void EnsureLoaded()
    {
        lock (_ioLock)
        {
            if (_loaded) return;
            _loaded = true;
            if (_path is null || !_fs.FileExists(_path)) return;
            try
            {
                var stored = JsonSerializer.Deserialize<Dictionary<string, string>>(_fs.ReadAllText(_path));
                if (stored is null) return;
                var now = _clock();
                foreach (var (k, v) in stored)
                    if (DateTimeOffset.TryParse(v, CultureInfo.InvariantCulture,
                            System.Globalization.DateTimeStyles.RoundtripKind, out var t) && t > now)
                        _until[k] = t;
            }
            catch { /* corrupt file → empty cache rather than a failed lookup */ }
        }
    }

    /// <summary>Write-through on each mutation. Small file, rare writes (only on 404/429).</summary>
    private void Persist()
    {
        if (_path is null) return;
        lock (_ioLock)
        {
            try
            {
                _fs.WriteAllText(_path, JsonSerializer.Serialize(
                    _until.ToDictionary(kv => kv.Key,
                        kv => kv.Value.ToString("O", CultureInfo.InvariantCulture),
                        StringComparer.Ordinal)));
            }
            catch { /* persistence is best-effort — the in-memory cache still works */ }
        }
    }
}
