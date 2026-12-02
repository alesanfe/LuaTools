using System.Globalization;

namespace LuaTools.Domain.AppInfo;

/// <summary>
/// Typed view over <c>steamapps/appmanifest_&lt;appid&gt;.acf</c> — the "AppState" KeyValues file
/// Steam maintains per installed app. Every property reads/writes through the live
/// <see cref="TextVdf"/> tree, so unknown fields, duplicate keys and foreign casing survive an
/// update byte-for-byte (semantically): the model only ever touches the keys it names.
/// </summary>
/// <remarks>
/// Construction parses strictly: truncated files, unbalanced braces and non-numeric values in
/// numeric fields raise <see cref="AcfFormatException"/> — better to refuse than write back a
/// silently mangled manifest. Numeric reads are lenient in the other direction: a missing or
/// malformed <em>read</em> returns null so callers decide; writes always validate.
/// </remarks>
public sealed class SteamAppManifest
{
    /// <summary>The parsed document root. The single top-level entry is normally "AppState".</summary>
    public TextVdf Root { get; }

    /// <summary>The AppState table all known fields live under. When absent the manifest is
    /// structurally incomplete — <see cref="Validate"/> reports it.</summary>
    public TextVdf? AppState => Root.GetTable("AppState");

    private SteamAppManifest(TextVdf root) => Root = root;

    public static SteamAppManifest Parse(string content) => new(TextVdf.Parse(content));

    public string Serialize() => Root.Write();

    // ── Identity / validation ────────────────────────────────────────

    public long? AppId => GetLong("appid");
    public long? Universe => GetLong("Universe");
    public string? LauncherPath => GetText("LauncherPath");
    public string? Name => GetText("name");
    public long? StateFlags => GetLong("StateFlags");
    public string? InstallDir => GetText("installdir");
    public long? LastUpdated => GetLong("LastUpdated");
    public long? LastPlayed => GetLong("LastPlayed");
    public long? SizeOnDisk => GetLong("SizeOnDisk");
    public long? StagingSize => GetLong("StagingSize");
    public long? BuildId => GetLong("buildid");
    public long? LastOwner => GetLong("LastOwner");
    public long? UpdateResult => GetLong("UpdateResult");
    public long? BytesToDownload => GetLong("BytesToDownload");
    public long? BytesDownloaded => GetLong("BytesDownloaded");
    public long? BytesToStage => GetLong("BytesToStage");
    public long? BytesStaged => GetLong("BytesStaged");
    public long? TargetBuildId => GetLong("TargetBuildID");
    public long? AutoUpdateBehavior => GetLong("AutoUpdateBehavior");
    public long? AllowOtherDownloadsWhileRunning => GetLong("AllowOtherDownloadsWhileRunning");
    public long? ScheduledAutoUpdate => GetLong("ScheduledAutoUpdate");
    public TextVdf? InstalledDepots => AppState?.GetTable("InstalledDepots");
    public TextVdf? UserConfig => AppState?.GetTable("UserConfig");
    public TextVdf? MountedConfig => AppState?.GetTable("MountedConfig");

    /// <summary>Structural sanity required before any write-back: an AppState object, a positive
    /// numeric appid matching the expected id, and a non-empty installdir. Returns problems, never
    /// throws — callers surface the list or refuse the write.</summary>
    public IReadOnlyList<string> Validate(long? expectedAppId = null)
    {
        var problems = new List<string>();
        if (AppState is null)
        {
            problems.Add("missing \"AppState\" root object");
            return problems;
        }
        if (AppId is not > 0) problems.Add("\"appid\" missing or not a positive number");
        else if (expectedAppId is { } exp && AppId.Value != exp)
            problems.Add($"appid mismatch: file says {AppId.Value}, expected {exp}");
        if (string.IsNullOrWhiteSpace(InstallDir)) problems.Add("\"installdir\" missing or empty");
        else if (InstallDir.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                 || Path.IsPathRooted(InstallDir))
            problems.Add($"installdir \"{InstallDir}\" is not a plain relative directory name");
        if (BuildId is null) problems.Add("\"buildid\" missing or not numeric");
        return problems;
    }

    // ── Depot manifest bookkeeping (post-download write-back) ────────

    /// <summary>Manifest gid recorded for a depot, or null when absent/malformed.</summary>
    public long? ManifestIdForDepot(long depotId) =>
        InstalledDepots?.GetTable(depotId.ToString(CultureInfo.InvariantCulture))
            is { } d ? ParseLong(d.GetText("manifest")) : null;

    /// <summary>Record the manifest gid (and byte size when supplied) for a depot. Creates the
    /// InstalledDepots table lazily. Unknown keys inside the depot entry are left alone.</summary>
    public void SetDepotManifest(long depotId, long manifestId, long? sizeBytes = null)
    {
        var depots = AppState?.EnsureTable("InstalledDepots")
            ?? throw new AcfFormatException("cannot set depot manifest without an AppState object");
        var depot = depots.EnsureTable(depotId.ToString(CultureInfo.InvariantCulture));
        depot.SetText("manifest", manifestId.ToString(CultureInfo.InvariantCulture));
        if (sizeBytes is { } size) depot.SetText("size", size.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>Total of every depot entry's declared <c>size</c> — what SizeOnDisk should read.
    /// Malformed entries count as 0 rather than throwing: a size we can't read is one we didn't write.</summary>
    public long SumDepotSizes()
    {
        if (InstalledDepots is null) return 0;
        long total = 0;
        foreach (var item in InstalledDepots.Items)
            if (item is { IsTable: true } && long.TryParse(
                    item.Table!.GetText("size"), NumberStyles.Integer, CultureInfo.InvariantCulture, out long s))
                total += s;
        return total;
    }

    // ── Typed access ─────────────────────────────────────────────────

    public string? GetText(string key) => AppState?.GetText(key);
    public void SetText(string key, string? value) => State().SetText(key, value);

    public long? GetLong(string key) => ParseLong(AppState?.GetText(key));

    public void SetLong(string key, long value) =>
        State().SetText(key, value.ToString(CultureInfo.InvariantCulture));

    private TextVdf State() =>
        AppState ?? throw new AcfFormatException("manifest has no \"AppState\" object");

    /// <summary>Strict numeric read used by getters: returns null when absent, throws when the
    /// field exists but holds non-numeric data — a corruption the caller must see, not guess past.</summary>
    private static long? ParseLong(string? text)
    {
        if (text is null) return null;
        if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long v))
            return v;
        throw new AcfFormatException($"expected a number, found \"{text}\"");
    }
}
