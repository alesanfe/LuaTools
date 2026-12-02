using System.Text.Json.Serialization;

namespace LuaTools.Domain;


/// <summary>Hubcap <c>/api/v1/status/{appid}</c> response. Whether a manifest exists (free, no usage count).</summary>
public class HubcapManifestStatus
{
    [JsonPropertyName("status")] public string Status { get; set; } = "";
    [JsonPropertyName("manifest_file_exists")] public bool ManifestFileExists { get; set; }
}
