namespace LuaTools.Domain;


// ── Local tools DTOs — everything below works offline, no account ─────────

/// <summary>A discovered save folder: Source = "pcgw" (from the wiki page) or "convention"
/// (Saved Games / My Documents patterns).</summary>
public sealed record SaveLocation(string Path, string Source);

public sealed class SaveBackup
{
    public long AppId { get; set; }
    public string Path { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
    public long SizeBytes { get; set; }
}

/// <summary>File-level delta between an integrity snapshot and the current folder.</summary>
public sealed record IntegrityDiff(IReadOnlyList<string> Added, IReadOnlyList<string> Removed,
    IReadOnlyList<string> Modified)
{
    public int TotalChanges => Added.Count + Removed.Count + Modified.Count;
}

/// <summary>A named launch-option profile the user can export into Steam's per-game launch
/// options field. EnvVars render as "+name value" pairs ahead of the options.</summary>
public sealed class LaunchProfile
{
    public string Name { get; set; } = "";
    public string Options { get; set; } = "";
    public Dictionary<string, string> EnvVars { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public DateTime CreatedUtc { get; set; }
}

/// <summary>One runtime/dependency check result.</summary>
public sealed record DepCheck(string Name, bool Found, string Detail);

// ── Provider health (ProviderRegistry) ────────────────────────────────────

public enum ProviderState
{
    Healthy, Degraded, RateLimited, Offline, Unauthorized, InvalidResponse, Disabled, Quarantined
}

public enum ProviderOutcome { Success, Transient, RateLimited, Unauthorized, Invalid }

/// <summary>Health record for one provider. Score is 0..1 — trusts + recency + failures.
/// LastLatencyMs is the most recent measured call; LastError the last reported reason.</summary>
public sealed record ProviderHealth(
    string Name, ProviderState State, int ConsecutiveFailures,
    DateTimeOffset? LastSuccessUtc, DateTimeOffset? LastFailureUtc, double Score,
    double? LastLatencyMs = null, string? LastError = null);
