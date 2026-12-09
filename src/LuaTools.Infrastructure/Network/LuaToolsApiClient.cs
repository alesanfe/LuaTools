using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using LuaTools.Domain;
using LuaTools.Domain.Depots;
using LuaTools.Domain.Downloads;
using LuaTools.Application.Abstractions;
using LuaTools.Infrastructure.Caching;
using LuaTools.Infrastructure.Downloads;

using System.Globalization;
namespace LuaTools.Infrastructure.Network;

/// <summary>Typed client for the lua.tools web API, authenticated with a Supabase bearer token.</summary>
public sealed class LuaToolsApiClient(AuthService auth, SteamAppInfoCache appInfo, CoverCache covers,
    IClock? clock = null, IAppStrings? strings = null, SteamDepotInfo? depotInfo = null,
    Caching.LocalUsageService? usage = null) : ISourceStatusApi, IDisposable
{
    private readonly Caching.LocalUsageService? _usage = usage;
    public void Dispose() => _http.Dispose();

    private readonly IClock _clock = clock ?? SystemClock.Instance;
    private readonly IAppStrings _strings = strings ?? NullAppStrings.Instance;

    private readonly HttpClient _http = AppHttp.Create(
        TimeSpan.FromMinutes(5), // large manifest zips on slow connections
        new Uri(AppConfig.ApiBaseUrl));

    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    // ── Endpoints ───────────────────────────────────────────────────

    public async Task<IReadOnlyList<SteamSearchResult>> SearchAsync(string query, CancellationToken ct = default)
    {
        // Calls Steam's public store-search directly (no lua.tools, no auth). Guests can search.
        var url = $"{AppConfig.SteamStoreSearchUrl}?term={Uri.EscapeDataString(query)}&l=english&cc=US";
        using var res = await _http.GetAsync(url, ct).ConfigureAwait(false);
        if (!res.IsSuccessStatusCode) return [];

        var data = await ReadJsonAsync<SteamStoreSearchResponse>(res, ct).ConfigureAwait(false);
        return (data?.Items ?? [])
            .Take(8)
            .Select(i => new SteamSearchResult
            {
                AppId = i.Id,
                Name = i.Name,
                Icon = i.TinyImage ?? $"https://cdn.cloudflare.steamstatic.com/steam/apps/{i.Id}/capsule_sm_120.jpg",
            })
            .ToList();
    }

    /// <summary>Steam's featured "top sellers" + "new releases" lists for the Add page strips. Public,
    /// no auth. Returns empty lists on any failure (the strips just don't show). Each list keeps only real
    /// games (type 0) that have a capsule image, capped to keep the strips light.</summary>
    public async Task<(List<SteamFeaturedItem> TopSellers, List<SteamFeaturedItem> NewReleases)> GetFeaturedAsync(
        CancellationToken ct = default)
    {
        try
        {
            using var res = await _http.GetAsync($"{AppConfig.SteamFeaturedUrl}?cc=us&l=english", ct).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode) return ([], []);
            var data = await ReadJsonAsync<SteamFeaturedResponse>(res, ct).ConfigureAwait(false);

            // Steam's featuredcategories genuinely repeats appids within a list (e.g. top_sellers returns
            // the same game 2–3×), so DistinctBy the appid. Keeps the first, preserving Steam's order.
            static List<SteamFeaturedItem> Clean(SteamFeaturedCategory? c) =>
                (c?.Items ?? [])
                    .Where(i => i.Type == 0 && i.Id > 0 && !string.IsNullOrEmpty(i.LargeCapsuleImage))
                    .DistinctBy(i => i.Id)
                    .Take(20)
                    .ToList();

            return (Clean(data?.TopSellers), Clean(data?.NewReleases));
        }
        catch { return ([], []); }
    }

    /// <summary>Public endpoint, no auth required.</summary>
    /// <summary>Game metadata straight from Steam's appdetails (cached to details\&lt;appid&gt;.json via the
    /// throttle, interactive priority), no lua.tools proxy. ANY fetch path funnels through here (normal /
    /// DLC / fast / plugin add), so this is also where the header image gets warmed into covers\.</summary>
    public async Task<GameDetails?> GetDetailsAsync(string appid, CancellationToken ct = default)
    {
        if (!long.TryParse(appid, CultureInfo.InvariantCulture, out long id)) return null;
        var details = await appInfo.ResolveGameDetailsAsync(id, ct).ConfigureAwait(false);
        if (details is { HeaderImage: { Length: > 0 } img })
            _ = covers.EnsureAsync(id, img, CancellationToken.None); // warm the cover cache (best-effort)
        return details;
    }

    /// <summary>Source name → "available" | "unavailable" | other status.</summary>
    public async Task<IReadOnlyDictionary<string, string>> CheckSourcesAsync(string appid, CancellationToken ct = default)
    {
        // Status probes are tiny JSON docs — a slower answer means the host is unreachable, and
        // the shared client's 5-minute download timeout would hold the Add page's "Checking…"
        // hostage. One budget covers both calls below (signed-in, then the legacy fallback).
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var probe = timeout.Token;

        // SEC-001 esquive: signed-in users get availability over HTTPS via the lua.tools API —
        // the same JWT the app already uses for downloads. Guests and endpoint failures fall
        // back to the legacy HTTP backend, which only exposes which appids were probed (no
        // secrets — donatekeys already refuses cleartext).
        try
        {
            using var res = await SendAsync(HttpMethod.Get, $"/api/manifest/check?appid={appid}", probe).ConfigureAwait(false);
            var parsed = ParseSourceStatuses(await res.Content.ReadAsStringAsync(probe).ConfigureAwait(false));
            if (parsed is { Count: > 0 }) return parsed;
        }
        catch { /* not signed in / endpoint absent / unexpected shape → legacy path */ }

        // Calls the manifest backend directly (no lua.tools, no auth). The backend is gated
        // by a fixed User-Agent rather than a token, so guests can check availability.
        using var req = new HttpRequestMessage(HttpMethod.Get, $"{AppConfig.ManifestBackendUrl}/check_apis?appid={appid}");
        req.Headers.TryAddWithoutValidation("User-Agent", AppConfig.ManifestBackendUserAgent);
        using var res2 = await _http.SendAsync(req, probe).ConfigureAwait(false);
        if (!res2.IsSuccessStatusCode) return new Dictionary<string, string>(StringComparer.Ordinal);
        return await ReadJsonAsync<Dictionary<string, string>>(res2, probe).ConfigureAwait(false) ?? new Dictionary<string, string>(StringComparer.Ordinal);
    }

    /// <summary>
    /// The standard lua.tools daily download usage (25/day), counted live from the user_downloads
    /// table via Supabase REST. The same source the website reads. RLS scopes it to the signed-in
    /// user, so no user id is needed. Null on failure / not signed in.
    /// </summary>
    public async Task<StandardUsage?> GetStandardUsageAsync(CancellationToken ct = default)
    {
        try
        {
            // Count today's rows without fetching them: HEAD + Prefer: count=exact → Content-Range header.
            var todayUtc = _clock.UtcNow.Date.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
            string url = $"{AppConfig.SupabaseUrl}/rest/v1/user_downloads" +
                         $"?select=appid&downloaded_at=gte.{Uri.EscapeDataString(todayUtc)}";

            using var req = new HttpRequestMessage(HttpMethod.Head, url);
            req.Headers.TryAddWithoutValidation("apikey", AppConfig.SupabaseAnonKey);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await auth.GetValidAccessTokenAsync().ConfigureAwait(false));
            req.Headers.TryAddWithoutValidation("Prefer", "count=exact");

            // Decorative badge — bound it like the other status probes (5-min client timeout
            // would otherwise stall the Add page's "Checking…" on a dead Supabase).
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            using var res = await _http.SendAsync(req, timeout.Token).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode) return null;

            // Content-Range: "0-24/25"  (or "*/0" when empty). The count is after the slash.
            string? range = res.Content.Headers.TryGetValues("Content-Range", out var v) ? v.FirstOrDefault() : null;
            range ??= res.Headers.TryGetValues("Content-Range", out var hv) ? hv.FirstOrDefault() : null;
            int used = 0;
            if (range is not null && range.Split('/') is [_, var countStr] && int.TryParse(countStr, CultureInfo.InvariantCulture, out int c))
                used = c;
            return new StandardUsage(used, AppConfig.DailyDownloadLimit);
        }
        catch
        {
            return null; // decorative, never block on it
        }
    }

    public async Task<SupporterStatus?> GetSupporterStatusAsync(CancellationToken ct = default)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            using var res = await SendAsync(HttpMethod.Get, "/api/me/supporter-status", timeout.Token).ConfigureAwait(false);
            return await ReadJsonAsync<SupporterStatus>(res, timeout.Token).ConfigureAwait(false);
        }
        catch { return null; }
    }

    public async Task<DlcInfo?> GetDlcInfoAsync(string appid, string baseAppId, CancellationToken ct = default)
    {
        // Small JSON probe on the fetch path — bound it like the source checks so a stalled
        // backend ends "Checking…" with an error instead of hanging for the download timeout.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        using var res = await SendAsync(HttpMethod.Get, $"/api/dlc/info?appid={appid}&base={baseAppId}", timeout.Token).ConfigureAwait(false);
        return await ReadJsonAsync<DlcInfo>(res, timeout.Token).ConfigureAwait(false);
    }

    /// <summary>
    /// DLC depot info resolved WITHOUT the authenticated backend: api.steamcmd.net serves public
    /// appinfo for both apps, and "does the base game already ship this depot" is derivable by
    /// matching <see cref="ContentDepot.DlcAppId"/>. Works for guests; null when steamcmd can't
    /// describe either app (caller falls back to <see cref="GetDlcInfoAsync"/> behind sign-in).
    /// </summary>
    /// <remarks>
    /// "Included" = a depot the BASE app already declares for this DLC (dlcappid match) — those need
    /// no extra manifest. "Missing" = the DLC app's own depots the base doesn't list (shared
    /// redistributables excluded: their content lives under FromAppId, already covered by the base).
    /// </remarks>
    public async Task<DlcInfo?> GetDlcInfoLocalAsync(string appid, string baseAppId, CancellationToken ct = default)
    {
        if (depotInfo is null
            || !long.TryParse(appid, CultureInfo.InvariantCulture, out long dlcId)
            || !long.TryParse(baseAppId, CultureInfo.InvariantCulture, out long baseId))
            return null;

        var dlcTask = depotInfo.GetAsync(dlcId, ct);
        var baseTask = depotInfo.GetAsync(baseId, ct);
        var dlcApp = await dlcTask.ConfigureAwait(false);
        var baseApp = await baseTask.ConfigureAwait(false);

        return BuildLocalDlcInfo(dlcId, appInfo.GetCached(dlcId)?.Name, dlcApp, baseApp);
    }

    /// <summary>
    /// The depot classification itself, pure: "included" = a depot the BASE app already declares for
    /// this DLC (dlcappid match) — no extra manifest needed; "missing" = the DLC app's own depots the
    /// base doesn't list (shared redistributables excluded: their content lives under FromAppId,
    /// already covered by the base). Null when nothing at all is known about the DLC's depots.
    /// </summary>
    internal static DlcInfo? BuildLocalDlcInfo(long dlcId, string? dlcName, AppDepotInfo? dlcApp, AppDepotInfo? baseApp)
    {
        if (dlcApp is null && baseApp is null) return null;

        var included = (baseApp?.Depots ?? []).Where(d => d.DlcAppId == dlcId).ToList();
        var includedIds = included.Select(d => d.Id).ToHashSet();
        var missing = (dlcApp?.Depots ?? []).Where(d => !d.IsShared && !includedIds.Contains(d.Id)).ToList();
        if (included.Count == 0 && missing.Count == 0) return null;

        DlcDepot ToRow(ContentDepot d, bool isIncluded) => new()
        {
            DepotId = d.Id.ToString(CultureInfo.InvariantCulture),
            Language = d.Language,
            OsList = d.Os,
            Included = isIncluded,
        };
        var depots = included.Select(d => ToRow(d, true)).Concat(missing.Select(d => ToRow(d, false))).ToList();

        return new DlcInfo
        {
            AppId = dlcId.ToString(CultureInfo.InvariantCulture),
            Name = dlcName ?? "",
            Type = "dlc",
            DepotCount = depots.Count,
            HaveCount = included.Count,
            MissingCount = missing.Count,
            Depots = depots,
        };
    }

    public async Task<DownloadedFile> DownloadManifestAsync(
        string appid, string source, string? gameName,
        IProgress<DownloadProgress>? progress, CancellationToken ct = default)
    {
        string url = $"/api/manifest/download?appid={appid}&source={Uri.EscapeDataString(source)}";
        if (!string.IsNullOrEmpty(gameName)) url += $"&game_name={Uri.EscapeDataString(gameName)}";
        var file = await DownloadFileAsync(url, $"{appid}.zip", progress, ct).ConfigureAwait(false);
        _usage?.RecordApiDownload(); // this endpoint consumes the 25/day server-side quota
        return file;
    }

    /// <summary>
    /// One depot's raw <c>.manifest</c> by id, so a depot download no longer depends on Steam happening
    /// to have the file in its depotcache.
    /// </summary>
    /// <remarks>
    /// Unlike every other endpoint here the ids go in the PATH, not the query string. Auth is the same
    /// Bearer token as the rest, and the response is raw bytes on 200 / a JSON error otherwise, which
    /// <see cref="SendAsync"/> already turns into an <see cref="ApiException"/>.
    ///
    /// <para>This one writes no history row and does NOT consume the daily download cap. It is instead
    /// limited to 120 requests per 10 minutes per user, and only cache misses count. A large game is
    /// ~20 depots, comfortably inside that — which is why manifests are fetched lazily per depot at
    /// download time rather than eagerly when the picker opens.</para>
    /// </remarks>
    public Task<DownloadedFile> DownloadDepotManifestAsync(
        long depotId, string manifestId,
        IProgress<DownloadProgress>? progress, CancellationToken ct = default)
        => DownloadFileAsync($"/api/givemethemanifestpunk/{depotId}/{manifestId}",
                             $"{depotId}_{manifestId}.manifest", progress, ct);

    public Task<DownloadedFile> GenerateDlcAsync(
        string appid, string baseAppId, string? gameName,
        IProgress<DownloadProgress>? progress, CancellationToken ct = default)
    {
        string url = $"/api/dlc/generate?appid={appid}&base={baseAppId}";
        if (!string.IsNullOrEmpty(gameName)) url += $"&game_name={Uri.EscapeDataString(gameName)}";
        return DownloadFileAsync(url, $"{appid}.lua", progress, ct);
    }

    // ── Denuvo fixes ────────────────────────────────────────────────

    /// <summary>Public. Every game that has at least one Denuvo fix, plus the tag catalogue.</summary>
    public async Task<DenuvoListingsResponse?> GetDenuvoListingsAsync(CancellationToken ct = default)
    {
        using var res = await _http.GetAsync("/api/denuvo/listings", ct).ConfigureAwait(false);
        if (!res.IsSuccessStatusCode) return null;
        return await ReadJsonAsync<DenuvoListingsResponse>(res, ct).ConfigureAwait(false);
    }

    /// <summary>Public. One game's fixes (id/title/desc/tags + which download slots exist).</summary>
    public async Task<DenuvoFixesResponse?> GetDenuvoFixesAsync(string appid, CancellationToken ct = default)
    {
        using var res = await _http.GetAsync($"/api/denuvo/fixes?appid={Uri.EscapeDataString(appid)}", ct).ConfigureAwait(false);
        if (!res.IsSuccessStatusCode) return null; // 404 = no fixes for this appid
        return await ReadJsonAsync<DenuvoFixesResponse>(res, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Auth: download a fix's "manifest" or "fix" slot. The endpoint returns a short-lived signed
    /// R2 URL (counts toward 25/day); we then fetch the file from that URL. Caller must be signed in.
    /// </summary>
    public async Task<DownloadedFile> DownloadDenuvoAsync(
        string fixId, string slot, string fallbackName,
        IProgress<DownloadProgress>? progress, CancellationToken ct = default)
    {
        // 1. Ask the API for a signed URL (auth + daily-limit gate live here — THIS call is what
        //    the server counts, so the local counter records it before the R2 fetch runs).
        using var res = await SendAsync(HttpMethod.Get,
            $"/api/denuvo/download?fix={Uri.EscapeDataString(fixId)}&slot={Uri.EscapeDataString(slot)}", ct)
            .ConfigureAwait(false);
        var signed = await ReadJsonAsync<DenuvoDownloadResponse>(res, ct).ConfigureAwait(false);
        _usage?.RecordApiDownload();
        if (string.IsNullOrWhiteSpace(signed?.Url))
            throw new ApiException(_strings.Get(StringKey.Api_Err_EmptyDownloadLink));

        // 2. Fetch the file from R2 (no auth header: the signed URL carries its own credentials).
        return await DownloadFromUrlAsync(signed.Url, fallbackName, progress, ct).ConfigureAwait(false);
    }

    // ── Plumbing ────────────────────────────────────────────────────

    /// <summary>The signed-in user's LuaCloud paste key ("lc_..."). Creates one if they have none yet.
    /// Throws <see cref="ApiException"/> with the server's message (e.g. "LuaCloud is a Supporter perk.").</summary>
    public async Task<string> GetLuaCloudKeyAsync(CancellationToken ct = default)
    {
        // "show-key" 404s when the user has never created one → fall through to "create-key".
        // A 404 from "create-key" itself propagates as a normal ApiException.
        using HttpResponseMessage res = await ShowLuaCloudKeyOrNullAsync(ct).ConfigureAwait(false)
            ?? await CreateLuaCloudKeyAsync(ct).ConfigureAwait(false);
        var data = await ReadJsonAsync<LuaCloudKeyResponse>(res, ct).ConfigureAwait(false);
        return data?.Token ?? throw new ApiException(_strings.Format(StringKey.Api_Err_RequestFailed, (int)res.StatusCode), res.StatusCode);

        static StringContent JsonContent(string action) =>
            new(JsonSerializer.Serialize(new { action }), System.Text.Encoding.UTF8, "application/json");

        async Task<HttpResponseMessage?> ShowLuaCloudKeyOrNullAsync(CancellationToken ct2)
        {
            using var content = JsonContent("show-key");
            try { return await SendAsync(HttpMethod.Post, "/api/luacloud", ct2, content: content).ConfigureAwait(false); }
            catch (ApiException e) when (e.Status == HttpStatusCode.NotFound) { return null; }
        }

        async Task<HttpResponseMessage> CreateLuaCloudKeyAsync(CancellationToken ct2)
        {
            using var content = JsonContent("create-key");
            return await SendAsync(HttpMethod.Post, "/api/luacloud", ct2, content: content).ConfigureAwait(false);
        }
    }

    private sealed record LuaCloudKeyResponse(string? Token);

    private async Task<HttpResponseMessage> SendAsync(
        HttpMethod method, string url, CancellationToken ct,
        HttpCompletionOption completion = HttpCompletionOption.ResponseContentRead, HttpContent? content = null)
    {
        // All callers of SendAsync are login-gated endpoints; the caller ensures the user is signed in.
        using var req = new HttpRequestMessage(method, url) { Content = content };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await auth.GetValidAccessTokenAsync().ConfigureAwait(false));

        var res = await _http.SendAsync(req, completion, ct).ConfigureAwait(false);
        if (res.IsSuccessStatusCode) return res; // success: ownership passes to the caller (using var there)

        using (res)
        {
            string message = _strings.Format(StringKey.Api_Err_RequestFailed, (int)res.StatusCode);
            try
            {
                var err = JsonSerializer.Deserialize<ApiError>(await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false), JsonOpts);
                // Deliberately NOT localized: this text comes from the lua.tools API, which serves English
                // only. There is no key to look up, and a server message is more specific than our generic
                // fallback, so it wins. The fallback above and the 401 case below are the localizable parts.
                if (!string.IsNullOrWhiteSpace(err?.Error)) message = err.Error;
            }
            catch { /* non-JSON error body */ }

            if (res.StatusCode == HttpStatusCode.Unauthorized) message = _strings.Get(StringKey.Api_Err_SessionExpired);
            throw new ApiException(message, res.StatusCode);
        }
    }

    private static async Task<T?> ReadJsonAsync<T>(HttpResponseMessage res, CancellationToken ct) =>
        JsonSerializer.Deserialize<T>(await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false), JsonOpts);

    /// <summary>
    /// Tolerant reader for /api/manifest/check: the envelope isn't contractual, so flat
    /// {source: status} maps, nested {"sources": …} objects and {name,status} arrays all
    /// collapse into the name→status dictionary the selector consumes. Keys are filtered to
    /// <see cref="SourceMeta.All"/> so response metadata can't become bogus source rows, and
    /// statuses normalize to the check_apis vocabulary ("available" | "unavailable" | "unknown").
    /// Returns null when nothing recognizable is found → caller falls back to the legacy probe.
    /// </summary>
    internal static Dictionary<string, string>? ParseSourceStatuses(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var into = new Dictionary<string, string>(StringComparer.Ordinal);
            CollectStatuses(doc.RootElement, into, 0);
            if (into.Count == 0) return null;
            // Keep only keys the UI can render — and canonicalize casing ("ryuu" → "Ryuu").
            var canonical = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var kv in into)
            {
                string? key = SourceMeta.All.Keys.FirstOrDefault(k => string.Equals(k, kv.Key, StringComparison.OrdinalIgnoreCase));
                if (key is not null) canonical[key] = kv.Value;
            }
            return canonical.Count == 0 ? null : canonical;
        }
        catch (JsonException) { return null; }
    }

    private static void CollectStatuses(JsonElement el, Dictionary<string, string> into, int depth)
    {
        if (depth > 3) return;
        if (el.ValueKind == JsonValueKind.Object)
        {
            // {"name": "x", "status"/"available": …} list entry.
            if (el.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String &&
                TryReadStatus(el, out var entryStatus))
            {
                into[n.GetString()!] = entryStatus;
                return;
            }
#pragma warning disable IDISP004 // JsonElement enumerators are value-type no-op disposables; the parent JsonDocument is disposed
            foreach (var p in el.EnumerateObject())
#pragma warning restore IDISP004
            {
                if (TryReadStatus(p.Value, out var s)) into[p.Name] = s;
                else CollectStatuses(p.Value, into, depth + 1);
            }
            return;
        }
        if (el.ValueKind == JsonValueKind.Array)
#pragma warning disable IDISP004 // JsonElement enumerators are value-type no-op disposables; the parent JsonDocument is disposed
            foreach (var item in el.EnumerateArray()) CollectStatuses(item, into, depth + 1);
#pragma warning restore IDISP004
    }

    /// <summary>Reads a status out of a JSON value: a string passes through normalized,
    /// true/false become available/unavailable, and {"status"|"available": …} objects unwrap.</summary>
    private static bool TryReadStatus(JsonElement el, out string status)
    {
        status = "unknown";
        switch (el.ValueKind)
        {
            case JsonValueKind.String:
                status = NormalizeStatus(el.GetString());
                return true;
            case JsonValueKind.True: status = "available"; return true;
            case JsonValueKind.False: status = "unavailable"; return true;
            case JsonValueKind.Object:
                if (el.TryGetProperty("status", out var s) && s.ValueKind == JsonValueKind.String)
                { status = NormalizeStatus(s.GetString()); return true; }
                if (el.TryGetProperty("available", out var a))
                {
                    if (a.ValueKind == JsonValueKind.True) { status = "available"; return true; }
                    if (a.ValueKind == JsonValueKind.False) { status = "unavailable"; return true; }
                }
                return false;
            default: return false;
        }
    }

    private static string NormalizeStatus(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "unknown";
        var v = raw.Trim();
        if (v.Equals("available", StringComparison.OrdinalIgnoreCase) ||
            v.Equals("ok", StringComparison.OrdinalIgnoreCase) ||
            v.Equals("found", StringComparison.OrdinalIgnoreCase) ||
            v.Equals("yes", StringComparison.OrdinalIgnoreCase) ||
            v.Equals("true", StringComparison.OrdinalIgnoreCase)) return "available";
        if (v.Equals("unavailable", StringComparison.OrdinalIgnoreCase) ||
            v.Equals("no", StringComparison.OrdinalIgnoreCase) ||
            v.Equals("false", StringComparison.OrdinalIgnoreCase) ||
            v.Equals("missing", StringComparison.OrdinalIgnoreCase) ||
            v.Equals("not_found", StringComparison.OrdinalIgnoreCase) ||
            v.Equals("none", StringComparison.OrdinalIgnoreCase)) return "unavailable";
        return v; // unknown vocabulary passes through — the UI already renders arbitrary statuses
    }

    private async Task<DownloadedFile> DownloadFileAsync(
        string url, string fallbackName, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        using var res = await SendAsync(HttpMethod.Get, url, ct, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
        return await HttpFileDownloader.SaveResponseAsync(res, fallbackName, progress, ct).ConfigureAwait(false);
    }

    /// <summary>Download a file from an absolute URL with NO auth header (e.g. a signed R2 link).</summary>
    private async Task<DownloadedFile> DownloadFromUrlAsync(
        string url, string fallbackName, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        // New request (not via SendAsync) so no Bearer header and the absolute URL isn't prefixed.
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        using var res = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!res.IsSuccessStatusCode)
            throw new ApiException(_strings.Format(StringKey.Api_Err_DownloadFailed, (int)res.StatusCode), res.StatusCode);
        return await HttpFileDownloader.SaveResponseAsync(res, fallbackName, progress, ct).ConfigureAwait(false);
    }
}
