using System.Text.Json;
using System.Text.Json.Serialization;

namespace LuaTools.Domain.Tickets;

/// <summary>LT-UNLOCK-002: what mechanism a ticket relates to. Unknown values are preserved,
/// never coerced into a known one (LT-UNLOCK-005 acceptance).</summary>
public enum TicketMechanism
{
    /// <summary>Not identifiable — preserved without interpretation.</summary>
    Unknown = 0,

    /// <summary>Steam ownership ticket (appticket).</summary>
    SteamOwnership = 1,

    /// <summary>Encrypted ticket (eticket family).</summary>
    Encrypted = 2,

    /// <summary>Legacy third-party retail key material.</summary>
    LegacyCdKey = 3,
}

/// <summary>
/// LT-UNLOCK-002: typed ticket model — metadata and identity, never the payload. Large ids are
/// long/ulong throughout (no precision loss); the payload itself is addressed by hash and lives
/// only in the originating file, so this record is safe for logs and diagnostics. Unknown types
/// round-trip verbatim through JSON.
/// </summary>
public sealed record TicketRecord
{
    /// <summary>Mechanism family; <see cref="TicketMechanism.Unknown"/> when not recognisable.</summary>
    public required TicketMechanism Mechanism { get; init; }

    /// <summary>App the ticket references, when determinable.</summary>
    public long? AppId { get; init; }

    /// <summary>Depot the ticket is scoped to, when determinable.</summary>
    public long? DepotId { get; init; }

    /// <summary>Where the record came from (file path or logical origin), never its content.</summary>
    public required string Origin { get; init; }

    /// <summary>Format version detected; null when unknown or not applicable.</summary>
    public int? FormatVersion { get; init; }

    /// <summary>SHA-256 over the ORIGINAL bytes — identity and integrity without disclosure.</summary>
    public required string PayloadSha256 { get; init; }

    /// <summary>Payload length in bytes (shape, not content).</summary>
    public int PayloadBytes { get; init; }

    /// <summary>Import time, UTC.</summary>
    public DateTimeOffset ImportedAtUtc { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>Round-trip proof: unknown JSON properties must survive a serialize→deserialize
    /// cycle, so a newer build's fields are never destroyed by an older one reading the file.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? UnknownFields { get; init; }
}
