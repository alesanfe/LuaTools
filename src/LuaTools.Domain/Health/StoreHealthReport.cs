namespace LuaTools.Domain.Health;

/// <summary>LT-DATA-003: one audited file's verdict. Reparable = Corrupt (quarantine fixes it).</summary>
public sealed record StoreHealthReport(
    string ProbeName,
    string Path,
    StoreHealthStatus Status,
    int? SchemaVersion,
    string? Detail)
{
    public bool Reparable => Status == StoreHealthStatus.Corrupt;
}
