namespace LuaTools.Domain;

/// <summary>
/// Central security policy for archive extraction — the single place every bound lives.
/// Defaults are conservative; callers pick a named preset (<see cref="Default"/>,
/// <see cref="UserSupplied"/>, <see cref="InternalPayload"/>) rather than raising limits ad hoc.
/// </summary>
public sealed record ExtractionPolicy
{
    /// <summary>Total entries (files + directories) allowed per archive.</summary>
    public int MaxEntries { get; init; } = 100_000;

    /// <summary>Total decompressed bytes allowed across the whole archive.</summary>
    public long MaxTotalUncompressedBytes { get; init; } = 16L * 1024 * 1024 * 1024; // 16 GB

    /// <summary>Decompressed bytes allowed for a single entry.</summary>
    public long MaxSingleEntryBytes { get; init; } = 4L * 1024 * 1024 * 1024; // 4 GB

    /// <summary>Max compressed→uncompressed ratio (zip-bomb signal). Applies per-entry when the
    /// format reports per-entry compressed sizes, and at archive level always.</summary>
    public double MaxCompressionRatio { get; init; } = 100.0;

    /// <summary>Max '/'-separated segments per entry path.</summary>
    public int MaxPathDepth { get; init; } = 32;

    /// <summary>Max characters in the whole normalized entry path.</summary>
    public int MaxPathLength { get; init; } = 1024;

    /// <summary>Max characters in a single path segment (file or directory name).</summary>
    public int MaxFileNameLength { get; init; } = 255;

    /// <summary>Max nested archive members tolerated (they are stored as plain files, never
    /// opened recursively — the bound just stops archive-in-archive spam).</summary>
    public int MaxNestedArchives { get; init; } = 3;

    /// <summary>Symlink entries are rejected when false (the default — Windows installs have
    /// no legitimate use for them).</summary>
    public bool AllowSymbolicLinks { get; init; }

    /// <summary>Encrypted entries/archives are rejected when false (the default — there is no
    /// password flow in non-interactive installs).</summary>
    public bool AllowEncryptedEntries { get; init; }

    /// <summary>Default policy — tool payloads downloaded by the app itself.</summary>
    public static ExtractionPolicy Default { get; } = new();

    /// <summary>Tighter caps for files a user drops in (plugins, lua packs) — same shape,
    /// smaller blast radius if a hostile file gets through.</summary>
    public static ExtractionPolicy UserSupplied { get; } = new()
    {
        MaxEntries = 20_000,
        MaxTotalUncompressedBytes = 4L * 1024 * 1024 * 1024,  // 4 GB
        MaxSingleEntryBytes = 2L * 1024 * 1024 * 1024,       // 2 GB
    };

    /// <summary>First-party payloads bundled or fetched by trusted sources — same limits as
    /// <see cref="Default"/> but named so the audit trail shows the trust decision.</summary>
    public static ExtractionPolicy InternalPayload { get; } = new();

    /// <summary>
    /// Reject nonsensical configurations up front — a negative cap or a zero entry budget
    /// silently disables or breaks extraction instead of failing loudly here.
    /// </summary>
    public void Validate()
    {
        if (MaxEntries <= 0) throw new ArgumentOutOfRangeException(nameof(MaxEntries), "must be > 0");
        if (MaxTotalUncompressedBytes <= 0) throw new ArgumentOutOfRangeException(nameof(MaxTotalUncompressedBytes), "must be > 0");
        if (MaxSingleEntryBytes <= 0) throw new ArgumentOutOfRangeException(nameof(MaxSingleEntryBytes), "must be > 0");
        if (MaxCompressionRatio < 1.0) throw new ArgumentOutOfRangeException(nameof(MaxCompressionRatio), "must be >= 1.0");
        if (MaxPathDepth <= 0) throw new ArgumentOutOfRangeException(nameof(MaxPathDepth), "must be > 0");
        if (MaxPathLength <= 0) throw new ArgumentOutOfRangeException(nameof(MaxPathLength), "must be > 0");
        if (MaxFileNameLength <= 0) throw new ArgumentOutOfRangeException(nameof(MaxFileNameLength), "must be > 0");
        if (MaxNestedArchives < 0) throw new ArgumentOutOfRangeException(nameof(MaxNestedArchives), "must be >= 0");
    }
}
