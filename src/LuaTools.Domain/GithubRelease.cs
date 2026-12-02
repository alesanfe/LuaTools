using System.Text.Json.Serialization;

namespace LuaTools.Domain;


// ── GitHub release API DTOs ─────────────────────────────────────────
public sealed class GithubRelease
{
    [JsonPropertyName("tag_name")] public string TagName { get; set; } = "";
    // published_at is reliable for ordering; the /releases list array itself sorts by created_at
    // (which can be identical across tags created at once), so sort by this to find the latest.
    [JsonPropertyName("published_at")] public DateTimeOffset? PublishedAt { get; set; }
    [JsonPropertyName("assets")] public List<GithubAsset> Assets { get; set; } = [];
}
