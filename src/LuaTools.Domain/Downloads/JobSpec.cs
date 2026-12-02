using System.Text.Json.Serialization;

namespace LuaTools.Domain.Downloads;

/// <summary>
/// REL-002: the serializable description of a <see cref="DownloadJob"/> — everything needed for
/// <see cref="ManifestJobFactory.RebuildJob"/> to recreate it after an app restart. Deliberately
/// flat and nullable: which fields matter is decided by <see cref="Kind"/>. The delegates
/// (confirm/onFinished/onReveal) are intentionally NOT part of the spec — a rehydrated job runs
/// without them, which is the honest degradation: the download resumes, the UI continuations
/// (install banners, review navigation) don't.
/// </summary>
public sealed record JobSpec(
    [property: JsonPropertyName("kind")] DownloadKind Kind,
    [property: JsonPropertyName("dedupeKey")] string DedupeKey,
    [property: JsonPropertyName("appId")] long AppId,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("subTitle")] string SubTitle,

    // Manifest
    [property: JsonPropertyName("gameName")] string? GameName = null,
    [property: JsonPropertyName("sourceName")] string? SourceName = null,
    [property: JsonPropertyName("needsKey")] bool NeedsKey = false,

    // Dlc
    [property: JsonPropertyName("baseAppId")] string? BaseAppId = null,

    // Denuvo (manifest + fix slots share this shape)
    [property: JsonPropertyName("fixId")] string? FixId = null,
    [property: JsonPropertyName("slot")] string? Slot = null,
    [property: JsonPropertyName("fallbackName")] string? FallbackName = null,
    [property: JsonPropertyName("fixTitle")] string? FixTitle = null,

    // Depot
    [property: JsonPropertyName("depots")] IReadOnlyList<DepotSpec>? Depots = null,
    [property: JsonPropertyName("outDir")] string? OutDir = null,

    // Tool (SteamAutoCrack)
    [property: JsonPropertyName("launchWhenDone")] bool LaunchWhenDone = true,

    // Shared
    [property: JsonPropertyName("outputPath")] string? OutputPath = null,
    [property: JsonPropertyName("source")] string? Source = null,

    /// <summary>LT-QUEUE-005: operation graph — dedupe keys this job waits on. A rebuilt job
    /// keeps its edges so a restored "download then install" chain resumes ordered.</summary>
    [property: JsonPropertyName("dependsOn")] IReadOnlyList<string>? DependsOn = null);

