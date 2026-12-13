using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using LuaTools.Application.Abstractions;
using LuaTools.Domain;
using LuaTools.Infrastructure.Configuration;
using LuaTools.Infrastructure.Network;
using LuaTools.Infrastructure.Time;

namespace LuaTools.Infrastructure.Goldberg;

/// <summary>
/// Third link: Steam's keyed <c>ISteamUserStats/GetSchemaForGame/v2</c> — the only source that
/// can produce a REAL per-game achievement/stat schema today. Requires a user-supplied Steam
/// Web API key (<see cref="RequiresCredentials"/> = true); the key lives in the
/// <c>"steam-webapi"</c> credential slot, never in code or packs.
/// </summary>
/// <remarks>
/// Honest scope: Steam only serves schemas for games that actually publish stats — a valid
/// answer with no stats data is <see cref="GoldbergSchemaStatus.UnavailableNotFound"/>, not an
/// invented schema. The API envelope (<c>{game:{availableGameStats:{achievements,stats}}}</c> —
/// the shape GetSchemaForGame/v2 actually returns, verified against Steam's own docs and the
/// SteamAutoCrack consumer) is reduced to the canonical <c>{achievements, stats}</c> payload
/// before caching so every consumer sees one shape regardless of source.
/// </remarks>
public sealed class SteamWebApiSchemaProvider : IGoldbergSchemaProvider
{
    /// <summary>Credential slot id resolved through <see cref="IProviderSecrets.KeyFor"/>.</summary>
    public const string KeyId = "steam-webapi";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly HttpClient _http;
    private readonly IProviderSecrets _secrets;
    private readonly GoldbergSchemaCache _cache;
    private readonly IClock _clock;

    public SteamWebApiSchemaProvider(IProviderSecrets secrets, IPlatformPaths paths,
        IFileSystem? fs = null, IClock? clock = null)
        : this(AppHttp.Create(Timeout, new Uri(AppConfig.SteamWebApiBaseUrl)),
              secrets,
              new GoldbergSchemaCache(GoldbergSchemaCache.DefaultDir(paths), fs, clock),
              clock)
    { }

    internal SteamWebApiSchemaProvider(HttpClient http, IProviderSecrets secrets,
        GoldbergSchemaCache cache, IClock? clock = null)
    {
        _http = http;
        _secrets = secrets;
        _cache = cache;
        _clock = clock ?? SystemClock.Instance;
    }

    public string Source => "webapi";
    public bool RequiresCredentials => true;

    public async Task<GoldbergSchemaResult> GetSchemaAsync(long appId, CancellationToken ct = default)
    {
        string? key = _secrets.KeyFor(KeyId);
        if (string.IsNullOrWhiteSpace(key))
            return GoldbergSchemaResult.Missing(GoldbergSchemaStatus.UnavailableNoCredentials, Source);

        // l= asks Steam for displayName/description in the UI language — flat strings, so the
        // parser's localized-object path stays a manual-import-only concern.
        var lang = GoldbergLanguage.Name();
        string body;
        try
        {
            using var res = await _http.GetAsync(
                $"/ISteamUserStats/GetSchemaForGame/v2/?l={Uri.EscapeDataString(lang)}&key={Uri.EscapeDataString(key)}&appid={appId}",
                ct).ConfigureAwait(false);
            switch (res.StatusCode)
            {
                case HttpStatusCode.Unauthorized:
                case HttpStatusCode.Forbidden:
                    return Missing(GoldbergSchemaStatus.UnavailableAccessDenied);
            }
            if (!res.IsSuccessStatusCode)
                return Missing(GoldbergSchemaStatus.UnavailableUpstreamError);
            body = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch { return Missing(GoldbergSchemaStatus.UnavailableNoCredentials); } // offline/unreachable

        var canonical = Canonicalize(body);
        if (canonical is null)
            return Missing(GoldbergSchemaStatus.UnavailableNotFound); // game has no published stats
        if (!GoldbergSchemaValidator.IsCompleteSchema(canonical))
            return Missing(GoldbergSchemaStatus.InvalidSchema);

        var now = _clock.UtcNow;
        _cache.Write(appId, canonical, now, lang);
        return GoldbergSchemaResult.Hit(GoldbergSchemaStatus.AvailableFromWebApi, canonical, Source, now);
    }

    /// <summary>
    /// Reduce the GetSchemaForGame body to <c>{"achievements":[…],"stats":[…]}</c>. The live
    /// API returns <c>{game:{availableGameStats:{…}}}</c> (camelCase, no response wrapper);
    /// the snake_case/wrapped spellings are tolerated for mirrors and manual replays. Null
    /// when Steam reports no stats for the app — including the both-arrays-empty case, which
    /// carries zero usable data.
    /// </summary>
    private static string? Canonicalize(string body)
    {
        try
        {
            var root = JsonNode.Parse(body) as JsonObject;
            var stats = FindStatsNode(root);
            if (stats is null) return null;

            var achievements = stats["achievements"];
            var statList = stats["stats"];
            if (!HasEntries(achievements) && !HasEntries(statList))
                return null; // endpoint answered but the game publishes nothing

            var canonical = new JsonObject
            {
                ["achievements"] = achievements?.DeepClone() ?? new JsonArray(),
                ["stats"] = statList?.DeepClone() ?? new JsonArray(),
            };
            return canonical.ToJsonString();
        }
        catch (JsonException) { return null; }
    }

    /// <summary>Non-empty array or object — the two collection shapes a schema may use.</summary>
    private static bool HasEntries(JsonNode? node) => node switch
    {
        JsonArray a => a.Count > 0,
        JsonObject o => o.Count > 0,
        _ => false,
    };

    /// <summary>Locate the stats node under any tolerated envelope spelling.</summary>
    private static JsonObject? FindStatsNode(JsonObject? root)
    {
        foreach (var game in Games(root))
            foreach (var key in new[] { "availableGameStats", "available_game_stats" })
                if (game[key] is JsonObject stats) return stats;
        return null;
    }

    /// <summary>Every plausible <c>game</c> object: root.game, root.response.game.</summary>
    private static IEnumerable<JsonObject> Games(JsonObject? root)
    {
        if (root?["game"] is JsonObject direct) yield return direct;
        if (root?["response"] is JsonObject response && response["game"] is JsonObject wrapped)
            yield return wrapped;
    }

    private GoldbergSchemaResult Missing(GoldbergSchemaStatus status) =>
        GoldbergSchemaResult.Missing(status, Source);
}
