using System.Text.Json.Serialization;

namespace LuaTools.Domain;


/// <summary>Response from /api/auth/code/redeem. A Discord bot login code exchanged for a magic-link token.</summary>
public class CodeRedeemResponse
{
    [JsonPropertyName("user_id")] public string UserId { get; set; } = "";
    [JsonPropertyName("token")] public string Token { get; set; } = "";
}
