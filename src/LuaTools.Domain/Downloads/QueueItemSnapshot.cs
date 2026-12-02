using System.Text.Json.Serialization;

namespace LuaTools.Domain.Downloads;


/// <summary>Persisted shape of one in-flight queue item (versioned schema).</summary>
public sealed record QueueItemSnapshot(
    [property: JsonPropertyName("dedupeKey")] string DedupeKey,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("appId")] long AppId,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("subTitle")] string SubTitle,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("bytesRead")] long BytesRead,
    [property: JsonPropertyName("enqueuedAt")] DateTimeOffset EnqueuedAt,
    [property: JsonPropertyName("outputPath")] string? OutputPath,
    /// <summary>REL-002: serializable job description for rehydration. Null on pre-spec snapshots
    /// or jobs the caller never meant to persist — those degrade to interrupted-history entries.</summary>
    [property: JsonPropertyName("spec")] JobSpec? Spec = null,

    /// <summary>LT-QUEUE-003: depot checkpoint — ids verified complete when the snapshot was
    /// taken, so a resumed depot job doesn't re-download gigabytes it already hashed. Null on
    /// older snapshots → resume re-validates everything (the safe default).</summary>
    [property: JsonPropertyName("completedDepots")] IReadOnlyList<long>? CompletedDepots = null);
