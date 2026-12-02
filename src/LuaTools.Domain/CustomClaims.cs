using System.Text.Json.Serialization;

namespace LuaTools.Domain;


public class CustomClaims
{
    [JsonPropertyName("global_name")] public string? GlobalName { get; set; }
}
