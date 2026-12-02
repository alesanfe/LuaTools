using System.Text.Json.Serialization;

namespace LuaTools.Domain;


public class DlcDepot
{
    [JsonPropertyName("depotId")] public string DepotId { get; set; } = "";
    [JsonPropertyName("language")] public string? Language { get; set; }
    [JsonPropertyName("oslist")] public string? OsList { get; set; }
    [JsonPropertyName("included")] public bool Included { get; set; }

    [JsonIgnore]
    public string Meta
    {
        get
        {
            var parts = new List<string> { Language ?? "default" };
            if (!string.IsNullOrEmpty(OsList)) parts.Add(OsList);
            return string.Join(" · ", parts);
        }
    }
}
