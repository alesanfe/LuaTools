using System.Text.Json.Serialization;

namespace LuaTools.Domain;


public class SupabaseUser
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("email")] public string? Email { get; set; }
    [JsonPropertyName("user_metadata")] public UserMetadata? Metadata { get; set; }
}
