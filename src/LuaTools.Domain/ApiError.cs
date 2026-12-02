using System.Text.Json.Serialization;

namespace LuaTools.Domain;


public class ApiError
{
    [JsonPropertyName("error")] public string? Error { get; set; }
}
