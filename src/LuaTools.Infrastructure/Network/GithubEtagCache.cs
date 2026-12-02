using System.IO;
using System.Text.Json;
using LuaTools.Application.Abstractions;

namespace LuaTools.Infrastructure.Network;

/// <summary>
/// Persistent ETag store for GitHub API GETs. A conditional request that comes back 304 Not
/// Modified does not consume the REST rate budget — so remembering (etag, body) per url turns
/// every repeated "releases/latest" style call into a free one, across restarts too.
/// </summary>
/// <remarks>
/// Lives under <c>DataDir\github-etag.json</c>. The payloads stored are release JSONs — small,
/// public, and non-secret. Loaded lazily on first use; written through on each store.
/// </remarks>
public sealed class GithubEtagCache
{
    private sealed record Entry(string? Etag, string Body, DateTimeOffset FetchedAt);

    // Entries older than this are dropped on load: a release JSON that stale would have its
    // conditional request answered 200 anyway, so keeping it only grows the file.
    private static readonly TimeSpan MaxAge = TimeSpan.FromDays(30);

    private readonly IFileSystem _fs;
    private readonly string? _path;
    private readonly object _gate = new();

    private Dictionary<string, Entry>? _entries;

    public GithubEtagCache(IPlatformPaths? paths = null, IFileSystem? fs = null)
    {
        _fs = fs ?? Infrastructure.FileSystem.PhysicalFileSystem.Instance;
        if (paths is not null)
            _path = Path.Combine(paths.DataDir, "github-etag.json");
    }

    /// <summary>Test seam: persist to a caller-chosen file (null → memory only).</summary>
    internal GithubEtagCache(string? path, IFileSystem? fs = null)
    {
        _fs = fs ?? Infrastructure.FileSystem.PhysicalFileSystem.Instance;
        _path = path;
    }

    /// <summary>The stored (etag, body) for <paramref name="url"/>, or null when absent/expired.</summary>
    public (string? Etag, string Body)? TryGet(string url)
    {
        lock (_gate)
        {
            EnsureLoaded();
            if (_entries!.TryGetValue(url, out var e) && DateTimeOffset.UtcNow - e.FetchedAt < MaxAge)
                return (e.Etag, e.Body);
            return null;
        }
    }

    /// <summary>Remember the validator + body a 200 response carried for <paramref name="url"/>.</summary>
    public void Put(string url, string? etag, string body)
    {
        lock (_gate)
        {
            EnsureLoaded();
            _entries![url] = new Entry(etag, body, DateTimeOffset.UtcNow);
            Save();
        }
    }

    /// <summary>Drop one url's entry (e.g. the caller detected the data changed out of band).</summary>
    public void Invalidate(string url)
    {
        lock (_gate)
        {
            EnsureLoaded();
            if (_entries!.Remove(url)) Save();
        }
    }

    private void EnsureLoaded()
    {
        if (_entries is not null) return;
        _entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
        if (_path is null || !_fs.FileExists(_path)) return;
        try
        {
            var stored = JsonSerializer.Deserialize<Dictionary<string, StoredEntry>>(_fs.ReadAllText(_path));
            if (stored is null) return;
            foreach (var (k, v) in stored)
            {
                if (DateTimeOffset.TryParse(v.FetchedAt, System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.RoundtripKind, out var at)
                    && DateTimeOffset.UtcNow - at < MaxAge)
                    _entries[k] = new Entry(v.Etag, v.Body ?? "", at);
            }
        }
        catch { /* corrupt file → start empty rather than fail GitHub access */ }
    }

    private void Save()
    {
        if (_path is null) return;
        try
        {
            var stored = _entries!.ToDictionary(kv => kv.Key,
                kv => new StoredEntry { Etag = kv.Value.Etag, Body = kv.Value.Body, FetchedAt = kv.Value.FetchedAt.ToString("O") },
                StringComparer.Ordinal);
            _fs.WriteAllText(_path, JsonSerializer.Serialize(stored));
        }
        catch { /* persistence is best-effort — the in-memory cache still works */ }
    }

    // JSON DTO — the record above has a computed-friendly shape the serializer reads back cleanly.
    private sealed class StoredEntry
    {
        public string? Etag { get; set; }
        public string? Body { get; set; }
        public string? FetchedAt { get; set; }
    }
}
