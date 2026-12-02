using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using LuaTools.Domain;
using LuaTools.Domain.Downloads;
using LuaTools.Application.Abstractions;
using LuaTools.Application.Sources;
using LuaTools.Infrastructure.Downloads;

namespace LuaTools.Infrastructure.Network;

/// <summary>ManiLuaHub (maniluahub.com) — the open, keyless Steam manifest+lua registry. It
/// indexes the public ManifestHub repositories: <c>GET /api/v1/manifest/{appid}</c> reports a
/// VERIFIED status with per-file endpoints, and <c>GET /api/files/{appid}/zip</c> serves the
/// canonical bundle (<c>{appid}_public.lua</c> + <c>key.vdf</c>) with no account or API key.
/// </summary>
/// <remarks>
/// Status calls never throw — null on any failure so the source picker degrades gracefully.
/// Only the explicit download surfaces errors to the caller.
/// </remarks>
public sealed class ManiLuaHubService : IKeylessRegistryApi, IDisposable
{
    private readonly IAppStrings _strings;

    public ManiLuaHubService(IAppStrings? strings = null) => _strings = strings ?? NullAppStrings.Instance;

    public void Dispose() => _http.Dispose();

    public const string SourceName = "ManiLuaHub";
    private const string Base = "https://maniluahub.com";

    private readonly HttpClient _http = AppHttp.CreateSecure(TimeSpan.FromMinutes(5));
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    /// <summary>Whether ManiLuaHub has a VERIFIED manifest for the app. Null on failure.</summary>
    public async Task<bool?> CheckStatusAsync(string appid, CancellationToken ct = default)
    {
        try
        {
            // Tiny status probe — bound it under the client's 5-minute download timeout so
            // a dead host degrades to "unknown" instead of stalling the source check.
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            using var res = await _http.GetAsync($"{Base}/api/v1/manifest/{Uri.EscapeDataString(appid)}", timeout.Token).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode) return false;
            var info = await ReadJsonAsync<MlhManifestInfo>(res, timeout.Token).ConfigureAwait(false);
            return string.Equals(info?.ManifestStatus, "VERIFIED", StringComparison.OrdinalIgnoreCase);
        }
        catch { return null; }
    }

    /// <summary>Download the lua+key.vdf bundle for an app. Throws <see cref="ApiException"/> on
    /// failure so the download flow can report it.</summary>
    public async Task<DownloadedFile> DownloadManifestAsync(
        string appid, IProgress<DownloadProgress>? progress, CancellationToken ct = default)
    {
        var url = $"{Base}/api/files/{Uri.EscapeDataString(appid)}/zip";
        using var res = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!res.IsSuccessStatusCode)
        {
            string message = res.StatusCode == HttpStatusCode.NotFound
                ? _strings.Get(StringKey.Hubcap_Err_NoManifest)
                : _strings.Format(StringKey.Hubcap_Err_DownloadFailed, (int)res.StatusCode);
            throw new ApiException(message, res.StatusCode);
        }
        return await HttpFileDownloader.SaveResponseAsync(res, $"{appid}.zip", progress, ct).ConfigureAwait(false);
    }

    /// <summary>The bare <c>{appid}_public.lua</c> for an app — keyless. Null on any failure or on a
    /// payload that doesn't parse as a lua (an HTML error page masquerading as 200 is a real
    /// possibility on free registries). For callers where ManiLuaHub is one leg of a fallback chain
    /// rather than the user's explicit pick, so failure means "try the next source", not an error.</summary>
    public async Task<DownloadedFile?> FetchLuaQuietAsync(
        string appid, IProgress<DownloadProgress>? progress, CancellationToken ct = default)
    {
        try
        {
            var url = $"{Base}/api/files/{Uri.EscapeDataString(appid)}/lua";
            using var res = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode) return null;
            var file = await HttpFileDownloader.SaveResponseAsync(res, $"{appid}.lua", progress, ct).ConfigureAwait(false);
            if (IsLuaFile(file.FilePath)) return file;
            try { File.Delete(file.FilePath); } catch { /* temp cleanup best-effort */ }
            return null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return null; }
    }

    /// <summary>The <c>{appid}.zip</c> bundle for an app — keyless. Same quiet semantics as
    /// <see cref="FetchLuaQuietAsync"/>; the caller wants the bundle's lua or key.vdf contents.</summary>
    public async Task<DownloadedFile?> FetchZipQuietAsync(
        string appid, IProgress<DownloadProgress>? progress, CancellationToken ct = default)
    {
        try
        {
            var url = $"{Base}/api/files/{Uri.EscapeDataString(appid)}/zip";
            using var res = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode) return null;
            return await HttpFileDownloader.SaveResponseAsync(res, $"{appid}.zip", progress, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return null; }
    }

    /// <summary>First bytes look like lua, not HTML/JSON — cheap content sniff for quiet paths.
    /// Accepts a leading comment/whitespace then <c>addappid(</c> / <c>--</c> / identifier-call.</summary>
    private static bool IsLuaFile(string path)
    {
        try
        {
            string head = File.ReadAllText(path)[..Math.Min(4096, (int)new FileInfo(path).Length)];
            string t = head.TrimStart();
            return t.StartsWith("addappid(", StringComparison.OrdinalIgnoreCase)
                || t.StartsWith("--", StringComparison.Ordinal)
                || t.StartsWith("setManifestid(", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    private sealed class MlhManifestInfo
    {
        [JsonPropertyName("manifestStatus")] public string? ManifestStatus { get; set; }
    }

    private static async Task<T?> ReadJsonAsync<T>(HttpResponseMessage res, CancellationToken ct) =>
        JsonSerializer.Deserialize<T>(await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false), JsonOpts);
}
