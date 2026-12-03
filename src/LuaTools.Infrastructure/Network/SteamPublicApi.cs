using System.Net.Http;
using System.Text.Json;
using LuaTools.Domain;

namespace LuaTools.Infrastructure.Network;

/// <summary>
/// Valve's keyless public WebAPI — informational endpoints only, no manifests, no account:
/// GetAppList (full catalog), GetNewsForApp, GetGlobalAchievementPercentagesForApp,
/// GetNumberOfCurrentPlayers, and GetSupportedAPIList (which, queried without a key, reports
/// exactly the methods callable anonymously — self-discovering capability data).
/// </summary>
/// <remarks>
/// Every method is quiet — null on any failure so features degrade instead of breaking. None of
/// these should ever throw into a UI path; they feed the game-info section and the applist
/// fallback, both of which tolerate absence.
/// </remarks>
public sealed class SteamPublicApi : IDisposable
{
    private const string Base = "https://api.steampowered.com";
    private readonly HttpClient _http = AppHttp.CreateSecure(TimeSpan.FromMinutes(2));
    private readonly ProviderRegistry? _registry;
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    public SteamPublicApi(ProviderRegistry? registry = null) => _registry = registry;

    public void Dispose() => _http.Dispose();

    /// <summary>Full Steam catalog ({appid, name}) — the official source applist.morrenus mirrors.
    /// Several MB of JSON; call at most daily and persist the result.</summary>
    public async Task<IReadOnlyList<SteamAppEntry>?> GetAppListAsync(CancellationToken ct = default)
    {
        var doc = await GetJsonAsync($"{Base}/ISteamApps/GetAppList/v2/", ct).ConfigureAwait(false);
        if (doc is null) return null;
        try
        {
            var apps = doc.Value.GetProperty("applist").GetProperty("apps");
            var list = new List<SteamAppEntry>(apps.GetArrayLength());
            for (int i = 0; i < apps.GetArrayLength(); i++)
            {
                var el = apps[i];
                list.Add(new SteamAppEntry
                {
                    AppId = el.GetProperty("appid").GetInt64(),
                    Name = el.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "",
                });
            }
            return list;
        }
        catch { return null; }
    }

    /// <summary>Latest news items for an app (title/url/author/date). Sanitize Contents before
    /// rendering — Steam embeds its own markup.</summary>
    public async Task<IReadOnlyList<SteamNewsItem>?> GetNewsAsync(long appId, int count = 5, CancellationToken ct = default)
    {
        var data = await GetJsonAsync<SteamNewsResponse>(
            $"{Base}/ISteamNews/GetNewsForApp/v2/?appid={appId}&count={count}&maxlength=1000&format=json", ct)
            .ConfigureAwait(false);
        return data?.AppNews?.NewsItems;
    }

    /// <summary>Global achievement unlock percentages (achievement api name → %).</summary>
    public async Task<IReadOnlyList<SteamAchievementRate>?> GetAchievementRatesAsync(long appId, CancellationToken ct = default)
    {
        var data = await GetJsonAsync<SteamAchievementsResponse>(
            $"{Base}/ISteamUserStats/GetGlobalAchievementPercentagesForApp/v2/?gameid={appId}&format=json", ct)
            .ConfigureAwait(false);
        return data?.AchievementPercentages?.Achievements;
    }

    /// <summary>Players in-game right now. Result=1 means the call succeeded.</summary>
    public async Task<long?> GetCurrentPlayersAsync(long appId, CancellationToken ct = default)
    {
        var data = await GetJsonAsync<SteamPlayerCountResponse>(
            $"{Base}/ISteamUserStats/GetNumberOfCurrentPlayers/v1/?appid={appId}", ct).ConfigureAwait(false);
        return data?.Response is { Result: 1 } r ? r.PlayerCount : null;
    }

    /// <summary>Store review verdict — keyless: positive/total counts over every review, all
    /// languages. Uses IUserReviewsService/GetAppReviews: Valve retired the store's /appreviews
    /// JSON in Oct 2026 (302 → storefront). Params ride in input_json with numeric enums —
    /// filter=1 (recent), purchase_type=1 (steam), one review is enough since only the summary
    /// counts matter. Null on any failure; one tiny call per view.</summary>
    public async Task<SteamReviewSummary?> GetReviewSummaryAsync(long appId, CancellationToken ct = default)
    {
        var input = $"{{\"appid\":{appId},\"filter\":1,\"languages\":[\"all\"],\"purchase_type\":1,\"num_per_page\":1}}";
        var data = await GetJsonAsync<SteamReviewSummaryResponse>(
            $"{Base}/IUserReviewsService/GetAppReviews/v1/?input_json={Uri.EscapeDataString(input)}", ct)
            .ConfigureAwait(false);
        return data?.Response?.QuerySummary;
    }

    /// <summary>The player's owned library — KEYED (IPlayerService needs the caller's own
    /// steam-webapi key + steamid64; works for the key owner's library regardless of profile
    /// visibility). Null on any failure: the "your games" strip simply doesn't render.</summary>
    public async Task<IReadOnlyList<SteamOwnedGame>?> GetOwnedGamesAsync(
        string key, string steamId64, CancellationToken ct = default)
    {
        var data = await GetJsonAsync<SteamOwnedGamesResponse>(
            $"{Base}/IPlayerService/GetOwnedGames/v1/?key={Uri.EscapeDataString(key)}" +
            $"&steamid={Uri.EscapeDataString(steamId64)}&include_appinfo=1&include_played_free_games=1&format=json",
            ct).ConfigureAwait(false);
        return data?.Response?.Games;
    }

    /// <summary>Anonymous capability discovery: without a key this returns exactly the interfaces +
    /// methods Steam serves without credentials — the ground truth for what other features can call.</summary>
    public async Task<SteamApiListResponse?> GetSupportedApiListAsync(CancellationToken ct = default) =>
        await GetJsonAsync<SteamApiListResponse>($"{Base}/ISteamWebAPIUtil/GetSupportedAPIList/v1/", ct)
            .ConfigureAwait(false);

    private async Task<T?> GetJsonAsync<T>(string url, CancellationToken ct) where T : class
    {
        try
        {
            using var res = await _http.GetAsync(url, ct).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode) { Report(res); return null; }
            var data = JsonSerializer.Deserialize<T>(
                await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false), JsonOpts);
            _registry?.Report("steam-public", ProviderOutcome.Success);
            return data;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { _registry?.Report("steam-public", ProviderOutcome.Transient); return null; }
    }

    /// <summary>Raw JsonElement variant for the oversized applist payload.</summary>
    private async Task<JsonElement?> GetJsonAsync(string url, CancellationToken ct)
    {
        try
        {
            using var res = await _http.GetAsync(url, ct).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode) { Report(res); return null; }
            using var doc = JsonDocument.Parse(
                await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            _registry?.Report("steam-public", ProviderOutcome.Success);
            return doc.RootElement.Clone();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { _registry?.Report("steam-public", ProviderOutcome.Transient); return null; }
    }

    private void Report(HttpResponseMessage res) =>
        _registry?.Report("steam-public",
            res.StatusCode == System.Net.HttpStatusCode.TooManyRequests
                ? ProviderOutcome.RateLimited
                : ProviderOutcome.Transient, $"HTTP {(int)res.StatusCode}");
}
