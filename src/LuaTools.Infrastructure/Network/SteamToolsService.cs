using System.Net;
using System.Net.Http;
using System.Text;
using LuaTools.Domain;
using LuaTools.Domain.Downloads;
using LuaTools.Application.Abstractions;
using LuaTools.Application.Sources;
using LuaTools.Infrastructure.Downloads;

namespace LuaTools.Infrastructure.Network;

/// <summary>steamtools.games — the free, no-signup registry behind ManifestHub3. Keyless like
/// ManiLuaHub: <c>GET /api/files/{appid}/lua|zip|key</c> serves the same bundle (lua + key.vdf),
/// and <c>POST /api/generate</c> mints one on demand when the cache lacks the app — downloads try
/// that mint once before giving up, while status probes never trigger generation work.</summary>
/// <remarks>
/// Status calls never throw — null on any failure so the source picker degrades gracefully.
/// Only the explicit download surfaces errors to the caller.
/// </remarks>
public sealed class SteamToolsService : IKeylessRegistryApi, IDisposable
{
    private readonly IAppStrings _strings;

    public SteamToolsService(IAppStrings? strings = null) => _strings = strings ?? NullAppStrings.Instance;

    public void Dispose() => _http.Dispose();

    public const string SourceName = "SteamTools";
    private const string Base = "https://steamtools.games";

    private readonly HttpClient _http = AppHttp.CreateSecure(TimeSpan.FromMinutes(5));

    /// <summary>Whether a bundle already exists for the app. Probes the tiny lua endpoint — probing
    /// /api/generate would mint real server work per check, so availability here means "already
    /// cached". Null on network failure.</summary>
    public async Task<bool?> CheckStatusAsync(string appid, CancellationToken ct = default)
    {
        try
        {
            // Tiny status probe — bound it under the client's 5-minute download timeout so
            // a dead host degrades to "unknown" instead of stalling the source check.
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            var url = $"{Base}/api/files/{Uri.EscapeDataString(appid)}/lua";
            using var res = await _http.GetAsync(url, timeout.Token).ConfigureAwait(false);
            if (res.StatusCode == HttpStatusCode.NotFound) return false;
            if (!res.IsSuccessStatusCode) return null;
            return IsLuaContent(await res.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false));
        }
        catch { return null; }
    }

    /// <inheritdoc/>
    public async Task<DownloadedFile> DownloadManifestAsync(
        string appid, IProgress<DownloadProgress>? progress, CancellationToken ct = default)
    {
        var file = await FetchWithGenerateAsync(appid, "zip", $"{appid}.zip", progress, ct).ConfigureAwait(false);
        if (file is not null) return file;
        throw new ApiException(_strings.Get(StringKey.Hubcap_Err_NoManifest), HttpStatusCode.NotFound);
    }

    /// <inheritdoc/>
    public Task<DownloadedFile?> FetchLuaQuietAsync(
        string appid, IProgress<DownloadProgress>? progress, CancellationToken ct = default) =>
        FetchWithGenerateAsync(appid, "lua", $"{appid}.lua", progress, ct);

    /// <inheritdoc/>
    public Task<DownloadedFile?> FetchZipQuietAsync(
        string appid, IProgress<DownloadProgress>? progress, CancellationToken ct = default) =>
        FetchWithGenerateAsync(appid, "zip", $"{appid}.zip", progress, ct);

    /// <summary>GET the file; on a cache miss mint it via POST /api/generate once and GET again.
    /// Null on any failure — the caller treats that as "try the next source".</summary>
    private async Task<DownloadedFile?> FetchWithGenerateAsync(
        string appid, string kind, string fileName,
        IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        try
        {
            var file = await TryGetFileAsync(appid, kind, fileName, progress, ct).ConfigureAwait(false);
            if (file is not null)
            {
                if (string.Equals(kind, "zip", StringComparison.Ordinal) || IsLuaFile(file)) return file;
                try { File.Delete(file.FilePath); } catch { /* temp cleanup best-effort */ }
                return null;
            }

            // Cache miss — mint it server-side, then fetch once. Generation is real work, so this
            // only ever runs for an explicit fetch, never a status probe.
            using var body = new StringContent(
                $"{{\"appId\": \"{Uri.EscapeDataString(appid)}\", \"branch\": \"public\"}}",
                Encoding.UTF8, "application/json");
            using var gen = await _http.PostAsync($"{Base}/api/generate", body, ct).ConfigureAwait(false);
            if (!gen.IsSuccessStatusCode) return null;

            file = await TryGetFileAsync(appid, kind, fileName, progress, ct).ConfigureAwait(false);
            if (file is null) return null;
            if (string.Equals(kind, "zip", StringComparison.Ordinal) || IsLuaFile(file)) return file;
            try { File.Delete(file.FilePath); } catch { /* temp cleanup best-effort */ }
            return null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return null; }
    }

    private async Task<DownloadedFile?> TryGetFileAsync(
        string appid, string kind, string fileName,
        IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        var url = $"{Base}/api/files/{Uri.EscapeDataString(appid)}/{kind}";
        using var res = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!res.IsSuccessStatusCode) return null;
        return await HttpFileDownloader.SaveResponseAsync(res, fileName, progress, ct).ConfigureAwait(false);
    }

    /// <summary>First bytes look like lua, not HTML/JSON — same sniff as ManiLuaHub's quiet path.</summary>
    private static bool IsLuaContent(string content)
    {
        string t = content.TrimStart();
        return t.StartsWith("addappid(", StringComparison.OrdinalIgnoreCase)
            || t.StartsWith("--", StringComparison.Ordinal)
            || t.StartsWith("setManifestid(", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsLuaFile(DownloadedFile file) => IsLuaContent(
        File.ReadAllText(file.FilePath)[..Math.Min(4096, (int)new FileInfo(file.FilePath).Length)]);
}
