using System.Text.Json.Serialization;

namespace LuaTools.Domain;

/// <summary>
/// Journal of one applied game fix — the complete reversible record of what was written where.
/// Ported semantics from nicetrykiddo/LuaToolsLinux (MIT) GameFixInstaller, ADR-0018 slice 4.
/// </summary>
public sealed class FixJournal
{
    [JsonPropertyName("appId")] public long AppId { get; set; }
    [JsonPropertyName("fixId")] public string FixId { get; set; } = "";
    [JsonPropertyName("appliedAt")] public string AppliedAt { get; set; } = "";
    [JsonPropertyName("files")] public List<FixJournalEntry> Files { get; set; } = [];
}
