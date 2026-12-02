using System.Text.Json.Serialization;

namespace LuaTools.Domain;


public class SteamFeaturedItem
{
    [JsonPropertyName("id")] public long Id { get; set; }
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    // 616×353 capsule. The nice wide art for a featured card.
    [JsonPropertyName("large_capsule_image")] public string? LargeCapsuleImage { get; set; }
    [JsonPropertyName("type")] public int Type { get; set; } // 0 = game; non-zero are bundles/etc., so skip
}
