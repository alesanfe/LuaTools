using System.IO;
using System.Text.Json;
using LuaTools.Application.Abstractions;
using LuaTools.Domain;

namespace LuaTools.Infrastructure.Network;

/// <summary>
/// The denuvo catalog (<c>/api/denuvo/listings</c> + <c>/api/denuvo/fixes?appid=</c>) with a
/// persistent disk fallback: both endpoints are public but live on the lua.tools backend, so an
/// outage emptied the Fixes page entirely. Now the last successful responses are stored under
/// <c>DataDir\denuvo-cache.json</c> and served when the backend can't be reached — stale but
/// browsable beats an empty page.
/// </summary>
/// <remarks>
/// Live data always wins: a successful API call replaces the cached snapshot. There is no expiry —
/// the catalog changes on a timescale of days and a dead backend means "anything at all" is the
/// better answer, however old. Deserialization failures fall through to null the same way an
/// empty cache does.
/// </remarks>
public sealed class DenuvoCatalogService
{
    private readonly Func<CancellationToken, Task<DenuvoListingsResponse?>> _listings;
    private readonly Func<string, CancellationToken, Task<DenuvoFixesResponse?>> _fixes;
    private readonly Func<CancellationToken, Task<string?>>? _ryuuFixes;
    private readonly IFileSystem _fs;
    private readonly string? _path;
    private readonly object _gate = new();

    private Stored? _cache;

    public DenuvoCatalogService(LuaToolsApiClient api, IPlatformPaths? paths = null, IFileSystem? fs = null,
        Func<CancellationToken, Task<string?>>? ryuuFixes = null)
        : this(api.GetDenuvoListingsAsync, api.GetDenuvoFixesAsync,
            paths is null ? null : Path.Combine(paths.DataDir, "denuvo-cache.json"), fs, ryuuFixes)
    { }

    /// <summary>Test seam: fetch delegates + a caller-chosen file (null → memory only).</summary>
    internal DenuvoCatalogService(
        Func<CancellationToken, Task<DenuvoListingsResponse?>> listings,
        Func<string, CancellationToken, Task<DenuvoFixesResponse?>> fixes,
        string? path, IFileSystem? fs = null,
        Func<CancellationToken, Task<string?>>? ryuuFixes = null)
    {
        _listings = listings;
        _fixes = fixes;
        _ryuuFixes = ryuuFixes;
        _fs = fs ?? FileSystem.PhysicalFileSystem.Instance;
        _path = path;
    }

    /// <summary>Upper bound for one catalog fetch. These are small JSON documents, so a slower
    /// answer means the host is unreachable — the last-good disk snapshot beats a page held
    /// hostage by a dead provider (the clients' download-grade 5-minute timeout used to do that).</summary>
    private static readonly TimeSpan FetchTimeout = TimeSpan.FromSeconds(15);

    /// <summary>Every game with at least one fix, plus tags. API first; the last good snapshot on
    /// any failure. Null only when nothing has ever been fetched.</summary>
    public async Task<DenuvoListingsResponse?> GetListingsAsync(CancellationToken ct = default)
    {
        var live = await FetchAsync(ct, _listings).ConfigureAwait(false);
        if (live is not null) { Update(c => c.ListingsJson = Serialize(live)); return live; }
        return Cached(c => c.ListingsJson, s => Deserialize<DenuvoListingsResponse>(s));
    }

    /// <summary>One game's fixes. API first; per-game snapshot on failure. Null = no fixes or
    /// nothing cached for this appid.</summary>
    public async Task<DenuvoFixesResponse?> GetFixesAsync(string appid, CancellationToken ct = default)
    {
        var live = await FetchAsync(ct, t => _fixes(appid, t)).ConfigureAwait(false);
        if (live is not null) { Update(c => c.FixesJson[appid] = Serialize(live)); return live; }
        return Cached(c => c.FixesJson.TryGetValue(appid, out var j) ? j : null,
            s => Deserialize<DenuvoFixesResponse>(s));
    }

    /// <summary>Ryuu's keyless fixes catalog — raw wire JSON cached exactly like the lua.tools
    /// responses: live fetch replaces the snapshot, an unreachable Ryuu serves the last good one.
    /// Null when no fetch delegate is wired and nothing was ever cached.</summary>
    public async Task<IReadOnlyList<RyuuFixGame>?> GetRyuuGamesAsync(CancellationToken ct = default)
    {
        var live = _ryuuFixes is null ? null : await FetchAsync(ct, _ryuuFixes).ConfigureAwait(false);
        if (live is not null) { Update(c => c.RyuuJson = live); return RyuuFixCatalog.Parse(live); }
        return Cached(c => c.RyuuJson, RyuuFixCatalog.Parse);
    }

    /// <summary>Run one catalog fetch under <see cref="FetchTimeout"/>. The timeout token is what
    /// reaches the HTTP layer; the caller's token still wins — a real cancellation rethrows,
    /// a timeout reads as "unreachable" and falls through to the disk snapshot.</summary>
    private static async Task<T?> FetchAsync<T>(CancellationToken ct, Func<CancellationToken, Task<T?>> call) where T : class
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(FetchTimeout);
        return await SafeCallAsync(() => call(timeout.Token), ct).ConfigureAwait(false);
    }

    private static async Task<T?> SafeCallAsync<T>(Func<Task<T?>> call, CancellationToken ct) where T : class
    {
        try { return await call().ConfigureAwait(false); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return null; }
    }

    private T? Cached<T>(Func<Stored, string?> pick, Func<string, T?> parse) where T : class
    {
        lock (_gate)
        {
            EnsureLoaded();
            return pick(_cache!) is { } json ? parse(json) : null;
        }
    }

    private void Update(Action<Stored> write)
    {
        lock (_gate)
        {
            EnsureLoaded();
            write(_cache!);
            Save();
        }
    }

    private void EnsureLoaded()
    {
        if (_cache is not null) return;
        _cache = new Stored();
        if (_path is null || !_fs.FileExists(_path)) return;
        try
        {
            _cache = JsonSerializer.Deserialize<Stored>(_fs.ReadAllText(_path)) ?? new Stored();
        }
        catch { /* corrupt file → empty; the next successful API call repopulates */ }
    }

    private void Save()
    {
        if (_path is null) return;
        try { _fs.WriteAllText(_path, JsonSerializer.Serialize(_cache)); }
        catch { /* persistence is best-effort */ }
    }

    private static string Serialize<T>(T value) => JsonSerializer.Serialize(value);

    private static T? Deserialize<T>(string json) where T : class
    {
        try { return JsonSerializer.Deserialize<T>(json); }
        catch { return null; }
    }

    // Snapshots stored as RAW response JSON strings: the cached copy is a byte-for-byte replay of
    // the wire, so a DTO shape change in a future build can't corrupt what an older build wrote.
    private sealed class Stored
    {
        public string? ListingsJson { get; set; }
        public Dictionary<string, string> FixesJson { get; set; } = new(StringComparer.Ordinal);
        public string? RyuuJson { get; set; }
    }
}
