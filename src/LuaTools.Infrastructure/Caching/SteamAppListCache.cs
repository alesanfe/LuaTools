using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using LuaTools.Infrastructure.Configuration;

namespace LuaTools.Infrastructure.Caching;

/// <summary>
/// Bulk appid → name lookup. Primary source is the Morrenus app list (a single static JSON,
/// ~341k entries incl. delisted apps, no rate limit); falls back to Steam's GetAppList.
/// Cached to disk and refreshed periodically. Used for game names; covers come from elsewhere.
/// </summary>
public sealed class SteamAppListCache : IDisposable
{
    public void Dispose() => _http.Dispose();

    private readonly IClock _clock;
    private readonly IFileSystem _fs;

    public SteamAppListCache(IClock? clock = null, IFileSystem? fs = null)
    {
        _clock = clock ?? SystemClock.Instance;
        _fs = fs ?? PhysicalFileSystem.Instance;
    }

    private const string MorrenusUrl = AppConfig.MorrenusAppListUrl;
    private const string SteamUrl = AppConfig.SteamAppListUrl;

    private static readonly string CacheFile =
        Path.Combine(Platform.AppData.Dir, "steam-applist.json");
    private static readonly TimeSpan MaxAge = TimeSpan.FromDays(14);

    private readonly HttpClient _http = AppHttp.Create(TimeSpan.FromSeconds(60));
    private readonly ConcurrentDictionary<long, string> _names = new();
    private Task? _loadTask;

    public string? GetName(long appid) => _names.TryGetValue(appid, out var n) ? n : null;

    /// <summary>Ensure the name list is loaded (from disk, or downloaded once). Safe to call repeatedly.</summary>
    public Task EnsureLoadedAsync() => _loadTask ??= LoadAsync();

    private async Task LoadAsync()
    {
        // Fresh disk cache → use it.
        try
        {
            if (_fs.FileExists(CacheFile) && _clock.UtcNow.UtcDateTime - _fs.GetLastWriteTimeUtc(CacheFile) < MaxAge)
            {
                var map = JsonSerializer.Deserialize<Dictionary<long, string>>(await _fs.ReadAllTextAsync(CacheFile).ConfigureAwait(false));
                if (map is { Count: > 0 })
                {
                    foreach (var (k, v) in map) _names[k] = v;
                    return;
                }
            }
        }
        catch { /* fall through to download */ }

        // Download fresh: Morrenus first (reliable, includes delisted), then Steam as a fallback.
        if (await TryDownloadAsync(MorrenusUrl, flatArray: true).ConfigureAwait(false)
            || await TryDownloadAsync(SteamUrl, flatArray: false).ConfigureAwait(false))
        {
            await SaveAsync().ConfigureAwait(false);
            return;
        }

        // Both sources failed: fall back to a stale cache if we have one.
        try
        {
            if (_names.IsEmpty && _fs.FileExists(CacheFile))
            {
                var map = JsonSerializer.Deserialize<Dictionary<long, string>>(await _fs.ReadAllTextAsync(CacheFile).ConfigureAwait(false));
                if (map is not null) foreach (var (k, v) in map) _names[k] = v;
            }
        }
        catch { /* give up. Names fall back to lua-parsed / appid */ }
    }

    /// <summary>Download one source. Morrenus is a flat [{appid,name}]; Steam nests under applist.apps.</summary>
    private async Task<bool> TryDownloadAsync(string url, bool flatArray)
    {
        try
        {
            using var stream = await _http.GetStreamAsync(url).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream).ConfigureAwait(false);
            var apps = flatArray
                ? doc.RootElement
                : doc.RootElement.GetProperty("applist").GetProperty("apps");

#pragma warning disable IDISP004 // JsonElement enumerators are value-type no-op disposables; the parent JsonDocument is disposed
            foreach (var app in apps.EnumerateArray())
#pragma warning restore IDISP004
            {
                long id = app.GetProperty("appid").GetInt64();
                string? name = app.GetProperty("name").GetString();
                if (!string.IsNullOrWhiteSpace(name)) _names[id] = name;
            }
            return !_names.IsEmpty;
        }
        catch
        {
            return false;
        }
    }

    private async Task SaveAsync()
    {
        try
        {
            _fs.CreateDirectory(Path.GetDirectoryName(CacheFile)!);
            await _fs.WriteAllTextAsync(CacheFile, JsonSerializer.Serialize(_names)).ConfigureAwait(false);
        }
        catch { /* best effort */ }
    }
}
