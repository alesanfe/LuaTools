using System.Text.Json.Serialization;

namespace LuaTools.Infrastructure.Platform;

/// <summary>manifest.json describing a backup set. Written into the backup folder itself.</summary>
public sealed record VanillaBackupManifest(
    [property: JsonPropertyName("version")] int Version,
    [property: JsonPropertyName("createdAtUtc")] DateTimeOffset CreatedAtUtc,
    [property: JsonPropertyName("entries")] IReadOnlyList<VanillaBackupEntry> Entries);
