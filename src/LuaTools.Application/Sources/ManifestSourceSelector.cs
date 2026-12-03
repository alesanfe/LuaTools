using LuaTools.Domain;

using System.Globalization;
using LuaTools.Application.Abstractions;
namespace LuaTools.Application.Sources;

// ── ARCH-002 / RES-001: manifest source selection as an explicit strategy ───
// The rules used to live inline in PluginAddService.CheckAsync AND
// AddViewModel (two near-identical copies): Hubcap first when keyed +
// available + in-quota, premium rows sorted ahead, keyless premium locked,
// FastFetch picks the first CanDownload. Now one selector produces a typed
// resolution both call sites consume — selection is testable without WPF state.

/// <summary>Read-only access to user-held provider keys (test seam over SettingsService).</summary>
public sealed class ManifestSourceSelector
{
    /// <summary>The Hubcap source name as the website's source-meta keys it.</summary>
    public const string HubcapSourceName = "Sadie (Morrenus)";

    /// <summary>The keyless open-registry source — always probed client-side (the lua.tools
    /// backend doesn't report it, like Hubcap).</summary>
    public const string ManiLuaHubSourceName = "ManiLuaHub";

    /// <summary>The permanent local-folder provider row name (matches
    /// <c>LocalFolderService.SourceName</c> and the reserved <see cref="SourceMeta"/> key).</summary>
    public const string LocalSourceName = "local-files";

    /// <summary>Ryuu's Manifests — keyed as <c>RyuuService.SourceName</c> / <c>SourceMeta</c>.
    /// With the user's own key its row is probed directly; keyless it keeps the backend verdict.</summary>
    public const string RyuuSourceName = "Ryuu";

    private readonly IHubcapApi _hubcap;
    private readonly ISourceStatusApi _api;
    private readonly IProviderSecrets _secrets;
    private readonly IManiLuaHubApi? _maniluahub;
    private readonly IKeylessRegistryApi? _steamTools;
    private readonly IPackCatalog? _packs;
    private readonly IPackProber? _packProber;
    private readonly ILocalFolderSource? _local;
    private readonly IRyuuStatusApi? _ryuu;

    public ManifestSourceSelector(IHubcapApi hubcap, ISourceStatusApi api, IProviderSecrets secrets,
        IManiLuaHubApi? maniluahub = null, IPackCatalog? packs = null, IPackProber? packProber = null,
        IKeylessRegistryApi? steamTools = null, ILocalFolderSource? local = null, IRyuuStatusApi? ryuu = null)
        => (_hubcap, _api, _secrets, _maniluahub, _steamTools, _packs, _packProber, _local, _ryuu) =
            (hubcap, api, secrets, maniluahub, steamTools, packs, packProber, local, ryuu);

    /// <summary>
    /// Resolve availability for one appid into an ordered candidate list:
    /// premium (key-gated) first like the website, with the Hubcap row synthesized from a
    /// direct status check — the manifest backend no longer reports it. A keyless premium row
    /// is returned <see cref="SourceCandidate.Locked"/> (the UI shows the "needs a key" hint).
    /// </summary>
    public async Task<SourceResolution> ResolveAsync(long appId, CancellationToken ct = default)
    {
        string appid = appId.ToString(CultureInfo.InvariantCulture);
        string? key = _secrets.HubcapApiKey;

        // Every probe is independent — start them together so one stalled provider costs its
        // own bounded timeout (the services cap each call at ~10-20s) instead of serializing
        // ahead of the rest. Only CheckSourcesAsync can throw; the rest degrade to null.
        var hubcapTask = string.IsNullOrEmpty(key)
            ? Task.FromResult<HubcapManifestStatus?>(null)
            : _hubcap.CheckStatusAsync(key, appid, ct);
        var sourcesTask = _api.CheckSourcesAsync(appid, ct);
        var mlhTask = _maniluahub?.CheckStatusAsync(appid, ct);
        var stTask = _steamTools?.CheckStatusAsync(appid, ct);
        var packsTask = ResolvePackRowsAsync(appId, ct);

        // Keyed Ryuu probe: with the user's X-Auth-Key the backend's guest-level verdict
        // ("error 403" — its proxy credential rejects guests) is noise; ask Ryuu directly.
        string? ryuuKey = _secrets.KeyFor("ryuu");
        var ryuuTask = _ryuu is not null && !string.IsNullOrEmpty(ryuuKey)
            ? _ryuu.CheckStatusAsync(ryuuKey, appid, ct)
            : null;

        bool hubcapAvailable = (await hubcapTask.ConfigureAwait(false))?.ManifestFileExists == true;

        var statuses = new Dictionary<string, string>(await sourcesTask.ConfigureAwait(false), StringComparer.Ordinal);
        statuses[HubcapSourceName] = string.IsNullOrEmpty(key)
            ? "unknown"
            : hubcapAvailable ? "available" : "unavailable";

        // Keyless open registries — always probed, so every user sees them without configuration.
        if (mlhTask is not null)
        {
            bool? mlh = await mlhTask.ConfigureAwait(false);
            statuses[ManiLuaHubSourceName] = mlh == true ? "available" : mlh == false ? "unavailable" : "unknown";
        }
        if (stTask is not null)
        {
            bool? st = await stTask.ConfigureAwait(false);
            statuses["SteamTools"] = st == true ? "available" : st == false ? "unavailable" : "unknown";
        }
        if (ryuuTask is not null)
        {
            bool? ryuu = await ryuuTask.ConfigureAwait(false);
            statuses[RyuuSourceName] = ryuu == true ? "available" : ryuu == false ? "unavailable" : "unknown";
        }

        var rows = statuses
            .OrderByDescending(kv => SourceMeta.Get(kv.Key).RequiresUserKey ? 1 : 0)
            .Select(kv =>
            {
                var meta = SourceMeta.Get(kv.Key);
                bool locked = meta.RequiresUserKey && string.IsNullOrEmpty(key);
                return new SourceCandidate(kv.Key, meta.DisplayName ?? kv.Key, kv.Value,
                    meta.RequiresUserKey, locked);
            })
            .ToList();

        var packRows = await packsTask.ConfigureAwait(false);
        // Local first among the no-account rows: bytes already on disk beat every network source,
        // and FastPick takes the first CanDownload — a file the user dropped in wins outright.
        var directRows = new List<SourceCandidate>(packRows.Count + 1);
        if (_local?.HasGame(appId) == true)
            directRows.Add(new SourceCandidate(LocalSourceName,
                SourceMeta.Get(LocalSourceName).DisplayName ?? LocalSourceName,
                "available", NeedsKey: false, Locked: false, Badge: "local", IsLocal: true));
        directRows.AddRange(packRows);
        rows.InsertRange(rows.Count(r => r.NeedsKey), directRows);

        return new SourceResolution(rows, hubcapAvailable);
    }

    /// <summary>
    /// A row for every pack-declared source that has this game.
    /// </summary>
    /// <remarks>
    /// Ranked right after the keyed sources: a file the user dropped in the folder is an explicit
    /// opt-in, so it earns a slot ahead of the built-in keyless rows — and it carries no quota, which
    /// is exactly what makes it a better default than a 25-per-day source. A keyed source still wins,
    /// because the user configured that key themselves. Probed in parallel, because the count is
    /// whatever the user installed and doing them in sequence would put a pack's latency on the
    /// critical path of every fetch. A probe that fails means "this source doesn't have it", never
    /// an error — and the row just doesn't appear.
    /// </remarks>
    private async Task<IReadOnlyList<SourceCandidate>> ResolvePackRowsAsync(long appId, CancellationToken ct)
    {
        if (_packs is null || _packProber is null) return [];

        _packs.Reload(SourceMeta.All.Keys.ToList());
        // DepotManifest sources back the depot-download chain, not the picker: a row here would
        // offer "download this game" from an address that is per-depot, not per-game.
        var sources = _packs.Sources.Where(s => s.Kind is not SourceKind.DepotManifest).ToList();
        if (sources.Count == 0) return [];

        var probes = sources.Select(src => (Source: src, Has: _packProber.HasGameAsync(src, appId, ct))).ToList();
        await Task.WhenAll(probes.Select(p => p.Has)).ConfigureAwait(false);

        // Found → "available" row; NotFound → "unavailable" row (same pattern as the built-in
        // keyless sources, so a game every source lacks still lists them); Unknown → no row,
        // because the probe couldn't actually check and claiming "unavailable" would be a guess.
        return probes
            .Where(p => p.Has is { IsCompletedSuccessfully: true, Result: not PackProbeResult.Unknown })
            .Select(p =>
            {
                // A keyed pack source (auth block in the file) needs the user's own credential for
                // that slot, not a lua.tools account: no key configured → the row shows locked.
                bool needsKey = p.Source.Auth is not null;
                bool locked = needsKey
                    && string.IsNullOrWhiteSpace(_secrets.KeyFor(p.Source.Auth!.KeyId));
                return new SourceCandidate(p.Source.Name, p.Source.DisplayName,
                    p.Has.Result == PackProbeResult.Found ? "available" : "unavailable",
                    needsKey, locked, Badge: p.Source.Badge, IsPack: true);
            })
            .ToList();
    }

    /// <summary>True when the row's source came from a pack file — fetched straight from the url it
    /// declares, so it never touches lua.tools and needs no lua.tools account.</summary>
    public bool IsPackSource(string name) =>
        _packs?.Sources.Any(x => x.Kind is not SourceKind.DepotManifest
            && string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase)) == true;

    /// <summary>Hubcap quota for the configured key — the real premium-row lock state plus the
    /// "12/25" badge numbers. Null when no key is set or the stats call failed.</summary>
    public async Task<HubcapStats?> GetHubcapQuotaAsync(CancellationToken ct = default)
    {
        string? key = _secrets.HubcapApiKey;
        if (string.IsNullOrEmpty(key)) return null;
        try { return await _hubcap.GetStatsAsync(key, ct); }
        catch { return null; }
    }

    /// <summary>The FastFetch pick. <paramref name="HubcapDirect"/> means "publish just the
    /// Hubcap row" (the plugin skips the picker); <paramref name="Quota"/> carries the badge
    /// numbers so the direct row shows "12/25" without a second stats round-trip.</summary>
    public sealed record FastPick(SourceCandidate Pick, bool HubcapDirect, HubcapStats? Quota);

    /// <summary>
    /// Hubcap-direct wins when it has the manifest AND the user's quota allows the request (a
    /// lua.tools source is never picked over Hubcap anyway). Quota exhausted or Hubcap missing
    /// → first non-premium downloadable candidate.
    /// </summary>
    public async Task<FastPick?> FastPickAsync(SourceResolution res, CancellationToken ct = default)
    {
        if (res.HubcapAvailable)
        {
            var stats = await GetHubcapQuotaAsync(ct);
            var hubcap = res.Rows.First(r => string.Equals(r.Name, HubcapSourceName));
            if (stats?.CanMakeRequests == true)
                return new FastPick(hubcap, HubcapDirect: true, stats);
            // Premium row is out of quota — it can never be the pick.
            var fallback = res.Rows.FirstOrDefault(c => c.Available && !c.NeedsKey);
            return fallback is null ? null : new FastPick(fallback, HubcapDirect: false, stats);
        }
        var pick = res.Rows.FirstOrDefault(c => c.CanDownload);
        return pick is null ? null : new FastPick(pick, HubcapDirect: false, null);
    }
}
