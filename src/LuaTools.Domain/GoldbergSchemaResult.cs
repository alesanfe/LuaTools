namespace LuaTools.Domain;

/// <summary>
/// Result of a schema provider attempt. <see cref="Complete"/> is the only field callers may
/// use to decide "we have a real schema" — partial data must report
/// <see cref="GoldbergSchemaStatus.UnavailableIncompleteSource"/> instead of pretending.
/// </summary>
/// <param name="Status">Typed outcome — never collapse to a bool.</param>
/// <param name="SchemaJson">Raw schema JSON when <paramref name="Complete"/> is true; null
/// otherwise. Never partially-filled.</param>
/// <param name="Source">Which provider produced it ("backend", "cache", "webapi", "manual").</param>
/// <param name="FetchedUtc">When the data was originally obtained (for staleness/TTL).</param>
/// <param name="Complete">True only when the payload is a validated, complete schema.</param>
public sealed record GoldbergSchemaResult(
    GoldbergSchemaStatus Status,
    string? SchemaJson,
    string? Source,
    DateTimeOffset? FetchedUtc,
    bool Complete)
{
    public static GoldbergSchemaResult Missing(GoldbergSchemaStatus status, string? source = null) =>
        new(status, null, source, null, Complete: false);

    /// <summary>A validated, complete schema from <paramref name="source"/>. The status must be
    /// one of the <c>Available*</c> values (or <see cref="GoldbergSchemaStatus.StaleSchema"/> for
    /// a complete-but-old payload) — never an <c>Unavailable*</c>/<c>Invalid*</c> value.</summary>
    public static GoldbergSchemaResult Hit(GoldbergSchemaStatus status, string schemaJson,
        string source, DateTimeOffset fetchedUtc) =>
        new(status, schemaJson, source, fetchedUtc, Complete: true);
}
