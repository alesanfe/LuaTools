using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using LuaTools.Domain;
using LuaTools.Infrastructure.FileSystem;

namespace LuaTools.Infrastructure.Caching;

/// <summary>
/// Caches Steam cover images on disk so each is downloaded once, then loaded locally/offline.
/// Dedups concurrent downloads and remembers appids with no cover (so they stop retrying).
/// </summary>
public sealed class CoverCache : IDisposable
{
    public void Dispose() => _http.Dispose();

    private static readonly string CoversDir =
        Path.Combine(Platform.AppData.Dir, "covers");

    // Reject only truncated/empty bodies. We don't gate on a size threshold: some legit covers are
    // tiny (e.g. Undertale 391540's header.jpg is ~5 KB. Mostly black, highly compressible), and a
    // size gate wrongly rejected them. Validity is decided by JPEG magic bytes instead (see IsJpeg).
    private const int MinValidBytes = 512;

    // Steam's grey "Header Capsule" placeholder. The predictable CDN URL
    // (cdn.../steam/apps/<id>/header.jpg) serves this static image for apps that have no CDN header yet
    // (typically newer releases, e.g. Silent Hill f 2947440). It's a *valid* JPEG, so the magic-byte
    // check passes and it would otherwise be cached as the cover. We fingerprint it exactly (byte length
    // + SHA-256) and reject it so the caller falls back to the appdetails header_image (the real art).
    private const int PlaceholderLength = 9816;
    private const string PlaceholderSha256 =
        "732ec27f2af650fe079f1c83b0bb0c712a322dc175f383504176724675ad2700";

    /// <summary>True if these bytes are Steam's "Header Capsule" placeholder (not a real cover).</summary>
    private static bool IsHeaderCapsulePlaceholder(byte[] b)
    {
        if (b.Length != PlaceholderLength) return false;
        var hash = Convert.ToHexString(SHA256.HashData(b));
        return hash.Equals(PlaceholderSha256, StringComparison.OrdinalIgnoreCase);
    }

    private readonly HttpClient _http = AppHttp.Create(TimeSpan.FromSeconds(20));
    private readonly InFlightGuard<long, string?> _inFlight = new();  // TEST-003: single-flight
    private readonly AtomicFileWriter _writer = new();
    private readonly ConcurrentDictionary<long, byte> _noCover = new(); // appids with no usable cover (this session)
    private readonly IFileSystem _fs;

    /// <summary>Optional third-party art resolver (SteamGridDB) — consulted only after the primary
    /// url failed, and only when the user configured a key: with none set it never touches the
    /// network. Wired at DI so every call site gains the fallback for free.</summary>
    private readonly Func<long, CancellationToken, Task<string?>>? _fallbackUrlResolver;

    public CoverCache(IFileSystem? fs = null,
        Func<long, CancellationToken, Task<string?>>? fallbackUrlResolver = null)
    {
        _fs = fs ?? PhysicalFileSystem.Instance;
        _fallbackUrlResolver = fallbackUrlResolver;
    }

    private static string PathFor(long appid) => Path.Combine(CoversDir, $"{appid}.jpg");

    /// <summary>True if the bytes start with the JPEG magic number (FF D8 FF).</summary>
    private static bool IsJpeg(byte[] b) => b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF;

    /// <summary>Local cover path if already cached, else null. A cover cached as the grey "Header
    /// Capsule" placeholder by an older build is purged here so it re-resolves to the real art (cheap:
    /// only files whose length exactly matches the placeholder get hashed).</summary>
    public static string? GetLocalPath(long appid, IFileSystem? fs = null)
    {
        fs ??= PhysicalFileSystem.Instance;
        string p = PathFor(appid);
        if (!fs.FileExists(p)) return null;

        try
        {
            if (fs.GetFileLength(p) == PlaceholderLength &&
                IsHeaderCapsulePlaceholder(fs.ReadAllBytes(p)))
            {
                fs.DeleteFile(p);
                return null; // stale placeholder removed → caller re-resolves via header_image
            }
        }
        catch { /* if we can't check/delete, just use what's there */ }

        return p;
    }

    /// <summary>True if we already determined this appid has no usable cover (don't keep retrying).</summary>
    public bool IsKnownMissing(long appid) => _noCover.ContainsKey(appid);

    /// <summary>Remember that an appid has no cover from any source, so we stop attempting it.</summary>
    public void MarkMissing(long appid) => _noCover[appid] = 0;

    /// <summary>MAN-001: drop this appid's cached file + no-cover memory so the next resolve
    /// re-fetches from Steam (manual cover refresh).</summary>
    public void Invalidate(long appid)
    {
        _noCover.TryRemove(appid, out _);
        try { _fs.DeleteFile(PathFor(appid)); } catch { /* missing or locked: resolve retries anyway */ }
    }

    /// <summary>MAN-001: use a user-chosen image file as this appid's cached cover (manual cover).</summary>
    public void SetCustom(long appid, string sourcePath)
    {
        _noCover.TryRemove(appid, out _);
        _fs.CreateDirectory(CoversDir);
        _fs.CopyFile(sourcePath, PathFor(appid), overwrite: true);
    }

    /// <summary>
    /// Return the cached cover path, downloading from <paramref name="remoteUrl"/> first if needed.
    /// Rejects too-small responses (placeholder / error pages). Concurrent calls share one download —
    /// and the producer is NOT bound to the first consumer's token (TEST-003): one caller cancelling
    /// can't kill the shared fetch for the rest; each consumer cancels only their own wait.
    /// </summary>
    public Task<string?> EnsureAsync(long appid, string remoteUrl, CancellationToken ct = default)
    {
        string path = PathFor(appid);
        if (_fs.FileExists(path)) return Task.FromResult<string?>(path);
        if (string.IsNullOrWhiteSpace(remoteUrl)) return Task.FromResult<string?>(null);

        return _inFlight.RunAsync(appid,
            token => DownloadAsync(appid, path, remoteUrl, token), ct);
    }

    private async Task<string?> DownloadAsync(long appid, string path, string remoteUrl, CancellationToken ct)
    {
        // Primary url first. A 404 throws inside TryUrlAsync (caught there); a real cover is a JPEG,
        // and error/HTML bodies that slip through with a 200 fail the magic-byte check. Steam's grey
        // "Header Capsule" placeholder is fingerprinted out so the caller falls back to real art.
        if (await TryUrlAsync(remoteUrl, path, ct).ConfigureAwait(false))
            return path;

        // Primary exhausted — offer the keyed third-party resolver a shot (SGDB). The resolver
        // cheap-exits when the user configured no key, so this stays zero-cost for non-users.
        if (_fallbackUrlResolver is not null)
        {
            try
            {
                if (await _fallbackUrlResolver(appid, ct).ConfigureAwait(false) is { } altUrl
                    && await TryUrlAsync(altUrl, path, ct).ConfigureAwait(false))
                    return path;
            }
            catch { /* fallback is best-effort — treat as "no cover" */ }
        }
        return null;
    }

    /// <summary>Fetch + validate + write — every gate (size, JPEG magic, placeholder fingerprint,
    /// atomic write). True on success; any failure just answers false, never throws.</summary>
    private async Task<bool> TryUrlAsync(string url, string path, CancellationToken ct)
    {
        try
        {
            byte[] bytes = await _http.GetByteArrayAsync(url, ct).ConfigureAwait(false);
            if (bytes.Length < MinValidBytes || !IsJpeg(bytes)) return false;
            if (IsHeaderCapsulePlaceholder(bytes)) return false;
            // Atomic write (REL-004): a cancelled or crashed write can never leave a torn jpeg that
            // File.Exists would then trust as a valid cached cover.
            await _writer.WriteBytesAsync(path, bytes, ct).ConfigureAwait(false);
            return true;
        }
        catch { return false; }
    }

    // ── CACHE-001 admin surface ────────────────────────────────────
    public static CacheStats GetAdminStats(IFileSystem? fs = null)
    {
        fs ??= PhysicalFileSystem.Instance;
        try
        {
            if (!fs.DirectoryExists(CoversDir)) return new(0, 0, null);
            var files = fs.EnumerateFiles(CoversDir, "*.jpg").ToList();
            return new(files.Count, files.Sum(f => fs.GetFileLength(f)), null);
        }
        catch { return new(0, 0, null); }
    }

    /// <summary>Drop all cached covers + the session's no-cover memory (in-flight downloads keep
    /// whatever they finish with — a Clear can't un-write bytes in transit).</summary>
    public void ClearAll()
    {
        _noCover.Clear();
        try
        {
            if (_fs.DirectoryExists(CoversDir))
                foreach (string f in _fs.EnumerateFiles(CoversDir, "*.jpg"))
                    try { _fs.DeleteFile(f); } catch { /* a locked file is skipped — wipe continues */ }
        }
        catch { /* cache wipe is best-effort */ }
    }
}
