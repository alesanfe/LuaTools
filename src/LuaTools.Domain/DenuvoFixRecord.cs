using System.Text.Json.Serialization;

namespace LuaTools.Domain;


/// <summary>
/// What one applied fix changed, written into the game's own folder so it travels with the install.
/// </summary>
/// <remarks>
/// The per-file hashes are what make several fixes on one game safe. Fix B applied over fix A backs up
/// A's file, so the backups CHAIN and must be unwound newest-first. Reverting A first would restore the
/// pre-A original over B's file and leave the game with a mix neither fix expects. Rather than police
/// the order, each entry records the hash of what the fix wrote: if the file on disk no longer matches,
/// something replaced it after us and the revert stops instead of clobbering it. That catches the
/// out-of-order case, and also game updates and hand-edits, which no ordering rule would.
///
/// Older records predate the hashes and leave them null. Those revert exactly as they always did — an
/// absent hash means "cannot verify", never "verification failed".
/// </remarks>
public class DenuvoFixRecord
{
    [JsonPropertyName("appId")] public long AppId { get; set; }
    [JsonPropertyName("fixId")] public string FixId { get; set; } = "";
    [JsonPropertyName("appliedAt")] public string AppliedAt { get; set; } = "";
    [JsonPropertyName("files")] public List<DenuvoFixRecordEntry> Files { get; set; } = [];
}
