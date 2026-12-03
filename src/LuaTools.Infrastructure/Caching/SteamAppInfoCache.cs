using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using LuaTools.Domain;
using Microsoft.Extensions.Logging;
using System.Globalization;
using LuaTools.Infrastructure.Configuration;

namespace LuaTools.Infrastructure.Caching;

/// <summary>
/// Resolves Steam app name + header image by appid, cached to disk so each game is looked up once.
/// </summary>
public sealed class SteamAppInfoCache : IDisposable
{
    public void Dispose()
    {
        _http.Dispose();
        _rateGate.Dispose();
    }

    private static readonly string Dir =
        Path.Combine(Platform.AppData.Dir);
    // Full raw appdetails 'data' blob per appid: the single on-disk source of truth. Name + header image
    // (the fast in-RAM index below) are derived from these on demand; there is no separate appinfo.json.
    private static readonly string DetailsDir = Path.Combine(Dir, "details");

    // S6444: store-descriptor text is third-party input — bound the match.
    private static readonly Regex YearRegex = new(@"\b(?:19|20)\d{2}\b", RegexOptions.None, TimeSpan.FromMilliseconds(200));

    private readonly HttpClient _http = AppHttp.Create(TimeSpan.FromSeconds(15));
    // In-memory fast path for name/header-image. Populated by network resolves, and lazily rehydrated from
    // the /details blobs on a GetCached miss. A null value means "looked, no usable details" (negative
    // cache) so we don't re-read a missing/empty blob on every grid render.
    private readonly ConcurrentDictionary<long, SteamAppInfo?> _cache = new();

    // Sliding-window rate limiter. MEASURED (3 clean test rounds): appdetails allows ~200 requests in
    // a rolling ~200-second window per IP; exceeding it returns 429 (no Retry-After) until the oldest
    // request ages out (~200s). We burst up to MaxPerWindow, then pace at the window edge so we never
    // trip the 429. The window timestamps persist to cache.json so a restart resumes it (no fresh burst
    // into a still-counting window).
    private readonly CacheService _cache2;
    private readonly SemaphoreSlim _rateGate = new(1, 1);
    private readonly Queue<DateTime> _requestTimes = new();
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(200);
    private const int MaxPerWindow = 190; // small safety margin under the measured 200
    private DateTime _lastPersist = DateTime.MinValue;

    private readonly ILogger<SteamAppInfoCache> _log;
    private readonly IClock _clock;
    private readonly IFileSystem _fs;

    public SteamAppInfoCache(CacheService cache, ILogger<SteamAppInfoCache> log, IClock? clock = null, IFileSystem? fs = null)
    {
        _cache2 = cache;
        _log = log;
        _clock = clock ?? SystemClock.Instance;
        _fs = fs ?? PhysicalFileSystem.Instance;
        // Restore the rolling window from a previous run so we don't burst fresh into a counting window.
        var now = _clock.UtcNow.UtcDateTime;
        foreach (long ms in _cache2.GetSteamApiRequestTimes())
        {
            var t = DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime;
            if (now - t < Window) _requestTimes.Enqueue(t);
        }
    }

    /// <summary>
    /// Predictable CDN cover URL. Works for older and even delisted apps (assets stay on the CDN);
    /// some newer apps 404 here and fall back to the appdetails header_image.
    /// </summary>
    public static string GuessHeaderImageUrl(long appid) =>
        $"https://cdn.cloudflare.steamstatic.com/steam/apps/{appid}/header.jpg";

    /// <summary>Fast, synchronous name + header-image lookup for the UI hot path. Served from RAM; on a
    /// miss it lazily reads the app's /details blob (the source of truth) once, then memoizes the result
    /// (including a negative result, so a missing/empty blob isn't re-read on every render).</summary>
    public SteamAppInfo? GetCached(long appid)
    {
        if (_cache.TryGetValue(appid, out var info)) return info; // hit (may be a cached null)
        var fromDisk = ReadInfoFromDetails(_fs, appid);
        _cache[appid] = fromDisk; // memoize hit OR miss
        return fromDisk;
    }

    /// <summary>Derive name + header image from the cached /details blob, or null if it's absent, empty
    /// (the delisted "{}" marker), or unparseable.</summary>
    private static SteamAppInfo? ReadInfoFromDetails(IFileSystem fs, long appid)
    {
        try
        {
            if (!fs.FileExists(DetailsPath(appid))) return null;
            using var doc = JsonDocument.Parse(fs.ReadAllText(DetailsPath(appid)));
            var d = doc.RootElement;
            if (d.ValueKind != JsonValueKind.Object) return null;
            string? name = d.TryGetProperty("name", out var n) ? n.GetString() : null;
            if (string.IsNullOrWhiteSpace(name)) return null;
            string? image = d.TryGetProperty("header_image", out var img) ? img.GetString() : null;
            return new SteamAppInfo(name, image);
        }
        catch { return null; } // corrupt/partial blob → treat as not-cached
    }

    // ── appdetails response shape ────────────────────────────────────

    /// <summary>
    /// Pick out the appdetails entry that actually describes <paramref name="appid"/>.
    /// Null when no entry in the response can be PROVEN to be this app's.
    /// </summary>
    /// <remarks>
    /// appdetails used to be keyed by the appid you asked for. Since ~Sep 2026, any app that HAS child
    /// apps (a DLC, a soundtrack) comes back keyed by one of those CHILD ids instead: appids=500 answers
    /// under "1660740" ("Left 4 Dead - Uncensored", whose parent is 500 and which itself returns
    /// success:false when queried on its own). Measured the same way for 730→2678630, 620→323180,
    /// 220→323140, 243470→293061 and 1091500→2441600. Apps with no child apps (10, 240, 271590, 5080530)
    /// and EVERY success:false body are still keyed by the requested id. The inner data.steam_appid always
    /// echoes the id we asked for; it is the only trustworthy anchor left, and filters=basic changes none
    /// of this. Do not "simplify" the scan away.
    ///
    /// There is deliberately no "if the object has exactly one entry, take it" fallback. It would look
    /// like it fixes more cases, but its failure mode is silent and permanent: the wrong game's name,
    /// header image, genres and release date get written to details\&lt;appid&gt;.json, which is the single
    /// on-disk source of truth for this app from then on. Resolving nothing costs one wasted request and
    /// self-heals on the next ship; resolving the wrong game needs the user to find and delete their
    /// cache. Refuse rather than guess.
    ///
    /// Returns JsonElement? rather than throwing on purpose: GetProperty(appid) throwing
    /// KeyNotFoundException into a bare catch is exactly what made this bug invisible for so long.
    /// internal, not private, so the shape tolerance is unit-testable with no HTTP stub
    /// (InternalsVisibleTo LuaTools.Tests).
    /// </remarks>
    internal static JsonElement? FindAppDetailsEntry(JsonElement root, long appid)
    {
        if (root.ValueKind != JsonValueKind.Object) return null;

        // 1. The direct key. Still correct for childless apps, and the ONLY way a success:false body can
        //    ever be matched (it carries no "data" object to anchor on). Refused only if it DOES carry a
        //    data object and that object names some other app.
        if (root.TryGetProperty(appid.ToString(CultureInfo.InvariantCulture), out var direct) &&
            (!TryGetDataObject(direct, out var directData) || DataNamesApp(directData, appid)))
            return direct;

        // 2. Child-keyed shape: the key is a DLC/soundtrack id, so scan for the entry whose
        //    data.steam_appid is the app we actually asked for.
#pragma warning disable IDISP004 // JsonElement enumerators are value-type no-op disposables; the parent JsonDocument is disposed
        return root.EnumerateObject()
#pragma warning restore IDISP004
            .Where(prop => TryGetDataObject(prop.Value, out var data) && DataNamesApp(data, appid))
            .Select(prop => (JsonElement?)prop.Value)
            .FirstOrDefault();
    }

    /// <summary>The entry's "data" object, if it has one. A success:false entry does not.</summary>
    private static bool TryGetDataObject(JsonElement entry, out JsonElement data)
    {
        data = default;
        return entry.ValueKind == JsonValueKind.Object &&
               entry.TryGetProperty("data", out data) && data.ValueKind == JsonValueKind.Object;
    }

    /// <summary>True when this data blob's steam_appid is the app we asked for. A missing or non-numeric
    /// steam_appid counts as "not proven", so it is refused rather than assumed.</summary>
    private static bool DataNamesApp(JsonElement data, long appid) =>
        data.TryGetProperty("steam_appid", out var sa) && sa.ValueKind == JsonValueKind.Number &&
        sa.TryGetInt64(out long got) && got == appid;

    /// <summary>Fetch an app's name + header image from Steam (throttled, retries on 429/403). Null on
    /// failure. Pulls the FULL appdetails payload and caches the whole blob (for filters). Name/header
    /// are derived from it, so each app is only ever fetched once.</summary>
    public async Task<SteamAppInfo?> ResolveAsync(long appid, CancellationToken ct = default)
    {
        if (_cache.TryGetValue(appid, out var cached)) return cached;

        // cc=us so region-blocked games (e.g. titles banned in the user's country) still resolve.
        // This is metadata only, not purchasing, so a neutral region is correct.
        var url = $"https://store.steampowered.com/api/appdetails?appids={appid}&cc=us&l=english";

        const int maxAttempts = 3; // initial + 2 retries
        for (int attempt = 0; attempt < maxAttempts; attempt++)
        {
            await ThrottleAsync(ct).ConfigureAwait(false);
            try
            {
                using var res = await _http.GetAsync(url, ct).ConfigureAwait(false);
                if (res.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.Forbidden)
                {
                    if (attempt < maxAttempts - 1) { await Task.Delay(TimeSpan.FromSeconds(4 * (attempt + 1)), ct).ConfigureAwait(false); continue; }
                    return null;
                }
                if (!res.IsSuccessStatusCode) return null;

                using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                if (FindAppDetailsEntry(doc.RootElement, appid) is not { } entry)
                {
                    // Steam changed the response shape again. Resolve nothing, cache nothing — a null
                    // here already means "couldn't resolve right now" to every caller.
                    LogUnresolvableOnce(appid);
                    return null;
                }

                // success:false carries no "data" at all, and a success:true with no usable data object
                // is just as empty. Either way Steam has nothing for this app.
                if (!entry.TryGetProperty("success", out var okEl) || okEl.ValueKind != JsonValueKind.True ||
                    !entry.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
                {
                    // Delisted/unavailable → no details to cache for filters; mark so backfill skips it.
                    _ = SaveFullDetailsAsync(_fs, appid, "{}");
                    return null;
                }

                string? name = data.TryGetProperty("name", out var nameEl) ? nameEl.GetString() : null;
                if (string.IsNullOrWhiteSpace(name)) return null;

                string? image = data.TryGetProperty("header_image", out var img) ? img.GetString() : null;
                var info = new SteamAppInfo(name, image);
                _cache[appid] = info; // warm the session RAM index

                // Persist the whole 'data' blob (this is the full payload). The single on-disk source of
                // truth; name + header image are re-derived from it (no separate appinfo.json).
                _ = SaveFullDetailsAsync(_fs, appid, data.GetRawText());
                return info;
            }
            catch (OperationCanceledException) { return null; }
            catch { return null; } // offline / unknown appid / parse error
        }
        return null;
    }

    // ── Full details (for filters) ───────────────────────────────────

    /// <summary>True if the full raw appdetails blob is already cached on disk for this appid.</summary>
    public static bool HasFullDetails(long appid, IFileSystem? fs = null) =>
        (fs ?? PhysicalFileSystem.Instance).FileExists(DetailsPath(appid));

    /// <summary>Read the cached full appdetails 'data' JSON for this appid, or null if not cached.</summary>
    public static string? GetFullDetails(long appid, IFileSystem? fs = null)
    {
        fs ??= PhysicalFileSystem.Instance;
        try { return HasFullDetails(appid, fs) ? fs.ReadAllText(DetailsPath(appid)) : null; }
        catch { return null; }
    }

    /// <summary>Parse the cached full blob into the fields the Manage filters use. Null if not cached
    /// yet (the caller treats that as "details loading"). Memoized so repeated filters don't re-parse.</summary>
    public AppFilterData? GetFilterData(long appid)
    {
        if (_filterCache.TryGetValue(appid, out var memo)) return memo;
        string? raw = GetFullDetails(appid, _fs);
        if (raw is null) return null;

        try
        {
            using var doc = JsonDocument.Parse(raw);
            var d = doc.RootElement;

            string? type = d.TryGetProperty("type", out var t) ? t.GetString() : null;
            var genres = ParseGenres(d);
            var (win, mac, lin) = ParsePlatforms(d);
            var (year, releaseDate, releaseDateText) = ParseReleaseDate(d);
            bool isFree = d.TryGetProperty("is_free", out var f) && f.ValueKind == JsonValueKind.True;
            int? meta = ParseMetacriticScore(d);
            long? reviews = ParseRecommendationsTotal(d);
            bool isAdult = ParseIsAdult(d);

            var result = new AppFilterData(type, genres, win, mac, lin, year, releaseDate, releaseDateText, isFree, meta, reviews, isAdult);
            _filterCache[appid] = result;
            return result;
        }
        catch
        {
            return null; // malformed cache entry → treat as not-yet-available
        }
    }

    /// <summary>The genres array ({ description } objects), in declared order. Empty when absent.</summary>
    private static List<string> ParseGenres(JsonElement d)
    {
        var genres = new List<string>();
        if (d.TryGetProperty("genres", out var g) && g.ValueKind == JsonValueKind.Array)
#pragma warning disable IDISP004 // JsonElement enumerators are value-type no-op disposables; the parent JsonDocument is disposed
            foreach (var item in g.EnumerateArray())
#pragma warning restore IDISP004
                if (item.TryGetProperty("description", out var desc) && desc.GetString() is { } s)
                    genres.Add(s);
        return genres;
    }

    /// <summary>The platforms booleans (windows/mac/linux); each false when the flag is absent.</summary>
    private static (bool Win, bool Mac, bool Lin) ParsePlatforms(JsonElement d)
    {
        bool win = false, mac = false, lin = false;
        if (d.TryGetProperty("platforms", out var p) && p.ValueKind == JsonValueKind.Object)
        {
            win = p.TryGetProperty("windows", out var w) && w.ValueKind == JsonValueKind.True;
            mac = p.TryGetProperty("mac", out var m) && m.ValueKind == JsonValueKind.True;
            lin = p.TryGetProperty("linux", out var l) && l.ValueKind == JsonValueKind.True;
        }
        return (win, mac, lin);
    }

    /// <summary>release_date.date → (year, sortable date, display text).</summary>
    private static (int? Year, DateTime? ReleaseDate, string? ReleaseDateText) ParseReleaseDate(JsonElement d)
    {
        int? year = null;
        DateTime? releaseDate = null;
        string? releaseDateText = null;
        if (d.TryGetProperty("release_date", out var rd) && rd.TryGetProperty("date", out var dateEl) &&
            dateEl.GetString() is { } ds)
        {
            releaseDateText = string.IsNullOrWhiteSpace(ds) ? null : ds.Trim();
            // Steam dates come in regional formats like "24 Feb, 2022", "Feb 24, 2022", or just
            // "2022" / "Q1 2022" / "Coming soon". Try a full parse first (for accurate sorting);
            // always fall back to a 4-digit year (for the Year filter dropdown).
            if (DateTime.TryParse(ds, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out var parsed))
            {
                releaseDate = parsed;
                year = parsed.Year;
            }
            else
            {
                var m = YearRegex.Match(ds); // pull a 4-digit year from "Q1 2022" etc.
                if (m.Success && int.TryParse(m.Value, CultureInfo.InvariantCulture, out int y))
                {
                    year = y;
                    releaseDate = new DateTime(y, 1, 1, 0, 0, 0, DateTimeKind.Unspecified); // year-only → sort as Jan 1 of that year
                }
            }
        }
        return (year, releaseDate, releaseDateText);
    }

    /// <summary>metacritic.score, or null when absent/unparseable.</summary>
    private static int? ParseMetacriticScore(JsonElement d)
    {
        int? meta = null;
        if (d.TryGetProperty("metacritic", out var mc) && mc.TryGetProperty("score", out var sc) &&
            sc.TryGetInt32(out int score)) meta = score;
        return meta;
    }

    /// <summary>recommendations.total, or null when absent/unparseable.</summary>
    private static long? ParseRecommendationsTotal(JsonElement d)
    {
        long? reviews = null;
        if (d.TryGetProperty("recommendations", out var rec) && rec.TryGetProperty("total", out var tot) &&
            tot.TryGetInt64(out long rv)) reviews = rv;
        return reviews;
    }

    /// <summary>Adult content via Steam's official content_descriptors taxonomy (region-independent).
    /// Only the genuinely-adult tier counts: id 3 = "Adult Only Sexual Content", 4 = "Frequent
    /// Nudity or Sexual Content". We deliberately EXCLUDE id 1 ("Some Nudity or Sexual Content")
    /// because that's the mainstream-M tier. It flags AAA games like Ghost of Tsushima / Ready or
    /// Not that aren't "adult". (id 2 = violence/gore, 5 = general mature also excluded.) Absent → non-adult.</summary>
    private static bool ParseIsAdult(JsonElement d)
    {
        bool isAdult = false;
        if (d.TryGetProperty("content_descriptors", out var cd) &&
            cd.TryGetProperty("ids", out var ids) && ids.ValueKind == JsonValueKind.Array)
#pragma warning disable IDISP004 // JsonElement enumerators are value-type no-op disposables; the parent JsonDocument is disposed
            isAdult = ids.EnumerateArray().Any(e => e.TryGetInt32(out int id) && (id is 3 or 4));
#pragma warning restore IDISP004
        return isAdult;
    }

    private readonly ConcurrentDictionary<long, AppFilterData> _filterCache = new();
    private readonly ConcurrentDictionary<long, AppOverview> _overviewCache = new();

    // Appids whose appdetails entry we could not identify at all this session. Used ONLY to keep the log
    // to one line per app — deliberately nothing is persisted for them (see FindAppDetailsEntry: a "{}"
    // marker here would permanently poison a perfectly good game's cache just to save a few requests).
    private readonly ConcurrentDictionary<long, byte> _unresolvable = new();

    /// <summary>Report, once per app per session, that no entry in the response could be proven to be
    /// this app's. In normal operation this never fires; if it starts firing, Steam changed the response
    /// shape again and <see cref="FindAppDetailsEntry"/> needs another case.</summary>
    private void LogUnresolvableOnce(long appid)
    {
        if (_unresolvable.TryAdd(appid, 0))
            _log.LogWarning("appdetails: no entry with steam_appid={AppId} in the response — Steam's " +
                            "response shape changed again. Nothing cached for this app.", appid);
    }

    /// <summary>
    /// Blurb + studio + genres from the cached blob, for the Manage flyout. Null when the app has no
    /// cached details yet, or the blob is the "{}" delisted marker. The caller collapses the section
    /// rather than rendering an empty shell.
    /// </summary>
    public AppOverview? GetOverview(long appid)
    {
        if (_overviewCache.TryGetValue(appid, out var memo)) return memo;

        string? raw = GetFullDetails(appid, _fs);
        if (string.IsNullOrWhiteSpace(raw) || string.Equals(raw, "{}")) return null;

        try
        {
            using var doc = JsonDocument.Parse(raw);
            var d = doc.RootElement;

            // Steam's short_description carries no HTML tags but DOES carry entities in ~6% of apps
            // ("management &amp; tycoon game"). Undecoded, that renders literally on screen.
            string? blurb = d.TryGetProperty("short_description", out var sd) ? sd.GetString() : null;
            if (!string.IsNullOrWhiteSpace(blurb)) blurb = WebUtility.HtmlDecode(blurb).Trim();

            var overview = new AppOverview(
                string.IsNullOrWhiteSpace(blurb) ? null : blurb,
                ReadStringArray(d, "developers"),   // occasionally more than one studio
                ReadStringArray(d, "publishers"),
                ReadDescriptions(d, "genres"));

            _overviewCache[appid] = overview;
            return overview;
        }
        catch
        {
            return null; // malformed cache entry → treat as not-yet-available
        }
    }

    /// <summary>Read a JSON array of plain strings (developers / publishers), decoding entities.</summary>
    private static List<string> ReadStringArray(JsonElement d, string property)
    {
        var list = new List<string>();
        if (d.TryGetProperty(property, out var arr) && arr.ValueKind == JsonValueKind.Array)
#pragma warning disable IDISP004 // JsonElement enumerators are value-type no-op disposables; the parent JsonDocument is disposed
            foreach (var item in arr.EnumerateArray())
#pragma warning restore IDISP004
                if (item.GetString() is { } s && !string.IsNullOrWhiteSpace(s))
                    list.Add(WebUtility.HtmlDecode(s).Trim());
        return list;
    }

    /// <summary>Read an array of { description } objects (genres / categories).</summary>
    private static List<string> ReadDescriptions(JsonElement d, string property)
    {
        var list = new List<string>();
        if (d.TryGetProperty(property, out var arr) && arr.ValueKind == JsonValueKind.Array)
#pragma warning disable IDISP004 // JsonElement enumerators are value-type no-op disposables; the parent JsonDocument is disposed
            foreach (var item in arr.EnumerateArray())
#pragma warning restore IDISP004
                if (item.TryGetProperty("description", out var desc) && desc.GetString() is { } s)
                    list.Add(WebUtility.HtmlDecode(s).Trim());
        return list;
    }

    /// <summary>price_overview as (final formatted, initial formatted, discount %) — the initial
    /// price only matters when there's a discount, but the caller applies that rule.</summary>
    private static (string? Final, string? Initial, int Discount) ReadPrice(JsonElement d)
    {
        if (!d.TryGetProperty("price_overview", out var po) || po.ValueKind != JsonValueKind.Object)
            return (null, null, 0);
        string? final = po.TryGetProperty("final_formatted", out var pf) ? pf.GetString() : null;
        string? initial = po.TryGetProperty("initial_formatted", out var pi) ? pi.GetString() : null;
        int discount = po.TryGetProperty("discount_percent", out var pd) && pd.TryGetInt32(out int dp) ? dp : 0;
        return (final, initial, discount);
    }

    /// <summary>First few screenshot thumbnails from the blob's screenshots array — capped at 5,
    /// they are only a visual strip on the Add card, not a gallery.</summary>
    private static List<string> ReadScreenshots(JsonElement d)
    {
        var list = new List<string>();
        if (!d.TryGetProperty("screenshots", out var arr) || arr.ValueKind != JsonValueKind.Array) return list;
#pragma warning disable IDISP004 // JsonElement enumerators are value-type no-op disposables; the parent JsonDocument is disposed
        foreach (var item in arr.EnumerateArray())
#pragma warning restore IDISP004
        {
            if (list.Count >= 5) break;
            if (item.TryGetProperty("path_thumbnail", out var th) && th.GetString() is { } url
                && url.StartsWith("https://", StringComparison.Ordinal))
                list.Add(url);
        }
        return list;
    }

    /// <summary>Fetch (if needed) + build the app's <see cref="GameDetails"/> straight from Steam's
    /// appdetails. Replacing the old lua.tools/api/steam/details proxy, which was just this endpoint with
    /// 7 fields mapped. Interactive priority (beats the Manage backfill). Null if delisted/unavailable.</summary>
    public async Task<GameDetails?> ResolveGameDetailsAsync(long appid, CancellationToken ct = default)
    {
        await EnsureFullDetailsAsync(appid, ct).ConfigureAwait(false); // interactive priority; caches the blob to details\<appid>.json
        return GetGameDetails(appid);
    }

    /// <summary>Build <see cref="GameDetails"/> from the cached Steam appdetails blob (same field mapping
    /// the lua.tools proxy did). Null if not cached, delisted ("{}"), or nameless.</summary>
    public GameDetails? GetGameDetails(long appid)
    {
        string? raw = GetFullDetails(appid, _fs);
        if (string.IsNullOrWhiteSpace(raw) || string.Equals(raw, "{}")) return null;
        try
        {
            using var doc = JsonDocument.Parse(raw);
            var d = doc.RootElement;
            string? name = d.TryGetProperty("name", out var n) ? n.GetString() : null;
            if (string.IsNullOrWhiteSpace(name)) return null;

            var genres = new List<string>();
            if (d.TryGetProperty("genres", out var g) && g.ValueKind == JsonValueKind.Array)
#pragma warning disable IDISP004 // JsonElement enumerators are value-type no-op disposables; the parent JsonDocument is disposed
                foreach (var it in g.EnumerateArray())
#pragma warning restore IDISP004
                    if (it.TryGetProperty("description", out var de) && de.GetString() is { } s) genres.Add(s);

            // For DLC, Steam returns the parent game under "fullgame" (appid may be string or number).
            string? baseApp = null;
            if (d.TryGetProperty("fullgame", out var fg) && fg.ValueKind == JsonValueKind.Object
                && fg.TryGetProperty("appid", out var fa))
                baseApp = fa.ValueKind == JsonValueKind.String ? fa.GetString() : fa.GetRawText();

            string? blurb = d.TryGetProperty("short_description", out var sd) ? sd.GetString() : null;
            if (!string.IsNullOrWhiteSpace(blurb)) blurb = WebUtility.HtmlDecode(blurb).Trim();

            var (priceText, initialPriceText, discount) = ReadPrice(d);

            return new GameDetails
            {
                Name = name,
                AppId = d.TryGetProperty("steam_appid", out var sa) && sa.TryGetInt64(out var said) ? said : appid,
                Type = d.TryGetProperty("type", out var t) ? t.GetString() ?? "" : "",
                BaseAppId = baseApp,
                Genres = genres,
                HeaderImage = d.TryGetProperty("header_image", out var hi) ? hi.GetString() : null,
                ReleaseDate = d.TryGetProperty("release_date", out var rd)
                    && rd.TryGetProperty("date", out var dt) ? dt.GetString() : null,
                ShortDescription = string.IsNullOrWhiteSpace(blurb) ? null : blurb,
                Developers = ReadStringArray(d, "developers"),
                Publishers = ReadStringArray(d, "publishers"),
                PriceText = priceText,
                InitialPriceText = discount > 0 ? initialPriceText : null, // only meaningful when discounted
                DiscountPercent = discount,
                IsFree = d.TryGetProperty("is_free", out var fr) && fr.ValueKind == JsonValueKind.True,
                Metacritic = d.TryGetProperty("metacritic", out var mc) && mc.ValueKind == JsonValueKind.Object
                    && mc.TryGetProperty("score", out var ms) && ms.TryGetInt32(out int msv) ? msv : null,
                RecommendationsTotal = d.TryGetProperty("recommendations", out var rec)
                    && rec.ValueKind == JsonValueKind.Object
                    && rec.TryGetProperty("total", out var rt) && rt.TryGetInt64(out long rtv) ? rtv : null,
                Categories = ReadDescriptions(d, "categories"),
                DlcCount = d.TryGetProperty("dlc", out var dl) && dl.ValueKind == JsonValueKind.Array
                    ? dl.GetArrayLength() : 0,
                Screenshots = ReadScreenshots(d),
            };
        }
        catch { return null; }
    }

    /// <summary>
    /// Fetch + cache the FULL appdetails blob (no filters=basic) for a single appid, if not already
    /// cached. Throttled + retried like ResolveAsync. Returns true if the full blob is now on disk.
    /// Used by the background backfill so filters eventually have complete data.
    /// </summary>
    public async Task<bool> EnsureFullDetailsAsync(long appid, CancellationToken ct = default, bool background = false)
    {
        if (HasFullDetails(appid, _fs)) return true;

        // cc=us so region-blocked games (e.g. titles banned in the user's country) still resolve.
        // This is metadata only, not purchasing, so a neutral region is correct.
        var url = $"https://store.steampowered.com/api/appdetails?appids={appid}&cc=us&l=english";
        const int maxAttempts = 3;
        for (int attempt = 0; attempt < maxAttempts; attempt++)
        {
            await ThrottleAsync(ct, background).ConfigureAwait(false);
            try
            {
                using var res = await _http.GetAsync(url, ct).ConfigureAwait(false);
                if (res.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.Forbidden)
                {
                    if (attempt < maxAttempts - 1) { await Task.Delay(TimeSpan.FromSeconds(4 * (attempt + 1)), ct).ConfigureAwait(false); continue; }
                    return false;
                }
                if (!res.IsSuccessStatusCode) return false;

                using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                if (FindAppDetailsEntry(doc.RootElement, appid) is not { } entry)
                {
                    // Nothing landed on disk, so say so. Deliberately NOT the "{}" marker: that is
                    // permanent (HasFullDetails would return true forever, so nothing ever re-fetches),
                    // and poisoning a healthy game's cache is far worse than a few retried requests.
                    LogUnresolvableOnce(appid);
                    return false;
                }

                if (!entry.TryGetProperty("success", out var okEl) || okEl.ValueKind != JsonValueKind.True ||
                    !entry.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
                {
                    // Delisted / unavailable even in a neutral region → won't ever resolve. Cache an
                    // empty marker so backfill stops retrying and it's not counted as "still fetching".
                    await SaveFullDetailsAsync(_fs, appid, "{}").ConfigureAwait(false);
                    return true;
                }

                await SaveFullDetailsAsync(_fs, appid, data.GetRawText()).ConfigureAwait(false);

                // Opportunistically warm the session RAM index too if it's missing.
                if (!_cache.ContainsKey(appid) && data.TryGetProperty("name", out var n) && n.GetString() is { } nm && nm.Length > 0)
                {
                    string? image = data.TryGetProperty("header_image", out var img) ? img.GetString() : null;
                    _cache[appid] = new SteamAppInfo(nm, image);
                }
                return true;
            }
            catch (OperationCanceledException) { return false; }
            catch { return false; }
        }
        return false;
    }

    /// <summary>
    /// Background backfill: for each appid missing the full blob, fetch it gently. Lower priority than
    /// on-demand lookups (they share the throttle; UI bursts win because they run first). Stops on
    /// cancellation. Caller passes the library appids (most-relevant first). <paramref name="onProgress"/>
    /// fires after each fetch so the UI can fill in dropdowns/counts live.
    /// </summary>
    public async Task BackfillFullDetailsAsync(IEnumerable<long> appids, Action? onProgress = null, CancellationToken ct = default)
    {
        foreach (long appid in appids)
        {
            if (ct.IsCancellationRequested) return;
            if (HasFullDetails(appid, _fs)) continue;
            await EnsureFullDetailsAsync(appid, ct, background: true).ConfigureAwait(false); // yields to interactive Add/tile lookups
            onProgress?.Invoke();
            // Small gap so backfill stays a trickle and yields to interactive lookups.
            try { await Task.Delay(TimeSpan.FromMilliseconds(750), ct).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
        }
    }

    private static string DetailsPath(long appid) => Path.Combine(DetailsDir, $"{appid}.json");

    private static async Task SaveFullDetailsAsync(IFileSystem fs, long appid, string rawJson)
    {
        try
        {
            fs.CreateDirectory(DetailsDir);
            await fs.WriteAllTextAsync(DetailsPath(appid), rawJson).ConfigureAwait(false);
        }
        catch { /* best effort */ }
    }

    // >0 while an interactive (non-background) throttle acquisition is queued. Background work (the Manage
    // backfill) steps aside for these, so Add-page/tile lookups always get the next slot ahead of it.
    private int _interactiveWaiting;

    /// <summary>Burst up to MaxPerWindow, then pace at the edge of the window (never trips 429). Interactive
    /// callers (default) take priority; <paramref name="background"/> callers yield the next slot, and the
    /// gate during a cap-wait. To any waiting interactive request.</summary>
    private async Task ThrottleAsync(CancellationToken ct, bool background = false)
    {
        if (!background) Interlocked.Increment(ref _interactiveWaiting);
        try
        {
            await _rateGate.WaitAsync(ct).ConfigureAwait(false);
            bool held = true;
            try
            {
                while (true)
                {
                    // Background work releases the gate and waits while any interactive request is queued,
                    // so the interactive one acquires the gate + next slot first.
                    if (background && Volatile.Read(ref _interactiveWaiting) > 0)
                    {
                        _rateGate.Release();
#pragma warning disable S1854 // read by finally on the exception path (prevents double-release)
                        held = false;
#pragma warning restore S1854
                        await Task.Delay(50, ct).ConfigureAwait(false);
                        await _rateGate.WaitAsync(ct).ConfigureAwait(false); held = true;
                        continue;
                    }

                    var now = _clock.UtcNow.UtcDateTime;
                    while (_requestTimes.Count > 0 && now - _requestTimes.Peek() > Window)
                        _requestTimes.Dequeue();

                    if (_requestTimes.Count < MaxPerWindow)
                    {
                        _requestTimes.Enqueue(now);
                        PersistWindow(now);
                        return;
                    }

                    // At the cap: release the gate (so a higher-priority request can proceed), wait for the
                    // oldest to age out, then re-acquire and re-check.
                    var wait = _requestTimes.Peek() + Window - now;
                    _rateGate.Release();
#pragma warning disable S1854 // read by finally on the exception path (prevents double-release)
                    held = false;
#pragma warning restore S1854
                    await Task.Delay(wait > TimeSpan.Zero ? wait : TimeSpan.FromMilliseconds(100), ct).ConfigureAwait(false);
                    await _rateGate.WaitAsync(ct).ConfigureAwait(false); held = true;
                }
            }
            finally { if (held) _rateGate.Release(); }
        }
        finally
        {
            if (!background) Interlocked.Decrement(ref _interactiveWaiting);
        }
    }

    /// <summary>Persist the current rolling window to cache.json (throttled to ~5s so we don't thrash
    /// the file on every request). Called under the rate gate, so the queue is stable here.</summary>
    private void PersistWindow(DateTime now)
    {
        if (now - _lastPersist < TimeSpan.FromSeconds(5)) return;
        _lastPersist = now;
        var times = _requestTimes.Select(t => new DateTimeOffset(t, TimeSpan.Zero).ToUnixTimeMilliseconds());
        _cache2.SaveSteamApiRequestTimes(times);
    }

    // ── CACHE-001 admin surface ────────────────────────────────────
    public static CacheStats GetAdminStats(IFileSystem? fs = null)
    {
        fs ??= PhysicalFileSystem.Instance;
        try
        {
            if (!fs.DirectoryExists(DetailsDir)) return new(0, 0, null);
            var files = fs.EnumerateFiles(DetailsDir, "*.json").ToList();
            return new(files.Count, files.Sum(f => fs.GetFileLength(f)), null);
        }
        catch { return new(0, 0, null); }
    }

    /// <summary>Drop every cached detail blob AND the in-memory memo (negatives included). Other
    /// caches are untouched — CACHE-001: each cache clears independently.</summary>
    public void ClearAll()
    {
        _cache.Clear();
        try
        {
            if (_fs.DirectoryExists(DetailsDir))
                foreach (string f in _fs.EnumerateFiles(DetailsDir, "*.json"))
                    try { _fs.DeleteFile(f); } catch { /* a locked file is skipped — purge continues */ }
        }
        catch { /* cache purge is best-effort — leftover blobs get re-downloaded eventually */ }
    }
}
