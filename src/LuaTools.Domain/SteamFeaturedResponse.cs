using System.Text.Json.Serialization;

namespace LuaTools.Domain;


// ── Steam featuredcategories (Add page "Featured" strips) ───────────
// Only the two app-list categories we surface are modeled. Each item carries everything we render
// (appid + name + wide capsule art), so no per-app lookup is needed.
public class SteamFeaturedResponse
{
    [JsonPropertyName("top_sellers")] public SteamFeaturedCategory? TopSellers { get; set; }
    [JsonPropertyName("new_releases")] public SteamFeaturedCategory? NewReleases { get; set; }
}
