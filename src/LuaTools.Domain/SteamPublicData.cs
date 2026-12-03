using System.Text.Json.Serialization;

namespace LuaTools.Domain;


// ── Steam public WebAPI DTOs (all keyless, verified endpoints) ────────────

public sealed class SteamNewsItem
{
    [JsonPropertyName("gid")] public string Gid { get; set; } = "";
    [JsonPropertyName("title")] public string Title { get; set; } = "";
    [JsonPropertyName("url")] public string? Url { get; set; }
    [JsonPropertyName("author")] public string? Author { get; set; }
    [JsonPropertyName("contents")] public string? Contents { get; set; }
    [JsonPropertyName("date")] public long Date { get; set; }
}

public sealed class SteamNewsResponse
{
    [JsonPropertyName("appnews")] public SteamNewsBody? AppNews { get; set; }
    public sealed class SteamNewsBody
    {
        [JsonPropertyName("appid")] public long AppId { get; set; }
        [JsonPropertyName("newsitems")] public List<SteamNewsItem> NewsItems { get; set; } = [];
    }
}

public sealed class SteamPlayerCountResponse
{
    [JsonPropertyName("response")] public SteamPlayerCountBody? Response { get; set; }
    public sealed class SteamPlayerCountBody
    {
        [JsonPropertyName("player_count")] public long PlayerCount { get; set; }
        [JsonPropertyName("result")] public int Result { get; set; }
    }
}

public sealed class SteamAchievementRate
{
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("percent")] public string Percent { get; set; } = "";
}

public sealed class SteamAchievementsResponse
{
    [JsonPropertyName("achievementpercentages")] public SteamAchievementBody? AchievementPercentages { get; set; }
    public sealed class SteamAchievementBody
    {
        [JsonPropertyName("achievements")] public List<SteamAchievementRate> Achievements { get; set; } = [];
    }
}

public sealed class SteamApiMethodInfo
{
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("version")] public int Version { get; set; }
    [JsonPropertyName("httpmethod")] public string HttpMethod { get; set; } = "";
}

public sealed class SteamApiInterfaceInfo
{
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("methods")] public List<SteamApiMethodInfo> Methods { get; set; } = [];
}

public sealed class SteamApiListResponse
{
    [JsonPropertyName("apilist")] public SteamApiListBody? ApiList { get; set; }
    public sealed class SteamApiListBody
    {
        [JsonPropertyName("interfaces")] public List<SteamApiInterfaceInfo> Interfaces { get; set; } = [];
    }
}

/// <summary>One entry of a Steam store applist snapshot.</summary>
public sealed class SteamAppEntry
{
    [JsonPropertyName("appid")] public long AppId { get; set; }
    [JsonPropertyName("name")] public string Name { get; set; } = "";
}

// ── Keyed WebAPI DTOs (IPlayerService — need the user's own steam-webapi key) ──

/// <summary>One game in a GetOwnedGames response. <c>PlaytimeForeverMin</c> sorts the
/// "your library" strips — the games the user actually plays surface first.</summary>
public sealed class SteamOwnedGame
{
    [JsonPropertyName("appid")] public long AppId { get; set; }
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("playtime_forever")] public long PlaytimeForeverMin { get; set; }
}

public sealed class SteamOwnedGamesResponse
{
    [JsonPropertyName("response")] public SteamOwnedGamesBody? Response { get; set; }
    public sealed class SteamOwnedGamesBody
    {
        [JsonPropertyName("game_count")] public int GameCount { get; set; }
        [JsonPropertyName("games")] public List<SteamOwnedGame> Games { get; set; } = [];
    }
}

// ── Review summary (IUserReviewsService/GetAppReviews — keyless WebAPI; replaced the retired
//    store /appreviews JSON in Oct 2026) ──

public sealed class SteamReviewSummaryResponse
{
    [JsonPropertyName("response")] public SteamReviewSummaryBody? Response { get; set; }
}

public sealed class SteamReviewSummaryBody
{
    [JsonPropertyName("query_summary")] public SteamReviewSummary? QuerySummary { get; set; }
}

/// <summary>Steam's verdict over all reviews. <c>ScoreDesc</c> is "Very Positive"-style in whatever
/// language was requested — display the computed positive percentage instead (locale-independent).</summary>
public sealed class SteamReviewSummary
{
    [JsonPropertyName("total_positive")] public long TotalPositive { get; set; }
    [JsonPropertyName("total_negative")] public long TotalNegative { get; set; }
    [JsonPropertyName("total_reviews")] public long TotalReviews { get; set; }

    /// <summary>Percentage of positive reviews, null when there are none to divide by.</summary>
    public long? PercentPositive =>
        TotalReviews > 0 ? (long)Math.Round(100.0 * TotalPositive / TotalReviews) : null;
}

// ── PCGamingWiki profile (parsed from page wikitext — cargoquery is gated) ──

/// <summary>What a PCGamingWiki game page reports. Fields are strings because wikitext values are
/// free-form ("true"/"limited"/"hackable"/notes); the UI renders them as compat badges.</summary>
public sealed class PcGwProfile
{
    public string PageTitle { get; set; } = "";
    public List<string> Engines { get; set; } = [];
    public string? SaveCloud { get; set; }
    public string? Ultrawide { get; set; }
    public string? Hdr { get; set; }
    public string? Controller { get; set; }
    public string? LocalPlay { get; set; }
    public string? Crossplay { get; set; }
    public List<string> SavePaths { get; set; } = [];
    public List<string> ConfigPaths { get; set; } = [];
}

// ── Generic syndication feed entry (Atom + RSS) ───────────────────────────

public sealed record FeedEntry(string Id, string Title, string? Link, DateTimeOffset? Published, string? Summary);
