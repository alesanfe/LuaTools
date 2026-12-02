using System.Text.Json.Serialization;

namespace LuaTools.Domain;


public class DenuvoDownloadResponse
{
    [JsonPropertyName("url")] public string Url { get; set; } = "";
}
