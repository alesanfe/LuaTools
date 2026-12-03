using System.Text.Json.Serialization;

namespace LuaTools.Domain;


public class GameDetails
{
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("appid")] public long AppId { get; set; }
    [JsonPropertyName("type")] public string Type { get; set; } = "";
    [JsonPropertyName("baseAppId")] public string? BaseAppId { get; set; }
    [JsonPropertyName("genres")] public List<string> Genres { get; set; } = [];
    [JsonPropertyName("headerImage")] public string? HeaderImage { get; set; }
    [JsonPropertyName("releaseDate")] public string? ReleaseDate { get; set; }

    // Enrichment parsed from the same cached appdetails blob — the Add page card shows them
    // instead of letting the data rot in the cache. All optional: missing pieces just don't render.

    /// <summary>Steam's store blurb (HTML-entity decoded, no tags). Null when absent.</summary>
    [JsonPropertyName("shortDescription")] public string? ShortDescription { get; set; }
    [JsonPropertyName("developers")] public List<string> Developers { get; set; } = [];
    [JsonPropertyName("publishers")] public List<string> Publishers { get; set; } = [];
    /// <summary>Store price, final formatted ("47,99 €"). Null when free/unavailable.</summary>
    [JsonPropertyName("priceText")] public string? PriceText { get; set; }
    /// <summary>Pre-discount formatted price — shown struck through when discounted.</summary>
    [JsonPropertyName("initialPriceText")] public string? InitialPriceText { get; set; }
    [JsonPropertyName("discountPercent")] public int DiscountPercent { get; set; }
    [JsonPropertyName("isFree")] public bool IsFree { get; set; }
    [JsonPropertyName("metacritic")] public int? Metacritic { get; set; }
    /// <summary>Total Steam reviews — social proof, not a score.</summary>
    [JsonPropertyName("recommendationsTotal")] public long? RecommendationsTotal { get; set; }

    [JsonIgnore] public bool IsDlc => string.Equals(Type, "dlc", StringComparison.OrdinalIgnoreCase);
}
