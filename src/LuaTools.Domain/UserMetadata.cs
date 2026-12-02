using System.Text.Json.Serialization;

namespace LuaTools.Domain;


public class UserMetadata
{
    [JsonPropertyName("full_name")] public string? FullName { get; set; }
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("avatar_url")] public string? AvatarUrl { get; set; }
    [JsonPropertyName("custom_claims")] public CustomClaims? CustomClaims { get; set; }
}
