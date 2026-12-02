using System.Text.Json.Serialization;

namespace LuaTools.Domain;


/// <summary>Persisted (DPAPI-encrypted) auth state.</summary>
public class StoredAuth
{
    public string RefreshToken { get; set; } = "";
    public string AccessToken { get; set; } = "";
    public DateTimeOffset ExpiresAt { get; set; }
    public string? DisplayName { get; set; }
    public string? Email { get; set; }
    public string? AvatarUrl { get; set; }
}
