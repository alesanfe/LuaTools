using System.Text.Json.Serialization;

namespace LuaTools.Domain;


public class AppliedFixIndex
{
    [JsonPropertyName("entries")] public List<AppliedFixIndexEntry> Entries { get; set; } = [];
}
