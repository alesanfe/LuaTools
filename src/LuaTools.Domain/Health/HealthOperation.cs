namespace LuaTools.Domain.Health;

/// <summary>One in-progress or interrupted operation, normalized across downloads and journaled mutations.</summary>
public sealed record HealthOperation(
    string Id,
    HealthOperationFamily Family,
    string Kind,
    string Title,
    string State,
    double? Percent,
    DateTimeOffset StartedAt,
    bool Interrupted);
