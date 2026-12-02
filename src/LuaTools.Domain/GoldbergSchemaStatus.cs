namespace LuaTools.Domain;

/// <summary>
/// Explicit state of a Goldberg achievements/stats schema lookup. Replaces any ambiguous
/// "schemaAvailable" boolean: callers must handle each unavailable reason differently
/// (retry vs configure credentials vs accept degraded mode).
/// </summary>
public enum GoldbergSchemaStatus
{
    /// <summary>Full schema obtained from the LuaTools backend /schema endpoint.</summary>
    AvailableFromBackend,

    /// <summary>Full schema served from the local validated cache.</summary>
    AvailableFromLocalCache,

    /// <summary>Full schema obtained via a user-supplied Steam Web API key.</summary>
    AvailableFromWebApi,

    /// <summary>Schema file imported manually by the user.</summary>
    AvailableManualImport,

    /// <summary>No credentials configured and no backend reachable — the common offline case.</summary>
    UnavailableNoCredentials,

    /// <summary>The backend endpoint does not exist (404) or the backend repo is absent.</summary>
    UnavailableBackendMissing,

    /// <summary>Backend or Web API refused access (401/403).</summary>
    UnavailableAccessDenied,

    /// <summary>A partial source (e.g. appdetails highlighted achievements) was found but is
    /// explicitly NOT a complete schema — must never be presented as one.</summary>
    UnavailableIncompleteSource,

    /// <summary>Schema payload failed structural validation.</summary>
    InvalidSchema,

    /// <summary>A cached schema exists but is past its TTL — usable with a staleness warning,
    /// never silently treated as fresh.</summary>
    StaleSchema,

    /// <summary>The provider ran successfully but holds no schema for this appId — a cache
    /// miss, an absent manual import, a Web API "no stats" answer. Distinct from
    /// <see cref="UnavailableNoCredentials"/>: nothing is misconfigured, the data just
    /// isn't there (yet).</summary>
    UnavailableNotFound,

    /// <summary>The provider endpoint answered but failed server-side (5xx, malformed
    /// envelope) — reachable yet unusable. Retryable; not a credentials problem.</summary>
    UnavailableUpstreamError,
}
