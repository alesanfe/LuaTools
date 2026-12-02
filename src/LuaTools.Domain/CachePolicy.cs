namespace LuaTools.Domain;

// ── CACHE-001: formal cache contracts ───────────────────────────────────────
// One place where every cache declares its key/value, TTL, bound, eviction
// rule, negative semantics, invalidation strategy, persistence and provenance
// — so the policy is documentation-checked by the compiler instead of scattered
// constants, and the UI can list/manage each cache through one interface.

/// <summary>Formal declaration of a cache's storage policy (CACHE-001).</summary>
public sealed record CachePolicy(
    string KeyType,
    string ValueType,
    TimeSpan? Ttl,            // null = no expiry
    long? MaxBytes,           // null = unbounded (must be justified in Eviction text)
    string Eviction,
    string NegativeSemantics,
    string Invalidation,
    string Persistence,
    string Provenance);

// ── Adapters ─────────────────────────────────────────────────────────────────

