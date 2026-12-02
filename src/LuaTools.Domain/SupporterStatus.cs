using System.Text.Json.Serialization;

namespace LuaTools.Domain;


public class SupporterStatus
{
    [JsonPropertyName("isSupporter")] public bool IsSupporter { get; set; }
}
