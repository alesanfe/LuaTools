using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using LuaTools.Domain;
using LuaTools.Domain.Downloads;
using LuaTools.Application.Abstractions;
using LuaTools.Infrastructure.Downloads;

namespace LuaTools.Infrastructure.Network;

/// <summary>
/// Talks to Hubcap (hubcapmanifest.com) DIRECTLY with the user's own API key, no lua.tools proxy.
/// Stats and manifest downloads authenticate via <c>?api_key={key}</c>; the free status check uses a
/// <c>Bearer</c> header (per the Hubcap API). Stats/status calls never throw. They return null on any
/// failure so the UI degrades gracefully; only the explicit download surfaces errors to the caller.
/// </summary>
public sealed partial class HubcapService : IHubcapApi, IDisposable
{
    private readonly IAppStrings _strings;

    public HubcapService(IAppStrings? strings = null) => _strings = strings ?? NullAppStrings.Instance;

    public void Dispose() => _http.Dispose();

    // Hubcap-keyed downloads can be large manifest zips; allow a generous timeout like the lua.tools client.
    private readonly HttpClient _http =
        AppHttp.Create(TimeSpan.FromMinutes(5), new Uri(AppConfig.HubcapBaseUrl));

    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    [GeneratedRegex("^smm_[0-9a-f]{96}$", RegexOptions.None, 500)]
    private static partial Regex KeyFormatRegex();

    /// <summary>Local format check. Hubcap keys are "smm_" followed by 96 lowercase hex chars.</summary>
    public static bool IsValidKeyFormat(string? key) => key is not null && KeyFormatRegex().IsMatch(key);

    /// <summary>Usage stats for a key. Null on any network/auth failure, never throws.</summary>
    public async Task<HubcapStats?> GetStatsAsync(string key, CancellationToken ct = default)
    {
        try
        {
            // Stats/status are tiny JSON probes — bound them well under the client's
            // 5-minute download timeout so a dead host can't stall the Add page's check.
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            using var res = await _http.GetAsync($"/api/v1/user/stats?api_key={Uri.EscapeDataString(key)}", timeout.Token).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode) return null;
            return await ReadJsonAsync<HubcapStats>(res, timeout.Token).ConfigureAwait(false);
        }
        catch { return null; }
    }

    /// <summary>Whether a manifest exists for an app (free, no usage count). Null on failure.</summary>
    public async Task<HubcapManifestStatus?> CheckStatusAsync(string key, string appid, CancellationToken ct = default)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            using var req = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/status/{Uri.EscapeDataString(appid)}");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            using var res = await _http.SendAsync(req, timeout.Token).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode) return null;
            return await ReadJsonAsync<HubcapManifestStatus>(res, timeout.Token).ConfigureAwait(false);
        }
        catch { return null; }
    }

    /// <summary>Download the manifest zip for an app directly from Hubcap (counts toward the key's daily
    /// limit). Throws <see cref="ApiException"/> on failure so the download flow can report it.</summary>
    public async Task<DownloadedFile> DownloadManifestAsync(
        string appid, string key, IProgress<DownloadProgress>? progress, CancellationToken ct = default)
    {
        var url = $"/api/v1/manifest/{Uri.EscapeDataString(appid)}?api_key={Uri.EscapeDataString(key)}";
        using var res = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!res.IsSuccessStatusCode)
        {
            string message = res.StatusCode switch
            {
                HttpStatusCode.Unauthorized => _strings.Get(StringKey.Hubcap_Err_InvalidKey),
                HttpStatusCode.TooManyRequests => _strings.Get(StringKey.Hubcap_Err_LimitReached),
                HttpStatusCode.NotFound => _strings.Get(StringKey.Hubcap_Err_NoManifest),
                _ => _strings.Format(StringKey.Hubcap_Err_DownloadFailed, (int)res.StatusCode),
            };
            throw new ApiException(message, res.StatusCode);
        }
        return await HttpFileDownloader.SaveResponseAsync(res, $"{appid}.zip", progress, ct).ConfigureAwait(false);
    }

    // ── Plumbing ────────────────────────────────────────────────────

    private static async Task<T?> ReadJsonAsync<T>(HttpResponseMessage res, CancellationToken ct) =>
        JsonSerializer.Deserialize<T>(await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false), JsonOpts);
}
