using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using LuaTools.Application.Abstractions;
using LuaTools.Infrastructure.Network;

namespace LuaTools.Infrastructure.Sources;

/// <summary>
/// Local depot → owning-app index, built from the public lancache-pics dataset
/// (regix1/lancache-pics — ~300k depot mappings produced hourly via SteamKit2-PICS).
/// </summary>
/// <remarks>
/// <para>Pack-declared depot-manifest urls are per-app (<c>{appid}</c> is the branch name), but a
/// caller like <c>manifests fetch &lt;depot&gt; &lt;manifest&gt;</c> can't always name the game.
/// The dataset's <c>ownerId</c> is exactly "the app whose branch holds this depot's files", which
/// is what those urls need.</para>
///
/// <para>Footprint: the upstream file is a single ~62 MB JSON, fetched once, streamed into a
/// compact depot→app map (~4 MB at <c>DataDir\depot-app-index.json</c>), then discarded. Refreshed
/// when the stored copy is older than <see cref="RefreshInterval"/>; a failed refresh keeps the
/// stale map — a day-old mapping is still far better than none.</para>
/// </remarks>
public sealed class DepotAppIndex
{
    private const string MappingsUrl = AppConfig.DepotMappingsUrl;

    /// <summary>Depot→app ownership barely moves; the upstream rebuild is hourly but a fortnightly
    /// refresh tracks it comfortably. Only a caller that just missed forces a re-check.</summary>
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromDays(14);

    private readonly GithubProxy _gh;
    private readonly IFileSystem _fs;
    private readonly string? _path;
    private readonly object _gate = new();

    private Dictionary<long, long>? _index;
    private DateTimeOffset _fetchedAt;

    public DepotAppIndex(GithubProxy gh, IPlatformPaths? paths = null, IFileSystem? fs = null)
    {
        _gh = gh;
        _fs = fs ?? FileSystem.PhysicalFileSystem.Instance;
        _path = paths is null ? null : Path.Combine(paths.DataDir, "depot-app-index.json");
    }

    /// <summary>Test seam: persist to a caller-chosen file (null → memory only).</summary>
    internal DepotAppIndex(GithubProxy gh, string? path, IFileSystem? fs = null)
    {
        _gh = gh;
        _fs = fs ?? FileSystem.PhysicalFileSystem.Instance;
        _path = path;
    }

    /// <summary>The app that owns <paramref name="depotId"/>'s files, or null when unknown.</summary>
    public long? ResolveAppId(long depotId)
    {
        EnsureLoaded();
        return _index is not null && _index.TryGetValue(depotId, out var app) ? app : null;
    }

    /// <summary>
    /// Ensure the index is present and not older than <see cref="RefreshInterval"/>, refreshing from
    /// the release asset when needed. Returns true when a usable index exists afterward (fresh or
    /// stale); false when there is nothing and the fetch failed.
    /// </summary>
    public async Task<bool> EnsureFreshAsync(CancellationToken ct = default)
    {
        EnsureLoaded();
        if (_index is { Count: > 0 } && DateTimeOffset.UtcNow - _fetchedAt < RefreshInterval)
            return true;

        string temp = Path.Combine(Path.GetTempPath(), $"depot-app-index-{Guid.NewGuid():N}.json");
        try
        {
            await _gh.DownloadAsync(MappingsUrl, temp, null, ct).ConfigureAwait(false);
            var built = BuildIndex(await _fs.ReadAllTextAsync(temp, ct).ConfigureAwait(false));
            if (built.Count == 0) return _index is { Count: > 0 };
            lock (_gate)
            {
                _index = built;
                _fetchedAt = DateTimeOffset.UtcNow;
                Save();
            }
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return _index is { Count: > 0 }; } // stale beats absent
        finally { try { if (File.Exists(temp)) File.Delete(temp); } catch { /* temp cleanup best-effort */ } }
    }

    /// <summary>Stream the big upstream JSON into depot→ownerId only. The Dto shape binds just the
    /// fields used, so the 62 MB parse allocates the compact map, not the document.</summary>
    internal static Dictionary<long, long> BuildIndex(string json)
    {
        var root = JsonSerializer.Deserialize<RootDto>(json);
        var index = new Dictionary<long, long>();
        if (root?.Mappings is null) return index;
        foreach (var (depotStr, mapping) in root.Mappings)
        {
            if (long.TryParse(depotStr, System.Globalization.CultureInfo.InvariantCulture, out long depot)
                && mapping.OwnerId > 0)
                index.TryAdd(depot, mapping.OwnerId); // first wins — dataset lists the owner first
        }
        return index;
    }

    private void EnsureLoaded()
    {
        lock (_gate)
        {
            if (_index is not null) return;
            _index = new Dictionary<long, long>();
            if (_path is null || !_fs.FileExists(_path)) return;
            try
            {
                var stored = JsonSerializer.Deserialize<StoredIndex>(_fs.ReadAllText(_path));
                if (stored?.Map is null) return;
                foreach (var (k, v) in stored.Map)
                    if (long.TryParse(k, System.Globalization.CultureInfo.InvariantCulture, out long depot))
                        _index[depot] = v;
                if (DateTimeOffset.TryParse(stored.FetchedAt, System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.RoundtripKind, out var at))
                    _fetchedAt = at;
            }
            catch { /* corrupt file → empty; EnsureFreshAsync will rebuild */ }
        }
    }

    private void Save()
    {
        if (_path is null) return;
        try
        {
            _fs.WriteAllText(_path, JsonSerializer.Serialize(new StoredIndex
            {
                FetchedAt = _fetchedAt.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
                Map = _index!.ToDictionary(kv => kv.Key.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    kv => kv.Value, StringComparer.Ordinal),
            }));
        }
        catch { /* persistence is best-effort */ }
    }

    // ── upstream JSON shape (only what we bind) ──────────────────────
    private sealed class RootDto
    {
        [JsonPropertyName("depotMappings")] public Dictionary<string, MappingDto>? Mappings { get; set; }
    }

    private sealed class MappingDto
    {
        [JsonPropertyName("ownerId")] public long OwnerId { get; set; }
    }

    // ── on-disk shape: {"f":"fetchedAt","m":{"<depot>":<app>}} ───────
    private sealed class StoredIndex
    {
        [JsonPropertyName("f")] public string? FetchedAt { get; set; }
        [JsonPropertyName("m")] public Dictionary<string, long>? Map { get; set; }
    }
}
