using System.IO;
using System.Net;
using System.Net.Http;
using Xunit;

namespace LuaTools.Tests;

/// <summary>
/// The three keyless fallbacks that remove live backend dependencies: ETag-cached GitHub API reads
/// (a 304 costs no quota), atom-based tag detection, steamcmd-derived DLC depot info, and the
/// negative cache surviving restarts.
/// </summary>
public class BackendDecouplingTests
{
    private static string TmpFile(string name) =>
        Path.Combine(Path.GetTempPath(), $"lt-dec-{Guid.NewGuid():N}-{name}");

    // ── releases.atom tag extraction ──────────────────────────────────

    [Fact]
    public void FirstAtomTag_Extracts_TheNewestEntryTag()
    {
        const string atom = """
            <?xml version="1.0" encoding="UTF-8"?>
            <feed xmlns="http://www.w3.org/2005/Atom">
              <entry>
                <id>tag:github.com,2008:Repository/78192596/v3.1.0.5</id>
                <updated>2025-11-04T00:00:00Z</updated>
                <title>v3.1.0.5</title>
              </entry>
              <entry>
                <id>tag:github.com,2008:Repository/78192596/v3.1.0.4</id>
              </entry>
            </feed>
            """;

        Assert.Equal("v3.1.0.5", GithubProxy.FirstAtomTag(atom));
    }

    [Fact]
    public void FirstAtomTag_Keeps_SlashesInsideTheTag()
    {
        const string atom = "<feed><entry><id>tag:github.com,2008:Repository/123/release/2026.01</id></entry></feed>";

        Assert.Equal("release/2026.01", GithubProxy.FirstAtomTag(atom));
    }

    [Fact]
    public void FirstAtomTag_Null_WhenNoEntry()
    {
        Assert.Null(GithubProxy.FirstAtomTag("<feed></feed>"));
        Assert.Null(GithubProxy.FirstAtomTag("not xml at all"));
    }

    // ── ETag cache ────────────────────────────────────────────────────

    [Fact]
    public void EtagCache_Put_ThenGet_ReturnsValidatorAndBody()
    {
        var path = TmpFile("etag.json");
        var cache = new GithubEtagCache(path);

        Assert.Null(cache.TryGet("https://api.github.com/repos/a/b/releases/latest"));
        cache.Put("https://api.github.com/repos/a/b/releases/latest", "\"v1\"", "{\"tag_name\":\"1\"}");

        var hit = cache.TryGet("https://api.github.com/repos/a/b/releases/latest");
        Assert.NotNull(hit);
        Assert.Equal("\"v1\"", hit.Value.Etag);
        Assert.Equal("{\"tag_name\":\"1\"}", hit.Value.Body);
    }

    [Fact]
    public void EtagCache_Survives_ARestart()
    {
        var path = TmpFile("etag.json");
        new GithubEtagCache(path).Put("u", "\"e\"", "body");

        var reloaded = new GithubEtagCache(path);
        var hit = reloaded.TryGet("u");

        Assert.NotNull(hit);
        Assert.Equal("\"e\"", hit.Value.Etag);
        Assert.Equal("body", hit.Value.Body);
    }

    [Fact]
    public void EtagCache_Invalidate_DropsTheEntry()
    {
        var path = TmpFile("etag.json");
        var cache = new GithubEtagCache(path);
        cache.Put("u", "\"e\"", "body");

        cache.Invalidate("u");

        Assert.Null(cache.TryGet("u"));
        Assert.Null(new GithubEtagCache(path).TryGet("u")); // persisted drop, not just memory
    }

    // ── Persistent negative cache ─────────────────────────────────────

    [Fact]
    public void NegCache_Persists_AcrossInstances()
    {
        var now = DateTimeOffset.UtcNow;
        var path = TmpFile("neg.json");
        new NegativeCacheService(() => now, null, path).RecordNotFound("https://x/y");

        var reloaded = new NegativeCacheService(() => now, null, path);
        Assert.True(reloaded.IsNegated("https://x/y"));
    }

    [Fact]
    public void NegCache_Drops_EntriesAlreadyExpiredAtLoad()
    {
        var now = DateTimeOffset.UtcNow;
        var path = TmpFile("neg.json");
        new NegativeCacheService(() => now, null, path).RecordNotFound("https://x/y");

        // 11 min later: past the 10-minute 404 TTL → the reload does not resurrect it.
        var later = new NegativeCacheService(() => now.AddMinutes(11), null, path);
        Assert.False(later.IsNegated("https://x/y"));
    }

    [Fact]
    public void NegCache_RateLimited_Roundtrips()
    {
        var now = DateTimeOffset.UtcNow;
        var path = TmpFile("neg.json");
        new NegativeCacheService(() => now, null, path).RecordRateLimited("u", TimeSpan.FromMinutes(20));

        var reloaded = new NegativeCacheService(() => now.AddMinutes(15), null, path);
        Assert.True(reloaded.IsNegated("u")); // inside the 20-min Retry-After window

        var past = new NegativeCacheService(() => now.AddMinutes(25), null, path);
        Assert.False(past.IsNegated("u"));
    }

    // ── Local DLC depot info ──────────────────────────────────────────

    [Fact]
    public void BuildLocalDlcInfo_Included_WhenTheBaseShipsTheDepot()
    {
        var baseApp = new AppDepotInfo(100,
        [
            new ContentDepot(101, 0, null, false, null, null),       // the base's own depot
            new ContentDepot(202, 0, 777, false, "windows", "english"), // tagged dlcappid=777
        ], [], []);
        var dlcApp = new AppDepotInfo(777, [new ContentDepot(202, 0, 777, false, null, null)], [], []);

        var info = LuaToolsApiClient.BuildLocalDlcInfo(777, "My DLC", dlcApp, baseApp);

        Assert.NotNull(info);
        Assert.Equal("777", info.AppId);
        Assert.Equal("My DLC", info.Name);
        var d = Assert.Single(info.Depots); // the shared depot appears once — included wins
        Assert.True(d.Included);
        Assert.Equal("202", d.DepotId);
        Assert.Equal("english", d.Language); // the base row's dlclanguage is kept
        Assert.Equal("windows", d.OsList);
        Assert.Equal(1, info.HaveCount);
        Assert.Equal(0, info.MissingCount);
    }

    [Fact]
    public void BuildLocalDlcInfo_Missing_WhenTheDepotOnlyExistsUnderTheDlcApp()
    {
        var baseApp = new AppDepotInfo(100, [new ContentDepot(101, 0, null, false, null, null)], [], []);
        var dlcApp = new AppDepotInfo(777,
        [
            new ContentDepot(301, 0, null, false, null, "french"),
            new ContentDepot(302, 0, null, true, null, null), // shared redist — lives under FromAppId, excluded
        ], [], []);

        var info = LuaToolsApiClient.BuildLocalDlcInfo(777, null, dlcApp, baseApp);

        Assert.NotNull(info);
        var d = Assert.Single(info.Depots);
        Assert.False(d.Included);
        Assert.Equal("301", d.DepotId);
        Assert.Equal("french", d.Language);
        Assert.Equal(0, info.HaveCount);
        Assert.Equal(1, info.MissingCount);
    }

    [Fact]
    public void BuildLocalDlcInfo_Null_WhenNothingIsKnown()
    {
        Assert.Null(LuaToolsApiClient.BuildLocalDlcInfo(777, null, null, null));

        var empty = new AppDepotInfo(777, [], [], []);
        Assert.Null(LuaToolsApiClient.BuildLocalDlcInfo(777, null, empty, empty));
    }

    // ── Local usage counter (replaces user_downloads for guests) ────

    private sealed class FrozenClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset UtcNow { get; set; } = now;
        public DateTimeOffset Now => UtcNow.ToLocalTime();
    }

    [Fact]
    public void LocalUsage_Counts_AndPersists_AcrossInstances()
    {
        var path = TmpFile("usage.json");
        var clock = new FrozenClock(DateTimeOffset.UtcNow);
        var usage = new LocalUsageService(path, clock: clock);

        Assert.Equal(0, usage.TodayCount);
        usage.RecordApiDownload();
        usage.RecordApiDownload();
        Assert.Equal(2, usage.TodayCount);

        // A new instance (an app restart) reads the same file — the count survives.
        var reloaded = new LocalUsageService(path, clock: clock);
        Assert.Equal(2, reloaded.TodayCount);
    }

    [Fact]
    public void LocalUsage_RollsOver_OnANewDay()
    {
        var path = TmpFile("usage.json");
        var clock = new FrozenClock(new DateTimeOffset(2026, 3, 10, 23, 59, 0, TimeSpan.Zero));
        var usage = new LocalUsageService(path, clock: clock);
        usage.RecordApiDownload();
        Assert.Equal(1, usage.TodayCount);

        clock.UtcNow = clock.UtcNow.AddMinutes(2); // past UTC midnight
        Assert.Equal(0, usage.TodayCount);
    }

    // ── Denuvo catalog disk fallback ────────────────────────────────

    [Fact]
    public async Task DenuvoCatalog_LiveWins_OverTheSnapshot()
    {
        var path = TmpFile("denuvo.json");
        var live = new DenuvoListingsResponse { Games = [new DenuvoGameListing { AppId = "1" }] };
        var svc = new DenuvoCatalogService(
            _ => Task.FromResult<DenuvoListingsResponse?>(live),
            (_, _) => Task.FromResult<DenuvoFixesResponse?>(null), path);

        var got = await svc.GetListingsAsync();
        Assert.Same(live, got); // the live object, not a deserialized echo
    }

    [Fact]
    public async Task DenuvoCatalog_ServesSnapshot_WhenTheApiIsDown()
    {
        var path = TmpFile("denuvo.json");
        var live = new DenuvoListingsResponse { Games = [new DenuvoGameListing { AppId = "42" }] };

        // First call succeeds and is persisted; the second instance's API is dead.
        await new DenuvoCatalogService(
            _ => Task.FromResult<DenuvoListingsResponse?>(live),
            (_, _) => Task.FromResult<DenuvoFixesResponse?>(null), path).GetListingsAsync();

        var offline = new DenuvoCatalogService(
            _ => Task.FromResult<DenuvoListingsResponse?>(null),
            (_, _) => Task.FromResult<DenuvoFixesResponse?>(null), path);

        var got = await offline.GetListingsAsync();
        Assert.NotNull(got);
        Assert.Equal("42", got.Games[0].AppId);
    }

    [Fact]
    public async Task DenuvoCatalog_Fixes_AreCachedPerGame()
    {
        var path = TmpFile("denuvo.json");
        var fixes = new DenuvoFixesResponse { AppId = "7", Fixes = [new DenuvoFix { Id = "f1" }] };
        var svc = new DenuvoCatalogService(
            _ => Task.FromResult<DenuvoListingsResponse?>(null),
            (appid, _) => Task.FromResult<DenuvoFixesResponse?>(
                string.Equals(appid, "7") ? fixes : null), path);
        await svc.GetFixesAsync("7");

        var offline = new DenuvoCatalogService(
            _ => Task.FromResult<DenuvoListingsResponse?>(null),
            (_, _) => Task.FromResult<DenuvoFixesResponse?>(null), path);

        Assert.Equal("f1", (await offline.GetFixesAsync("7"))!.Fixes[0].Id);
        Assert.Null(await offline.GetFixesAsync("8")); // a game never fetched stays absent
    }

    // ── Keyed pack sources: locked without the user's key ───────────

    private sealed class StubSecrets(string? key) : IProviderSecrets
    {
        public string? HubcapApiKey => null;
        public string? KeyFor(string keyId) => key;
    }

    private static PackSource KeyedSource() => new(
        "ryuu-pack", "Ryuu pack", SourceKind.ManifestZip,
        "https://generator.ryuu.lol/api/download/{appid}?file_type=manifest", [], null,
        new PackAuth("X-Auth-Key", null, "ryuu"));

    [Fact]
    public async Task PackFetch_Locked_ThrowsNeedsKey_BeforeAnyRequest()
    {
        var svc = new PackSourceService(new GithubProxy(), secrets: new StubSecrets(null));

        var ex = await Assert.ThrowsAsync<DownloadAbortedException>(
            () => svc.FetchAsync(KeyedSource(), 730, null, CancellationToken.None));
        Assert.Contains("key", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task PackProbe_Locked_AnswersFalse_NotAnError()
    {
        var svc = new PackSourceService(new GithubProxy(), secrets: new StubSecrets(null));

        // Can't probe a host that wants a key we don't have — "unknown", never a thrown error.
        Assert.Equal(PackProbeResult.Unknown, await svc.HasGameAsync(KeyedSource(), 730, CancellationToken.None));
    }

    // ── Ryuu fixes catalog (keyless index, keyed download) ──────────

    private const string RyuuJson =
        """[{"appid":105600,"name":"Terraria","fixes":[{"href":"/fixes/terraria-fix.zip","filename":"terraria-fix.zip","size":1234,"badges":["Bypass","Online"]}]}]""";

    [Fact]
    public void RyuuCatalog_Parse_AcceptsTheWireShape()
    {
        var games = RyuuFixCatalog.Parse(RyuuJson);
        Assert.NotNull(games);
        var g = Assert.Single(games);
        Assert.Equal(105600, g.AppId);
        var fix = Assert.Single(g.Fixes);
        Assert.Equal("/fixes/terraria-fix.zip", fix.Href);
        Assert.Equal("terraria-fix.zip", fix.Filename);
        Assert.Equal(1234, fix.Size);
        Assert.Equal(["Bypass", "Online"], fix.Badges);
    }

    [Fact]
    public void RyuuCatalog_Parse_NullOnGarbageOrEmpty()
    {
        Assert.Null(RyuuFixCatalog.Parse("not json"));
        Assert.Null(RyuuFixCatalog.Parse(null));
        Assert.Null(RyuuFixCatalog.Parse(""));
    }

    [Fact]
    public void RyuuCatalog_Synthesis_NamespacesIds_AndCarriesBadges()
    {
        var g = RyuuFixCatalog.Parse(RyuuJson)![0];
        var listing = RyuuFixCatalog.ToListing(g);
        Assert.Equal("105600", listing.AppId);
        Assert.Equal("Terraria", listing.Name);
        Assert.Equal(1, listing.FixCount);
        Assert.Contains(listing.Tags, t => t.Id == "ryuu:Bypass");

        var fix = RyuuFixCatalog.ToFix(g.Fixes[0]);
        Assert.Equal("ryuu:terraria-fix", fix.Id); // namespaced — can't collide with backend ids
        Assert.True(fix.HasFix);
        Assert.False(fix.HasManifest);
        Assert.Equal("terraria-fix.zip", fix.FixFilename);
    }

    [Fact]
    public async Task DenuvoCatalog_RyuuGames_CachedThroughTheSameFile()
    {
        var path = TmpFile("denuvo-ryuu.json");
        var svc = new DenuvoCatalogService(
            _ => Task.FromResult<DenuvoListingsResponse?>(null),
            (_, _) => Task.FromResult<DenuvoFixesResponse?>(null), path,
            ryuuFixes: _ => Task.FromResult<string?>(RyuuJson));
        var live = await svc.GetRyuuGamesAsync();
        Assert.Single(live!);

        // Delegate dead → the snapshot inside the same denuvo-cache file still answers.
        var offline = new DenuvoCatalogService(
            _ => Task.FromResult<DenuvoListingsResponse?>(null),
            (_, _) => Task.FromResult<DenuvoFixesResponse?>(null), path,
            ryuuFixes: _ => Task.FromResult<string?>(null));
        var got = await offline.GetRyuuGamesAsync();
        Assert.NotNull(got);
        Assert.Equal("Terraria", got[0].Name);
    }

    // ── ManifestDeX defensive parsing ───────────────────────────────

    [Fact]
    public void ManifestDex_ParseGameList_BareArray_AllSpellings()
    {
        const string json = """[{"appid":10,"name":"A"},{"appId":"20","title":"B"},{"app_id":30}]""";
        var games = ManifestDexService.ParseGameList(json).ToList();
        Assert.Equal(3, games.Count);
        Assert.Equal((10, "A"), games[0]);
        Assert.Equal((20, "B"), games[1]);
        Assert.Equal(30, games[2].AppId);
    }

    [Fact]
    public void ManifestDex_ParseGameList_WrappedAndGarbage()
    {
        const string json = """{"items":[{"id":40,"name":"C"}]}""";
        var games = ManifestDexService.ParseGameList(json).ToList();
        Assert.Equal((40, "C"), Assert.Single(games));
        Assert.Empty(ManifestDexService.ParseGameList("not json"));
        Assert.Empty(ManifestDexService.ParseGameList("""{"other":[]}"""));
    }

    [Fact]
    public void ManifestDex_ParseLink_AllSpellings_AndMissing()
    {
        Assert.Equal("https://x/f.zip",
            ManifestDexService.ParseLink("""{"link":"https://x/f.zip"}"""));
        Assert.Equal("https://x/f.zip",
            ManifestDexService.ParseLink("""{"download_url":"https://x/f.zip"}"""));
        Assert.Null(ManifestDexService.ParseLink("""{"other":1}"""));
        Assert.Null(ManifestDexService.ParseLink("garbage"));
    }

    [Fact]
    public void ManifestDex_ParseLinkInfo_ReadsProtectionFlags()
    {
        // The official CLI's DownloadLinkResponse shape: downloadUrl + isPasswordProtected +
        // archivePassword. LuaTools must not drop the flags — a protected zip can't be opened.
        var info = ManifestDexService.ParseLinkInfo(
            """{"downloadUrl":"https://x/f.zip","isPasswordProtected":true,"archivePassword":"pw"}""");
        Assert.NotNull(info);
        Assert.Equal("https://x/f.zip", info!.Url);
        Assert.True(info.PasswordProtected);
        Assert.Equal("pw", info.ArchivePassword);

        var plain = ManifestDexService.ParseLinkInfo("""{"link":"https://x/f.zip"}""");
        Assert.NotNull(plain);
        Assert.False(plain!.PasswordProtected);
        Assert.Null(plain.ArchivePassword);

        Assert.Null(ManifestDexService.ParseLinkInfo("""{"other":1}"""));
    }
}
