using System.IO;
using System.Net.Http;
using System.Text.Json;
using LuaTools.Domain;

namespace LuaTools.Infrastructure.Network;

/// <summary>
/// Makes GitHub requests resilient in regions where github.com / api.github.com are blocked or throttled
/// (e.g. China). Every GitHub request (API JSON or a release-asset binary) is tried DIRECT first, and
/// on failure (network error or non-success) re-tried through each capability-matched mirror (see
/// <see cref="AppConfig.GithubApiMirrors"/> / <see cref="AppConfig.GithubDownloadMirrors"/>) by prefixing
/// the full GitHub URL: "<mirror>https://github.com/...". The first usable response wins.
///
/// USE THIS FOR ALL GITHUB REQUESTS. Don't call api.github.com / github.com directly. Route the URL
/// through <see cref="SendAsync"/> (API/metadata) or <see cref="DownloadAsync"/> (asset binaries) so the
/// mirror fallback applies everywhere automatically.
/// </summary>
// IDISP006: the HttpClient is an app-lifetime singleton — same as CoverCache, SteamAppInfoCache and
// SteamAppListCache, undisposed everywhere in this codebase; process exit is its teardown, and
// disposing per-consumer would break DI-shared usage. Behavior is identical either way.
#pragma warning disable IDISP006
public sealed class GithubProxy
{
    // 5-min timeout matches the old UnlockerService client (large asset downloads on slow mirrors).
    private readonly HttpClient _http;
    private readonly NegativeCacheService _negCache;
    private readonly GithubEtagCache? _etags;

    public GithubProxy(NegativeCacheService negCache, GithubEtagCache? etags = null)
    {
        (_negCache, _etags) = (negCache, etags);
        _http = AppHttp.Create(TimeSpan.FromMinutes(5));
    }

    /// <summary>Test seam: drive the transport with a fake handler — no real network in unit tests.</summary>
    internal GithubProxy(NegativeCacheService negCache, GithubEtagCache? etags, HttpMessageHandler handler)
    {
        (_negCache, _etags) = (negCache, etags);
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(5) };
    }
    // Test/back-compat seam for direct construction.
    internal GithubProxy() : this(new NegativeCacheService()) { }

    private static bool IsApiGithub(string url) =>
        url.StartsWith("https://api.github.com/", StringComparison.OrdinalIgnoreCase);

    /// <summary>Only github.com / api.github.com URLs get the mirror treatment. Anything else is left as-is.</summary>
    private static bool IsGithub(string url) =>
        url.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase) ||
        url.StartsWith("https://api.github.com/", StringComparison.OrdinalIgnoreCase) ||
        url.StartsWith("https://raw.githubusercontent.com/", StringComparison.OrdinalIgnoreCase) ||
        url.StartsWith("https://objects.githubusercontent.com/", StringComparison.OrdinalIgnoreCase);

    /// <summary>Candidate URLs to try in order: the direct URL, then each CAPABILITY-MATCHED mirror-prefixed
    /// variant. api.github.com URLs get the API mirror(s); everything else (github.com downloads, raw,
    /// objects) gets the download mirror(s), never the wrong class, which would be a guaranteed-wasted hop
    /// (an API mirror 400s a download; a download mirror 403s the API). Public so the Velopack auto-update
    /// downloader can reuse the same direct→mirror fallback.</summary>
    public static IEnumerable<string> Candidates(string url)
    {
        yield return url; // direct first. Fastest when GitHub is reachable
        if (!IsGithub(url)) yield break;
        var mirrors = url.StartsWith("https://api.github.com/", StringComparison.OrdinalIgnoreCase)
            ? AppConfig.GithubApiMirrors
            : AppConfig.GithubDownloadMirrors;
        foreach (var mirror in mirrors)
            yield return mirror + url;
        if (TryJsdelivr(url, out var jsdelivr)) yield return jsdelivr;
    }

    /// <summary>
    /// raw.githubusercontent.com/owner/repo/ref/path → cdn.jsdelivr.net/gh/owner/repo@ref/path.
    /// jsDelivr serves repo files over its own CDN — a distinct failure domain from the
    /// github-prefixing mirrors above, so it rides as the last candidate. Only raw URLs map
    /// (codeload/archive/releases aren't repo files and would 404 anyway).
    /// </summary>
    /// <remarks>
    /// REL-007 audit (ported from BetterSteamTools' jsDelivr purge bug): jsDelivr caches
    /// BRANCH refs for ~12h edge-side and treats tag/commit refs as immutable — there is no
    /// cache-bypass, and purging requires hitting purge.jsdelivr.net explicitly. Two rules
    /// follow: (1) never route a freshness-critical mutable pointer (a "latest" marker file)
    /// through here expecting real-time truth — staleness up to 12h is the price of the
    /// fallback, acceptable because jsDelivr is the LAST candidate after direct+proxies;
    /// (2) if LuaTools ever publishes its own mutable files consumed this way, the release
    /// pipeline needs a purge step like BST's main.yml has. Current consumers audited:
    /// hardware list (staleness dominated by its own 14-day local cache — unaffected) and
    /// ManifestHub branch-per-appid packs (worst case: hours-old lua/manifest when every
    /// fresher path is blocked — graceful degradation, accepted).
    /// </remarks>
    private static bool TryJsdelivr(string url, out string mapped)
    {
        mapped = "";
        const string prefix = "https://raw.githubusercontent.com/";
        if (!url.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
        var parts = url[prefix.Length..].Split('/', 4);
        if (parts.Length < 4) return false; // need owner/repo/ref/path
        mapped = $"https://cdn.jsdelivr.net/gh/{parts[0]}/{parts[1]}@{parts[2]}/{parts[3]}";
        return true;
    }

    /// <summary>
    /// Send a GET (with the standard GitHub headers) trying direct then mirrors. Returns the first
    /// SUCCESSFUL response (caller owns/disposes it), or null if every candidate failed. Use for the
    /// GitHub API (releases JSON, etc.).
    /// </summary>
    /// <remarks>
    /// api.github.com urls additionally get conditional-request treatment: the remembered ETag rides
    /// as If-None-Match, a 304 is transparently answered from the cached body (callers always see a
    /// 200 with JSON), and a fresh 200 stores its body under the returned validator. A 304 costs no
    /// rate budget, which is what makes repeated release checks effectively free. The cached body is
    /// keyed on the ORIGINAL url — mirror candidates share the same logical resource.
    /// </remarks>
    public async Task<HttpResponseMessage?> SendAsync(string url, CancellationToken ct = default)
    {
        bool conditional = _etags is not null && IsApiGithub(url);
        var cached = conditional ? _etags!.TryGet(url) : null;

        HttpResponseMessage? lastResponse = null;
        var sawTransportFailure = false;
        var sawDefinitiveAbsence = false;
        foreach (var candidate in Candidates(url))
        {
            if (_negCache.IsNegated(candidate)) continue; // CACHE-003: don't re-probe known misses
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, candidate);
                req.Headers.TryAddWithoutValidation("User-Agent", "LuaToolsGui");
                req.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");
                if (cached?.Etag is { } etag)
                    req.Headers.TryAddWithoutValidation("If-None-Match", etag);
                var res = await _http.SendAsync(req, ct).ConfigureAwait(false);
#pragma warning disable IDISP011, IDISP016 // success path returns a response undisposed; each branch
                if (res.IsSuccessStatusCode)                        // disposes res exactly once — the
                {                                                   // analyzer merges the paths wrongly.
                    if (!conditional) return res;
                    // Conditional API call: buffer the small JSON, remember (etag, body), and hand the
                    // caller a normal readable 200. API responses are metadata-sized, so the buffer is
                    // bounded by design.
                    string body = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    _etags!.Put(url, res.Headers.ETag?.Tag, body);
                    res.Dispose();
                    return WrapBody(body);
                }
                if (res.StatusCode == System.Net.HttpStatusCode.NotModified && cached is not null)
                {
                    res.Dispose();
                    Metrics.Increment("github.etag_304");
                    return WrapBody(cached.Value.Body);
                }
#pragma warning restore IDISP011, IDISP016
                if (res.StatusCode == System.Net.HttpStatusCode.NotFound)
                    sawDefinitiveAbsence = true; // publisher-side removal — blocks the stale fallback
                if (_negCache.RecordIfAbsence(candidate, res)) { res.Dispose(); continue; }
                lastResponse?.Dispose();
                lastResponse = res; // remember the last non-success in case all fail (for status info)
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw; // user cancellation, not a mirror failure. Don't keep trying
            }
            catch
            {
                // network error for this candidate. Fall through to the next mirror
                sawTransportFailure = true;
            }
        }

        return TryServeStale(cached, sawTransportFailure, sawDefinitiveAbsence, lastResponse)
            ?? lastResponse; // null if every attempt threw; else the last failed response
    }

    /// <summary>
    /// Stale-if-unreachable fallback (pattern documented in ZSteamTool's signature-table runtime):
    /// when the resource is cached from an earlier session AND every candidate failed at the
    /// TRANSPORT level (DNS/TCP/TLS/timeout — no definitive HTTP answer came back), serve the
    /// remembered body instead of failing the caller outright. Release metadata minutes or hours
    /// old beats no metadata at all — the app stays usable offline. Deliberately NOT served when
    /// any candidate answered 404: the resource is gone, and serving a stale copy would resurrect
    /// it against the publisher's intent. The X-LuaTools-Stale header lets consumers distinguish
    /// degraded answers; the metric surfaces how often it happens.
    /// </summary>
    private static HttpResponseMessage? TryServeStale(
        (string? Etag, string Body)? cached,
        bool sawTransportFailure,
        bool sawDefinitiveAbsence,
        HttpResponseMessage? lastResponse)
    {
        if (cached is null || !sawTransportFailure || sawDefinitiveAbsence || lastResponse is not null)
            return null;
        Metrics.Increment("github.stale_served");
        var stale = WrapBody(cached.Value.Body);
        stale.Headers.TryAddWithoutValidation("X-LuaTools-Stale", "true");
        return stale;
    }

    /// <summary>A caller-facing 200 whose content is a remembered body.</summary>
    private static HttpResponseMessage WrapBody(string body) =>
        new(System.Net.HttpStatusCode.OK)
        {
            Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
        };

    /// <summary>
    /// Download a (GitHub) URL to a file, trying direct then mirrors, streaming with progress. Throws if
    /// every candidate fails. Use for release-asset binaries (.dll/.exe/.zip).
    /// </summary>
    /// <param name="headers">Extra request headers (a keyed source's credential). Applied ONLY to
    /// candidates on the original url's own host — a mirror-prefixed or jsDelivr variant never sees
    /// them, so a credential can't leak to a host that isn't its intended audience.</param>
    public async Task DownloadAsync(string url, string destPath, IProgress<double?>? progress,
        CancellationToken ct = default, IReadOnlyDictionary<string, string>? headers = null)
    {
        string? ownHost = Uri.TryCreate(url, UriKind.Absolute, out var ownUri) ? ownUri.Host : null;
        Exception? last = null;
        foreach (var candidate in Candidates(url))
        {
            if (_negCache.IsNegated(candidate)) continue; // CACHE-003
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, candidate);
                req.Headers.TryAddWithoutValidation("User-Agent", "LuaToolsGui");
                if (headers is { Count: > 0 } && ownHost is not null
                    && Uri.TryCreate(candidate, UriKind.Absolute, out var candUri)
                    && string.Equals(candUri.Host, ownHost, StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var (name, value) in headers)
                        req.Headers.TryAddWithoutValidation(name, value);
                }
                using var res = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                if (_negCache.RecordIfAbsence(candidate, res))
                    continue; // definitive absence at this mirror — try the next one
                res.EnsureSuccessStatusCode();

                long? total = res.Content.Headers.ContentLength;
                using var src = await res.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                using var dst = File.Create(destPath);

                var buffer = new byte[81920];
                long written = 0;
                int read;
                while ((read = await src.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    await dst.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    written += read;
                    progress?.Report(total is > 0 ? (double)written / total.Value : null);
                }
                return; // success
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                last = ex;
                try { File.Delete(destPath); } catch { /* partial file from a failed mirror */ }
            }
        }
        throw last ?? new HttpRequestException($"Could not download {url} from GitHub or any mirror.");
    }

    /// <summary>
    /// The newest release tag for <paramref name="ownerRepo"/> ("owner/name") via its public
    /// releases.atom feed — no REST call, no rate budget, and as a github.com url it falls back to
    /// the download mirrors (three public proxies) rather than the single api mirror. Use for
    /// "is there an update?" checks; fetch the release JSON only when the tag actually changed.
    /// </summary>
    public async Task<string?> LatestTagAsync(string ownerRepo, CancellationToken ct = default)
    {
        try
        {
            using var res = await SendAsync($"https://github.com/{ownerRepo}/releases.atom", ct).ConfigureAwait(false);
            if (res is null || !res.IsSuccessStatusCode) return null;
            return FirstAtomTag(await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return null; }
    }

    /// <summary>First entry tag in a releases.atom document. The entry id is
    /// "tag:github.com,2008:Repository/{repoid}/{tag}" — the tag is everything after the first '/'
    /// inside the Repository segment (tags may themselves contain '/').</summary>
    internal static string? FirstAtomTag(string xml)
    {
        const string marker = "Repository/";
        int at = xml.IndexOf(marker, StringComparison.Ordinal);
        if (at < 0) return null;
        at += marker.Length;
        int slash = xml.IndexOf('/', at);
        if (slash < 0) return null;
        int end = xml.IndexOf('<', slash);
        return end < 0 ? null : xml[(slash + 1)..end];
    }

    // ── RES-002: repo-candidate fallback ────────────────────────────────────
    // Transport mirrors (above) only help when github.com is BLOCKED. When the repo itself is
    // gone (404/DMCA — the Selectively11/CloudRedirect case upstream), a mirror can't help: the
    // path 404s everywhere. Repo-candidate lists (code-defined only — a user-settable repo would
    // silently weaken supply-chain security) let a build try an active fork next.

    /// <summary>A latest-release payload plus which candidate repo answered (provenance).</summary>
    public sealed record GithubLatestRelease(GithubRelease Release, string Repo);

    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    /// <summary>Fetch "releases/latest" from an ordered candidate-repo list; first success wins,
    /// bounded by the list length (no infinite rotation). Null when every candidate failed.</summary>
    public Task<GithubLatestRelease?> LatestReleaseAsync(IReadOnlyList<string> repos, CancellationToken ct = default)
        => LatestReleaseAsync(repos, SendAsync, ct);

    internal static async Task<GithubLatestRelease?> LatestReleaseAsync(
        IReadOnlyList<string> repos,
        Func<string, CancellationToken, Task<HttpResponseMessage?>> send,
        CancellationToken ct)
    {
        foreach (var repo in repos)
        {
            var url = $"https://api.github.com/repos/{repo}/releases/latest";
            try
            {
                using var res = await send(url, ct).ConfigureAwait(false);
                if (res is null || !res.IsSuccessStatusCode) continue;
                var release = JsonSerializer.Deserialize<GithubRelease>(
                    await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false), JsonOpts);
                if (release is null) continue;
                // Provenance: which repo answered — surfaced in diagnostics metrics, never secrets.
                Metrics.Increment("github.repo_fallback", ("repo", repo));
                return new GithubLatestRelease(release, repo);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { /* try the next candidate */ }
        }
        return null;
    }

}
