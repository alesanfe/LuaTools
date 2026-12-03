using System.Text.Json.Serialization;

namespace LuaTools.Domain;

/// <summary>One file touched by a fix application. <see cref="Action"/> is "added" (did not exist —
/// revert deletes) or "modified" (existed — revert restores the backup). Hashes are SHA-256 hex of
/// the staged new content (<see cref="HashAfter"/>) and the displaced original
/// (<see cref="HashBefore"/>, null for additions): revert refuses to touch a file whose current
/// hash is neither, because that means the user changed it after the fix and reverting would
/// destroy their data.</summary>
public sealed class FixJournalEntry
{
    [JsonPropertyName("relativePath")] public string RelativePath { get; set; } = "";
    [JsonPropertyName("action")] public string Action { get; set; } = "";
    [JsonPropertyName("backupPath")] public string? BackupPath { get; set; }
    [JsonPropertyName("hashBefore")] public string? HashBefore { get; set; }
    [JsonPropertyName("hashAfter")] public string? HashAfter { get; set; }
}
