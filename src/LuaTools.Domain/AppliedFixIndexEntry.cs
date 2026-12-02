using System.Text.Json.Serialization;

namespace LuaTools.Domain;


public class AppliedFixIndexEntry
{
    [JsonPropertyName("appId")] public long AppId { get; set; }
    [JsonPropertyName("fixId")] public string FixId { get; set; } = "";
    [JsonPropertyName("gameName")] public string GameName { get; set; } = "";
    [JsonPropertyName("installDir")] public string InstallDir { get; set; } = "";
    [JsonPropertyName("appliedAt")] public string AppliedAt { get; set; } = "";
    [JsonPropertyName("fileCount")] public int FileCount { get; set; }
}
