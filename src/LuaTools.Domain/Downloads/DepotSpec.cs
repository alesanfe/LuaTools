using System.Text.Json.Serialization;

namespace LuaTools.Domain.Downloads;


/// <summary>REL-002: one depot inside a depot job's spec (flattened from <see cref="DepotSelection"/>).</summary>
public sealed record DepotSpec(
    [property: JsonPropertyName("depotId")] long DepotId,
    [property: JsonPropertyName("manifestId")] string? ManifestId,
    [property: JsonPropertyName("manifestPath")] string? ManifestPath,
    [property: JsonPropertyName("size")] long Size);
