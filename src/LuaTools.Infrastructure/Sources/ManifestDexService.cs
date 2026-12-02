using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using LuaTools.Domain;
using LuaTools.Domain.Downloads;
using LuaTools.Infrastructure.Downloads;
using LuaTools.Infrastructure.Network;

namespace LuaTools.Infrastructure.Sources;

/// <summary>
/// ManifestDeX developer API (api.manifestdex.com) — a keyed Pro-membership source, same slot
/// pattern as Ryuu: the user's own <c>X-Manifestdex-Key</c>, no lua.tools account involved.
/// </summary>
/// <remarks>
/// <para>Two capabilities matter here: <c>bypass</c> and <c>online-fix</c> download links — real fix
/// payloads outside lua.tools' R2, listed keylessly per the user's key and fetched through
/// short-lived (30 min, single-use) download URLs. Responses are parsed defensively with
/// <see cref="JsonDocument"/> because the wire shape is only documented by their CLI source.</para>
///
/// <para>Synthesized catalog entries carry pseudo-hrefs (<c>manifestdex:&lt;kind&gt;:&lt;appid&gt;</c>)
/// instead of real URLs — the real link is only minted at download time, since it expires.</para>
/// </remarks>
public sealed class ManifestDexService(IAppStrings? strings = null) : IDisposable
{
    private readonly IAppStrings _strings = strings ?? NullAppStrings.Instance;
    private readonly HttpClient _http = AppHttp.CreateSecure(TimeSpan.FromMinutes(5));

    public void Dispose() => _http.Dispose();

    /// <summary>The credential slot id — SettingsService.KeyFor resolves it.</summary>
    public const string KeyId = "manifestdex";

    /// <summary>What the last minted download link carried — url plus the archive-protection
    /// flags the official CLI reads. Diagnostic surface: the link itself is single-use and
    /// expires server-side, so nothing here is persisted beyond the fetch that minted it.</summary>
    public sealed record LinkInfo(string Url, bool PasswordProtected, string? ArchivePassword);

    /// <summary>The <see cref="LinkInfo"/> from the most recent <see cref="FetchFixAsync"/> —
    /// null before the first fetch. Read-only diagnostics; never trust it across jobs.</summary>
    public LinkInfo? LastLinkInfo { get; private set; }

    /// <summary>Catalog of games with a fix payload (bypass + online-fix lists merged). Each game
    /// becomes a RyuuFixGame-shaped row so the Fixes listing merges it with the other sources.
    /// Pseudo-hrefs encode kind+appid for the download dispatch. Null on any failure.</summary>
    public async Task<IReadOnlyList<RyuuFixGame>?> GetFixGamesAsync(string key, CancellationToken ct = default)
    {
        var games = new Dictionary<long, RyuuFixGame>();
        bool any = false;
        foreach (var kind in new[] { "bypass", "online-fix" })
        {
            var json = await GetJsonAsync($"{AppConfig.ManifestDexBaseUrl}/api/cli/{kind}/list", key, ct)
                .ConfigureAwait(false);
            if (json is null) continue;
            any = true;
            foreach (var (appId, name) in ParseGameList(json))
            {
                if (!games.TryGetValue(appId, out var g))
                    games[appId] = g = new RyuuFixGame { AppId = appId, Name = name };
                var entry = new RyuuFixEntry
                {
                    Href = $"manifestdex:{kind}:{appId}",
                    Filename = $"{kind}-{appId}.zip",
                    Badges = [string.Equals(kind, "bypass", StringComparison.Ordinal) ? "Bypass" : "Online"],
                };
                if (g.Fixes.All(f => !string.Equals(f.Href, entry.Href, StringComparison.Ordinal)))
                    g.Fixes.Add(entry);
            }
        }
        return any ? [.. games.Values] : null;
    }

    /// <summary>Mint the short-lived download link for a fix and fetch it. Throws
    /// <see cref="ApiException"/> on auth/quota/not-found so the queue reports it, and
    /// <see cref="DownloadAbortedException"/> when the payload is a password-protected archive —
    /// System.IO.Compression can't open one, so failing here beats downloading it to fail at
    /// extraction.</summary>
    public async Task<DownloadedFile> FetchFixAsync(
        long appId, string kind, string key, IProgress<DownloadProgress>? progress,
        CancellationToken ct = default)
    {
        // POST, matching the official CLI: the download-link routes are declared POST upstream.
        var json = await PostJsonAsync(
            $"{AppConfig.ManifestDexBaseUrl}/api/cli/{kind}/download-link/{appId}", key, ct)
            .ConfigureAwait(false)
            ?? throw new ApiException(_strings.Get(StringKey.Hubcap_Err_NoManifest), HttpStatusCode.NotFound);

        var link = ParseLinkInfo(json)
            ?? throw new ApiException(_strings.Get(StringKey.Hubcap_Err_NoManifest), HttpStatusCode.NotFound);
        LastLinkInfo = link;

        if (link.PasswordProtected)
            throw new DownloadAbortedException(_strings.Get(StringKey.Sources_Err_ProtectedFix));

        // The temp URL is already authorized — no key header on this leg (it may be a signed CDN URL
        // and an unexpected header could break its signature).
        using var res = await _http.GetAsync(link.Url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!res.IsSuccessStatusCode)
            throw new ApiException(
                _strings.Format(StringKey.Hubcap_Err_DownloadFailed, (int)res.StatusCode), res.StatusCode);
        return await HttpFileDownloader.SaveResponseAsync(res, $"{kind}-{appId}.zip", progress, ct)
            .ConfigureAwait(false);
    }

    private Task<string?> GetJsonAsync(string url, string key, CancellationToken ct) =>
        SendJsonAsync(HttpMethod.Get, url, key, ct);

    private Task<string?> PostJsonAsync(string url, string key, CancellationToken ct) =>
        SendJsonAsync(HttpMethod.Post, url, key, ct);

    private async Task<string?> SendJsonAsync(HttpMethod method, string url, string key, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(method, url);
            req.Headers.TryAddWithoutValidation("X-Manifestdex-Key", key);
            using var res = await _http.SendAsync(req, ct).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode)
            {
                if (res.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                    throw new ApiException(_strings.Get(StringKey.Ryuu_Err_InvalidKey), res.StatusCode);
                if (res.StatusCode == HttpStatusCode.TooManyRequests)
                    throw new ApiException(_strings.Get(StringKey.Ryuu_Err_LimitReached), res.StatusCode);
                return null;
            }
            return await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (ApiException) { throw; }
        catch { return null; }
    }

    private static readonly string[] WrapperProps = ["items", "data", "games"];
    private static readonly string[] AppIdProps = ["appid", "appId", "app_id", "id"];
    private static readonly string[] NameProps = ["name", "title"];
    private static readonly string[] LinkProps = ["link", "url", "downloadUrl", "download_link", "download_url"];

    /// <summary>Accepts both an array of games and a {items|data|games:[...]} wrapper, with
    /// appid/appId/app_id and name/title field spellings. Property lookups instead of enumeration —
    /// object/array enumerators are IDisposable and lint-vetted against bare foreach.</summary>
    internal static IEnumerable<(long AppId, string Name)> ParseGameList(string json)
    {
        JsonElement root;
        try { using var doc = JsonDocument.Parse(json); root = doc.RootElement.Clone(); }
        catch { yield break; }

        JsonElement list = root;
        if (root.ValueKind == JsonValueKind.Object)
        {
            list = default;
            foreach (var prop in WrapperProps)
                if (root.TryGetProperty(prop, out var arr) && arr.ValueKind == JsonValueKind.Array)
                { list = arr; break; }
        }
        if (list.ValueKind != JsonValueKind.Array) yield break;

        for (int i = 0; i < list.GetArrayLength(); i++)
        {
            var el = list[i];
            if (el.ValueKind != JsonValueKind.Object) continue;
            long? appId = null; string? name = null;
            foreach (var p in AppIdProps)
            {
                if (!el.TryGetProperty(p, out var v)) continue;
                if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n)) appId = n;
                else if (v.ValueKind == JsonValueKind.String
                    && long.TryParse(v.GetString(), CultureInfo.InvariantCulture, out var s)) appId = s;
                if (appId is not null) break;
            }
            foreach (var p in NameProps)
                if (el.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String)
                { name = v.GetString(); break; }
            if (appId is { } id) yield return (id, name ?? $"App {id}");
        }
    }

    /// <summary>The temp URL from a download-link response — link/url/downloadUrl/download_link.</summary>
    internal static string? ParseLink(string json) => ParseLinkInfo(json)?.Url;

    private static readonly string[] PasswordProps = ["isPasswordProtected", "passwordProtected", "is_password_protected"];
    private static readonly string[] PasswordValueProps = ["archivePassword", "archive_password"];

    /// <summary>The full download-link payload: url plus the archive-protection flags. The official
    /// CLI reads <c>isPasswordProtected</c>/<c>archivePassword</c> (bypass links only — online-fix
    /// ignores them); alternate spellings are accepted defensively like the url props.</summary>
    internal static LinkInfo? ParseLinkInfo(string json)
    {
        string? url = null;
        bool protectedArchive = false;
        string? archivePassword = null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            foreach (var p in LinkProps)
                if (root.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String)
                { url = v.GetString(); break; }
            foreach (var p in PasswordProps)
                if (root.TryGetProperty(p, out var v)
                    && (v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.False))
                { protectedArchive = v.GetBoolean(); break; }
            foreach (var p in PasswordValueProps)
                if (root.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String)
                { archivePassword = v.GetString(); break; }
        }
        catch (JsonException) { return null; }
        return url is null ? null : new LinkInfo(url, protectedArchive, archivePassword);
    }
}
