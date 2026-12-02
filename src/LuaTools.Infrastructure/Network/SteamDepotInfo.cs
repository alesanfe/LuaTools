using System.Collections.Concurrent;
using System.Net.Http;
using System.Text.Json;

using System.Globalization;
using LuaTools.Infrastructure.Time;
using LuaTools.Domain.Depots;
namespace LuaTools.Infrastructure.Network;

public sealed class SteamDepotInfo : IDisposable
{
    /// <summary>
    /// How long a FAILED lookup is remembered. Successes are kept for the whole session. Depot manifests
    /// don't move often enough to re-fetch per navigation, and <see cref="Invalidate"/> covers the case
    /// where they have. A failure is different: caching it forever meant one blip or one 15s timeout gave
    /// that game a permanent "couldn't load depot info", with no way back short of restarting the app.
    /// </summary>
    private static readonly TimeSpan FailureTtl = TimeSpan.FromSeconds(60);

    private readonly HttpClient _http;
    private readonly IClock _clock;
    private readonly ConcurrentDictionary<long, (AppDepotInfo? Info, DateTime At)> _cache = new(); // memory-only
    private readonly ConcurrentDictionary<long, Task<AppDepotInfo?>> _inFlight = new();

    public SteamDepotInfo() : this(AppHttp.SharedHandler) { }

    /// <summary>Test seam: swap in a stub handler so caching behaviour can be checked by counting the
    /// requests that actually go out, rather than by hitting the real API.</summary>
    internal SteamDepotInfo(HttpMessageHandler handler, IClock? clock = null)
    {
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
        _clock = clock ?? SystemClock.Instance;
        UtcNow = () => _clock.UtcNow.UtcDateTime;
    }

    /// <summary>Injectable clock so the failure TTL is testable without sleeping.</summary>
    internal Func<DateTime> UtcNow { get; init; }

    /// <summary>Fetch + parse the content depots (memory-cached, deduped). Null on failure.</summary>
    public Task<AppDepotInfo?> GetAsync(long appId, CancellationToken ct = default)
    {
        if (_cache.TryGetValue(appId, out var hit) &&
            (hit.Info is not null || UtcNow() - hit.At < FailureTtl))
            return Task.FromResult(hit.Info);

        var task = _inFlight.GetOrAdd(appId, id => FetchAsync(id, ct));

        // FetchAsync drops its own de-dupe entry in a finally, which is correct ONLY when it actually
        // suspends: GetOrAdd stores the task after the factory returns, so a fetch that completes
        // synchronously (a stubbed handler, a socket that had the response ready) runs that finally
        // before the entry exists, and the completed task then sits in _inFlight forever. Served in
        // place of every future fetch. Sweep it here, where the entry is known to be stored.
        if (task.IsCompleted) _inFlight.TryRemove(appId, out _);
        return task;
    }

    /// <summary>
    /// Forget this app so the next <see cref="GetAsync"/> re-fetches. This is what makes the Builds
    /// page's Refresh button actually refresh: without it, "Latest build on Steam" stayed frozen at
    /// whatever was fetched the first time that game was opened this session.
    /// </summary>
    public void Invalidate(long appId)
    {
        _cache.TryRemove(appId, out _);
        _inFlight.TryRemove(appId, out _); // a settled de-dupe entry would be re-served as if it were fresh
    }

    private async Task<AppDepotInfo?> FetchAsync(long appId, CancellationToken ct)
    {
        try
        {
            using var res = await _http.GetAsync($"https://api.steamcmd.net/v1/info/{appId}", ct).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode) return Cache(appId, null);

            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            if (!doc.RootElement.TryGetProperty("data", out var data) ||
                !data.TryGetProperty(appId.ToString(CultureInfo.InvariantCulture), out var app))
                return Cache(appId, null);

            var depots = ParseDepotMap(app);
            string? publicBuildId = ReadPublicBuildId(app);
            var dlcIds = ParseDlcIds(app);
            var launchExes = ParseLaunchExes(app);

            return Cache(appId, new AppDepotInfo(appId, depots, dlcIds, launchExes, publicBuildId));
        }
        catch (OperationCanceledException) { return null; } // don't poison the cache on cancel
        catch { return Cache(appId, null); }
        finally { _inFlight.TryRemove(appId, out _); }
    }

    // Numeric depot entries; "branches"/"baselanguages" and other non-numeric keys are skipped.
    private static List<ContentDepot> ParseDepotMap(JsonElement app)
    {
        var depots = new List<ContentDepot>();
        if (!app.TryGetProperty("depots", out var depotMap) || depotMap.ValueKind != JsonValueKind.Object)
            return depots;
#pragma warning disable IDISP004 // JsonElement enumerators are value-type no-op disposables; the parent JsonDocument is disposed
        foreach (var entry in depotMap.EnumerateObject())
#pragma warning restore IDISP004
        {
            if (!long.TryParse(entry.Name, CultureInfo.InvariantCulture, out long depotId)) continue;   // skip branches/baselanguages/etc.
            if (entry.Value.ValueKind != JsonValueKind.Object) continue;
            var v = entry.Value;

            // Shared redistributable (VC++, DirectX, …). Belongs to another app. Keep it, flagged,
            // AND keep the owning app id — the manifest can only be resolved from there.
            bool isShared = v.TryGetProperty("depotfromapp", out var fromEl);
            long? fromAppId = isShared && long.TryParse(fromEl.GetString(), CultureInfo.InvariantCulture, out long fa) ? fa : null;

            long? dlcAppId = v.TryGetProperty("dlcappid", out var dlcEl) && long.TryParse(dlcEl.GetString(), CultureInfo.InvariantCulture, out long dlc)
                ? dlc : null;

            string? os = null, lang = null;
            if (v.TryGetProperty("config", out var cfg) && cfg.ValueKind == JsonValueKind.Object)
            {
                if (cfg.TryGetProperty("oslist", out var osEl)) os = osEl.GetString();
                if (cfg.TryGetProperty("dlclanguage", out var lEl)) lang = lEl.GetString();
                else if (cfg.TryGetProperty("language", out var l2)) lang = l2.GetString();
            }

            depots.Add(new ContentDepot(depotId, ReadPublicSize(v), dlcAppId, isShared, os, lang,
                ReadPublicManifestId(v))
            { FromAppId = fromAppId });
        }
        return depots;
    }

    // The public branch's current build id lives alongside the numeric depot entries, under the
    // non-numeric "branches" key the depot loop above skips.
    private static string? ReadPublicBuildId(JsonElement app)
    {
        if (app.TryGetProperty("depots", out var dm) && dm.ValueKind == JsonValueKind.Object &&
            dm.TryGetProperty("branches", out var branches) &&
            branches.TryGetProperty("public", out var pubBranch) &&
            pubBranch.TryGetProperty("buildid", out var buildEl))
            return buildEl.ValueKind == JsonValueKind.String ? buildEl.GetString() : buildEl.ToString();
        return null;
    }

    // Full declared DLC list: includes store-only DLC with no depot of their own.
    private static List<long> ParseDlcIds(JsonElement app)
    {
        var dlcIds = new List<long>();
        if (app.TryGetProperty("extended", out var ext) &&
            ext.TryGetProperty("listofdlc", out var listEl) &&
            listEl.GetString() is { } csv)
        {
            foreach (var part in csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                if (long.TryParse(part, CultureInfo.InvariantCulture, out long id)) dlcIds.Add(id);
        }
        return dlcIds;
    }

    /// <summary>The manifest id (gid) the public branch currently ships for this depot, or null.</summary>
    private static string? ReadPublicManifestId(JsonElement depot)
    {
        if (depot.TryGetProperty("manifests", out var m) &&
            m.TryGetProperty("public", out var pub) &&
            pub.TryGetProperty("gid", out var gidEl))
            return gidEl.ValueKind == JsonValueKind.String ? gidEl.GetString() : gidEl.ToString();
        return null;
    }

    private static long ReadPublicSize(JsonElement depot)
    {
        if (depot.TryGetProperty("manifests", out var m) &&
            m.TryGetProperty("public", out var pub) &&
            pub.TryGetProperty("size", out var sizeEl) &&
            long.TryParse(sizeEl.GetString(), CultureInfo.InvariantCulture, out long size))
            return size;
        return 0;
    }

    /// <summary>
    /// The main Windows game executable(s) from config.launch. A launch entry qualifies when it targets
    /// Windows, has NO betakey (excludes dev/QA/Denuvo branch builds), and NO ownsdlc gate (excludes
    /// artbook/OST launchers). type=="default" entries are preferred and listed first. Returns relative
    /// paths (normalized to backslashes). Empty when the manifest has no usable launch config.
    /// </summary>
    private static IReadOnlyList<string> ParseLaunchExes(JsonElement app)
    {
        if (!app.TryGetProperty("config", out var cfg) || cfg.ValueKind != JsonValueKind.Object ||
            !cfg.TryGetProperty("launch", out var launch) || launch.ValueKind != JsonValueKind.Object)
            return [];

        var def = new List<string>();    // type == "default"
        var other = new List<string>();  // any other qualifying entry (older games omit type)
#pragma warning disable IDISP004 // JsonElement enumerators are value-type no-op disposables; the parent JsonDocument is disposed
        foreach (var (norm, isDefault) in launch.EnumerateObject()
#pragma warning restore IDISP004
            .Select(entry => ClassifyLaunchEntry(entry.Value))
            .Where(x => x.Norm is not null))
            (isDefault ? def : other).Add(norm!);
        // default entries first, de-duplicated, preserving order.
        return def.Concat(other).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    // One launch entry → (normalized exe path, isDefault). Norm null when the entry doesn't qualify
    // for auto-install on Windows: non-object, missing exe, non-windows oslist, betakey, or ownsdlc.
    private static (string? Norm, bool IsDefault) ClassifyLaunchEntry(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object) return (null, false);
        if (!e.TryGetProperty("executable", out var exeEl) || exeEl.GetString() is not { Length: > 0 } exe)
            return (null, false);

        bool isWindows = true, hasBeta = false, hasOwnsDlc = false;
        if (e.TryGetProperty("config", out var lc) && lc.ValueKind == JsonValueKind.Object)
        {
            if (lc.TryGetProperty("oslist", out var osEl) && osEl.GetString() is { } os)
                isWindows = os.Contains("windows", StringComparison.OrdinalIgnoreCase);
            hasBeta = lc.TryGetProperty("betakey", out var bk) && !string.IsNullOrWhiteSpace(bk.GetString());
            hasOwnsDlc = lc.TryGetProperty("ownsdlc", out _);
        }
        if (!isWindows || hasBeta || hasOwnsDlc) return (null, false);

        bool isDefault = e.TryGetProperty("type", out var tEl) &&
                         string.Equals(tEl.GetString(), "default", StringComparison.OrdinalIgnoreCase);
        return (exe.Replace('/', '\\'), isDefault);
    }

    private AppDepotInfo? Cache(long appId, AppDepotInfo? info)
    {
        _cache[appId] = (info, UtcNow());
        return info;
    }

    public void Dispose() => _http.Dispose();
}
