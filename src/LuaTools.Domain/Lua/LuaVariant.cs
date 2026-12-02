using System.Text.Json.Serialization;

namespace LuaTools.Domain.Lua;

/// <summary>
/// One stored lua for a game. <see cref="Hash"/> is the SHA-256 of the file's bytes AND its filename in
/// the vault, so "which variant is live right now" is answered by hashing Steam's copy, never by a
/// stored flag that could drift out of sync.
/// </summary>
public record LuaVariant(
    string Hash,
    string Kind,
    string? BuildId,
    string? Label,
    DateTime CapturedAt,
    string? Source,
    IReadOnlyDictionary<string, string> ManifestIds,
    int DepotCount,
    int DlcCount)
{
    /// <summary>True when this lua actually pins depots to fixed manifests (vs. tracking latest).</summary>
    [JsonIgnore]
    public bool IsPinned => ManifestIds.Count > 0;
}
