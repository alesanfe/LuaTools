using System.Text.Json.Serialization;

namespace LuaTools.Infrastructure.Platform;

/// <summary>One backed-up file entry in the backup manifest.</summary>
public sealed record VanillaBackupEntry(
    [property: JsonPropertyName("file")] string File,
    [property: JsonPropertyName("sha256")] string Sha256);
