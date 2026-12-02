using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using LuaTools.Domain;

namespace LuaTools.Infrastructure.Network;

/// <summary>
/// SteamGridDB API v2 — community cover art, keyed by the user's own key (Bearer). Used purely as
/// a cover-cache fallback: when Steam's CDN has no header for an appid and appdetails can't supply
/// one either, SGDB's grid art usually can. Everything quiet-null; no key configured means the
/// service never reaches the network at all.
/// </summary>
public sealed class SteamGridDbService(SettingsService settings, ProviderRegistry? providers = null)
    : IDisposable
{
    /// <summary>The picker name shown in provider-health rows.</summary>
    public const string ProviderName = "steamgriddb";

    private readonly HttpClient _http = AppHttp.CreateSecure(TimeSpan.FromSeconds(15));

    public void Dispose() => _http.Dispose();

    /// <summary>Best grid art URL for a Steam appid — 600x900 "library" art preferred, the first
    /// grid otherwise. Null on no key, unknown game, dead API, or an empty art set.</summary>
    public async Task<string?> GetGridUrlAsync(long appId, CancellationToken ct = default)
    {
        string? key = settings.SteamGridDbApiKey;
        if (string.IsNullOrEmpty(key)) return null;

        try
        {
            var gameId = await GetGameIdAsync(key, appId, ct).ConfigureAwait(false);
            if (gameId is null)
            {
                providers?.Report(ProviderName, ProviderOutcome.Success, null, null);
                return null; // resolved fine — the game just isn't in SGDB's index
            }
            var url = await GetFirstGridAsync(key, gameId.Value, ct).ConfigureAwait(false);
            providers?.Report(ProviderName, ProviderOutcome.Success, null, null);
            return url;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            providers?.Report(ProviderName,
                ex is HttpRequestException { StatusCode: System.Net.HttpStatusCode.TooManyRequests }
                    ? ProviderOutcome.RateLimited : ProviderOutcome.Transient, ex.Message, null);
            return null;
        }
    }

    /// <summary>SGDB's internal game id for a Steam appid — null when unindexed (404) or failed.</summary>
    private async Task<long?> GetGameIdAsync(string key, long appId, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, $"{AppConfig.SteamGridDbBaseUrl}/games/steam/{appId}");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        using var res = await _http.SendAsync(req, ct).ConfigureAwait(false);
        if (!res.IsSuccessStatusCode) return null;
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        return doc.RootElement.TryGetProperty("data", out var data)
            && data.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number
            ? id.GetInt64() : null;
    }

    /// <summary>First static 600x900 grid for a game — null when the game has no art yet.</summary>
    private async Task<string?> GetFirstGridAsync(string key, long gameId, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get,
            $"{AppConfig.SteamGridDbBaseUrl}/grids/game/{gameId}?dimensions=600x900&types=static");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        using var res = await _http.SendAsync(req, ct).ConfigureAwait(false);
        if (!res.IsSuccessStatusCode) return null;
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        if (!doc.RootElement.TryGetProperty("data", out var data)
            || data.ValueKind != JsonValueKind.Array) return null;
        for (int i = 0; i < data.GetArrayLength(); i++)
        {
            var grid = data[i];
            if (grid.TryGetProperty("url", out var url) && url.ValueKind == JsonValueKind.String)
                return url.GetString();
        }
        return null;
    }
}
