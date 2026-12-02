using System.Text.Json.Serialization;

namespace LuaTools.Domain;


// Steam's public store-search response (called directly by the app)
public class SteamStoreSearchResponse
{
    [JsonPropertyName("items")] public List<SteamStoreItem> Items { get; set; } = [];
}
