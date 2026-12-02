using System.Text.Json.Serialization;

namespace LuaTools.Domain;


public class DenuvoFixRecordEntry
{
    [JsonPropertyName("relativePath")] public string RelativePath { get; set; } = "";
    [JsonPropertyName("action")] public string Action { get; set; } = ""; // "modified" or "added"
    [JsonPropertyName("backupPath")] public string? BackupPath { get; set; } // relative to .luatools-fix/

    /// <summary>
    /// SHA-256 of the file as the fix left it. Lets a revert prove the file on disk is still the one this
    /// fix wrote before touching it — see <c>DenuvoFixRecord</c> for why that matters.
    /// </summary>
    [JsonPropertyName("hashAfter")] public string? HashAfter { get; set; }

    /// <summary>
    /// SHA-256 of the original, pre-fix file. Null for <c>"added"</c> entries (there was no original).
    /// Used to verify a restored backup really is the original and not a corrupt copy.
    /// </summary>
    [JsonPropertyName("hashBefore")] public string? HashBefore { get; set; }
}
