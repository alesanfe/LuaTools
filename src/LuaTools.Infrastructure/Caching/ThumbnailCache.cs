using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using LuaTools.Domain;
using LuaTools.Infrastructure.FileSystem;

namespace LuaTools.Infrastructure.Caching;

/// <summary>
/// PERF-002: generic remote-image → local-file cache for remote thumbnails (covers, provider images).
/// Unlike <see cref="CoverCache"/> (appid-keyed, JPEG-only, Steam-capsule semantics), this one is
/// keyed by SHA-256(url) so any provider CDN works, and accepts jpeg/png/gif/webp — the formats
/// remote thumbs actually come in.
/// <para>SEC-002 notes: absolute http(s) URLs only; a 128 B–8 MB size window rejects error pages
/// and absurd payloads; magic bytes decide validity, never the extension or content-type header;
/// writes are atomic so a torn file never reads as a cached thumb.</para>
/// </summary>
public sealed class ThumbnailCache : IDisposable
{
    public void Dispose() => _http.Dispose();

    private static readonly string ThumbsDir =
        Path.Combine(Platform.AppData.Dir, "modthumbs");

    private const int MinValidBytes = 128;
    private const int MaxValidBytes = 8 * 1024 * 1024;

    private readonly HttpClient _http = AppHttp.Create(TimeSpan.FromSeconds(15));
    private readonly InFlightGuard<string, string?> _inFlight = new();
    private readonly AtomicFileWriter _writer = new();
    private readonly ConcurrentDictionary<string, byte> _dead = new(StringComparer.Ordinal); // bad/dead URLs this session
    private readonly IFileSystem _fs;

    public ThumbnailCache(IFileSystem? fs = null) => _fs = fs ?? PhysicalFileSystem.Instance;

    private static string PathFor(string url)
    {
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url)));
        return Path.Combine(ThumbsDir, hash[..16].ToLowerInvariant() + ".img");
    }

    /// <summary>WIC decoders identify by magic bytes, so one ".img" file serves every format.</summary>
    private static bool IsImage(byte[] b) =>
        b.Length >= 4 && (
            (b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF)                                   // jpeg
            || (b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47)                 // png
            || (b[0] == 0x47 && b[1] == 0x49 && b[2] == 0x46 && b[3] == 0x38)                 // gif
            || (b.Length >= 12 && b[0] == 0x52 && b[1] == 0x49 && b[2] == 0x46 && b[3] == 0x46 // RIFF
                && b[8] == 0x57 && b[9] == 0x45 && b[10] == 0x42 && b[11] == 0x50));          //  ....WEBP

    /// <summary>Local file path if already cached, else null.</summary>
    public static string? GetLocalPath(string url, IFileSystem? fs = null) =>
        (fs ?? PhysicalFileSystem.Instance).FileExists(PathFor(url)) ? PathFor(url) : null;

    /// <summary>Return the cached thumb, downloading it first if needed. Concurrent callers share
    /// one fetch (single-flight); a dead URL is remembered for the session so we stop hammering it.
    /// Never throws — a null result just means "show the placeholder".</summary>
    public Task<string?> EnsureAsync(string url, CancellationToken ct = default)
    {
        string path = PathFor(url);
        if (_fs.FileExists(path)) return Task.FromResult<string?>(path);
        if (_dead.ContainsKey(url)
            || !Uri.TryCreate(url, UriKind.Absolute, out var u)
            || (!string.Equals(u.Scheme, Uri.UriSchemeHttp) && !string.Equals(u.Scheme, Uri.UriSchemeHttps)))
            return Task.FromResult<string?>(null);
        return _inFlight.RunAsync(url, token => DownloadAsync(url, path, token), ct);
    }

    private async Task<string?> DownloadAsync(string url, string path, CancellationToken ct)
    {
        try
        {
            byte[] bytes = await _http.GetByteArrayAsync(url, ct).ConfigureAwait(false);
            if (bytes.Length < MinValidBytes || bytes.Length > MaxValidBytes || !IsImage(bytes))
            {
                _dead[url] = 0;
                return null;
            }
            await _writer.WriteBytesAsync(path, bytes, ct).ConfigureAwait(false);
            return path;
        }
        catch
        {
            _dead[url] = 0; // 404 / offline / write error — placeholder this session
            return null;
        }
    }

    // ── CACHE-001 admin surface ────────────────────────────────────
    public static CacheStats GetAdminStats(IFileSystem? fs = null)
    {
        fs ??= PhysicalFileSystem.Instance;
        try
        {
            if (!fs.DirectoryExists(ThumbsDir)) return new(0, 0, null);
            var files = fs.EnumerateFiles(ThumbsDir, "*.img").ToList();
            return new(files.Count, files.Sum(f => fs.GetFileLength(f)), null);
        }
        catch { return new(0, 0, null); }
    }

    public void ClearAll()
    {
        _dead.Clear();
        try
        {
            if (_fs.DirectoryExists(ThumbsDir))
                foreach (string f in _fs.EnumerateFiles(ThumbsDir, "*.img"))
                    try { _fs.DeleteFile(f); } catch { /* a locked file is skipped — wipe continues */ }
        }
        catch { /* cache wipe is best-effort */ }
    }
}
