using System.IO;
using System.Net;
using System.Net.Http;
using LuaTools.Domain;
using LuaTools.Domain.Downloads;
using LuaTools.Infrastructure.Downloads;
using LuaTools.Infrastructure.Network;

namespace LuaTools.Infrastructure.Sources;

/// <summary>
/// Ryuu's Manifests (generator.ryuu.lol) DIRECT — the same source the lua.tools picker proxies
/// as the "Ryuu" row, but hit with the user's own <c>X-Auth-Key</c> instead of a lua.tools account.
/// </summary>
/// <remarks>
/// <para>Routing direct is strictly better for a user who has the key: their own ~50/day Ryuu quota
/// replaces the shared 25/day lua.tools one, and the download stops depending on lua.tools being
/// up at all. Availability still comes from <c>check_apis</c> — probing the download endpoint for
/// status would burn a real download from the user's quota, so there is deliberately no live
/// status call here.</para>
///
/// <para>Contract per their published API: <c>GET /api/download/{appid}?file_type=manifest</c>
/// returns the manifest zip; <c>file_type=lua</c> would return the bare lua instead (we always want
/// the zip — it carries both).</para>
/// </remarks>
public sealed class RyuuService(IAppStrings? strings = null) : IDisposable
{
    private readonly IAppStrings _strings = strings ?? NullAppStrings.Instance;

    public void Dispose() => _http.Dispose();

    /// <summary>The source name as check_apis / SourceMeta already key it.</summary>
    public const string SourceName = "Ryuu";

    private readonly HttpClient _http = AppHttp.CreateSecure(TimeSpan.FromMinutes(5));

    /// <summary>Download the manifest zip for an app directly from Ryuu with the user's auth key.
    /// Throws <see cref="ApiException"/> on failure so the download flow can report it.</summary>
    public async Task<DownloadedFile> DownloadManifestAsync(
        string appid, string key, IProgress<DownloadProgress>? progress, CancellationToken ct = default)
    {
        var url = $"{AppConfig.RyuuBaseUrl}/api/download/{Uri.EscapeDataString(appid)}?file_type=manifest";
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("X-Auth-Key", key);
        using var res = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!res.IsSuccessStatusCode)
        {
            string message = res.StatusCode switch
            {
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => _strings.Get(StringKey.Ryuu_Err_InvalidKey),
                HttpStatusCode.TooManyRequests => _strings.Get(StringKey.Ryuu_Err_LimitReached),
                HttpStatusCode.NotFound => _strings.Get(StringKey.Hubcap_Err_NoManifest),
                _ => _strings.Format(StringKey.Hubcap_Err_DownloadFailed, (int)res.StatusCode),
            };
            throw new ApiException(message, res.StatusCode);
        }
        return await HttpFileDownloader.SaveResponseAsync(res, $"{appid}.zip", progress, ct).ConfigureAwait(false);
    }

    /// <summary>The public fixes catalog (fixes.json — keyless): one entry per game, each with the
    /// fix files Ryuu hosts for it. Raw response is returned as text so the caller can merge it into
    /// the Fixes listing without a shared DTO the backend could break.</summary>
    public async Task<string?> GetFixesCatalogJsonAsync(CancellationToken ct = default)
    {
        try
        {
            using var res = await _http.GetAsync($"{AppConfig.RyuuBaseUrl}/files/fixes.json", ct).ConfigureAwait(false);
            return res.IsSuccessStatusCode ? await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false) : null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return null; }
    }

    /// <summary>Download one fix file by its catalog href — same X-Auth-Key auth as manifests, same
    /// ~50/day user quota. The fix zip runs through the same <c>ApplyDenuvoFix</c> pipeline as a
    /// backend-downloaded one.</summary>
    public async Task<DownloadedFile> DownloadFixAsync(
        string href, string key, IProgress<DownloadProgress>? progress, CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, href);
        req.Headers.TryAddWithoutValidation("X-Auth-Key", key);
        using var res = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!res.IsSuccessStatusCode)
        {
            string message = res.StatusCode switch
            {
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => _strings.Get(StringKey.Ryuu_Err_InvalidKey),
                HttpStatusCode.TooManyRequests => _strings.Get(StringKey.Ryuu_Err_LimitReached),
                HttpStatusCode.NotFound => _strings.Get(StringKey.Hubcap_Err_NoManifest),
                _ => _strings.Format(StringKey.Hubcap_Err_DownloadFailed, (int)res.StatusCode),
            };
            throw new ApiException(message, res.StatusCode);
        }
        return await HttpFileDownloader.SaveResponseAsync(res,
            Path.GetFileName(new Uri(href).AbsolutePath), progress, ct).ConfigureAwait(false);
    }
}
