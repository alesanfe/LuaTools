namespace LuaTools.Domain.Health;

/// <summary>LT-DATA-003: what a store file looks like under audit.</summary>
public enum StoreHealthStatus
{
    /// <summary>No file — the owning service will create it on first save. Not a problem.</summary>
    Missing,

    /// <summary>Parses, current schemaVersion, well-formed root.</summary>
    Ok,

    /// <summary>Parses but predates the versioned envelope — the owner will migrate it on save.</summary>
    LegacyFormat,

    /// <summary>schemaVersion newer than this build understands — needs an app update, not a repair.</summary>
    TooNew,

    /// <summary>Doesn't parse. Repair = quarantine it so the service starts clean.</summary>
    Corrupt,
}
