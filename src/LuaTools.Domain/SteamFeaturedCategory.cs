using System.Text.Json.Serialization;

namespace LuaTools.Domain;


public class SteamFeaturedCategory
{
    [JsonPropertyName("items")] public List<SteamFeaturedItem> Items { get; set; } = [];
}
