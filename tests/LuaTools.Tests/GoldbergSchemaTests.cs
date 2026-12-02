using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using LuaTools.Application.Goldberg;
using LuaTools.Domain;
using LuaTools.Infrastructure.Goldberg;
using Xunit;

namespace LuaTools.Tests;

/// <summary>
/// Épica K: the Goldberg schema provider chain. Every test asserts the TYPED outcome —
/// the whole point of the design is that "no schema" is never a bool, it's a status a
/// caller can act on (offline vs denied vs missing endpoint vs corrupt payload).
/// </summary>
public class GoldbergSchemaTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), $"gschema_{Guid.NewGuid():N}");
    private readonly DateTimeOffset _now = new(2026, 2, 1, 12, 0, 0, TimeSpan.Zero);

    public void Dispose()
    {
        try { if (Directory.Exists(_tmp)) Directory.Delete(_tmp, recursive: true); } catch { }
    }

    // ── Fakes ────────────────────────────────────────────────────────────────

    private sealed class TestPaths(string root) : IPlatformPaths
    {
        public string DataDir => root;
        public string LogsDir => Path.Combine(root, "logs");
        public string SecretsDir => Path.Combine(root, "secrets");
        public string VaultDir => Path.Combine(root, "vault");
        public string DepotCacheDir => Path.Combine(root, "depot");
        public string QueueFile => Path.Combine(root, "queue.json");
    }

    private sealed class FrozenClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset UtcNow { get; set; } = now;
        public DateTimeOffset Now => UtcNow.ToLocalTime();
    }

    private sealed class StubSecrets(IReadOnlyDictionary<string, string> keys) : IProviderSecrets
    {
        public string? HubcapApiKey => null;
        public string? KeyFor(string keyId) => keys.TryGetValue(keyId, out var k) ? k : null;
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond)
        : HttpMessageHandler
    {
        public int Calls;
        public HttpRequestMessage? LastRequest;
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            LastRequest = request;
            return Task.FromResult(respond(request));
        }
    }

    private sealed class ThrowingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken ct) =>
            throw new HttpRequestException("connection refused");
    }

    private sealed class StubProvider(string source, GoldbergSchemaResult result, List<string>? calls = null)
        : IGoldbergSchemaProvider
    {
        public string Source => source;
        public bool RequiresCredentials => false;
        public Task<GoldbergSchemaResult> GetSchemaAsync(long appId, CancellationToken ct = default)
        {
            calls?.Add(source);
            return Task.FromResult(result);
        }
    }

    private static HttpResponseMessage Json(HttpStatusCode code, string body) =>
        new(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private const string ValidSchema = """{"achievements":{"1":{"name":"Win"}},"stats":[]}""";
    // The shape GetSchemaForGame/v2 actually returns: {game:{availableGameStats:{…}}} —
    // camelCase, no "response" wrapper (verified against Steam's docs + SAC's consumer).
    private const string ApiEnvelope =
        """{"game":{"gameName":"Test Game","gameVersion":"1","availableGameStats":{"achievements":[{"name":"Win","displayName":"Win","description":"Win it","hidden":0,"icon":"https://x/i.png","icongray":"https://x/ig.png"}],"stats":[{"name":"score","defaultvalue":0,"displayName":"Score"}]}}}""";

    private GoldbergSchemaCache NewCache() =>
        new(GoldbergSchemaCache.DefaultDir(new TestPaths(_tmp)), clock: new FrozenClock(_now));

    // ── Validator ────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("""{"achievements":{"1":{"name":"x"}}}""")]
    [InlineData("""{"stats":[]}""")]
    [InlineData("""{"available_game_stats":{"achievements":[]}}""")]
    [InlineData("""{"availableGameStats":{"achievements":[]}}""")]
    [InlineData("""{"game":{"available_game_stats":{"stats":[]}}}""")]
    [InlineData("""{"game":{"availableGameStats":{"achievements":[]}}}""")]
    [InlineData("""{"response":{"game":{"available_game_stats":{"achievements":[]}}}}""")]
    [InlineData("""{"response":{"game":{"availableGameStats":{"stats":[]}}}}""")]
    [InlineData("""{"schema":{"achievements":{}},"fetchedUtc":"2026-01-01"}""")]
    public void Validator_Accepts_Recognized_Shapes(string json) =>
        Assert.True(GoldbergSchemaValidator.IsCompleteSchema(json));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not json")]
    [InlineData("""{"unrelated":{"data":1}}""")]
    [InlineData("""[1,2,3]""")]
    [InlineData("{\"achievements\":")]   // truncated
    [InlineData("""<html>404</html>""")]
    public void Validator_Rejects_Non_Schemas(string? json) =>
        Assert.False(GoldbergSchemaValidator.IsCompleteSchema(json));

    // ── Cache ────────────────────────────────────────────────────────────────

    [Fact]
    public void Cache_Roundtrips_And_Reports_Freshness()
    {
        var cache = NewCache();
        Assert.False(cache.TryRead(730, "english", out _, out _));

        cache.Write(730, ValidSchema, _now, "english");
        Assert.True(cache.TryRead(730, "english", out var json, out var fetched));
        Assert.Equal(ValidSchema, json);
        Assert.Equal(_now, fetched);
        Assert.True(cache.IsFresh(fetched));
    }

    [Fact]
    public void Cache_Ttl_Expires_To_Stale()
    {
        var cache = NewCache();
        var old = _now - GoldbergSchemaCache.DefaultTtl - TimeSpan.FromDays(1);
        cache.Write(730, ValidSchema, old, "english");
        Assert.True(cache.TryRead(730, "english", out _, out var fetched));
        Assert.False(cache.IsFresh(fetched));
    }

    [Fact]
    public void Cache_Corrupt_Envelope_Reads_As_Miss()
    {
        var cache = NewCache();
        var dir = GoldbergSchemaCache.DefaultDir(new TestPaths(_tmp));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "730.english.schema.json"), "{corrupt");
        Assert.False(cache.TryRead(730, "english", out _, out _));
    }

    [Fact]
    public void Cache_Rejects_Payload_That_Fails_Validation()
    {
        var cache = NewCache();
        var dir = GoldbergSchemaCache.DefaultDir(new TestPaths(_tmp));
        Directory.CreateDirectory(dir);
        // Envelope parses but the payload isn't a schema → miss, not garbage served.
        File.WriteAllText(Path.Combine(dir, "730.english.schema.json"), JsonSerializer.Serialize(new
        {
            fetchedUtc = "2026-02-01T00:00:00+00:00",
            schemaJson = "{\"bogus\":1}",
        }));
        Assert.False(cache.TryRead(730, "english", out _, out _));
    }

    [Fact]
    public void Cache_Isolates_Per_Language()
    {
        // A schema fetched with l=spanish must not answer an english read — the display
        // strings inside are already flat, so serving them under the wrong language
        // would show the wrong names until TTL.
        var cache = NewCache();
        cache.Write(730, ValidSchema, _now, "english");
        cache.Write(730, """{"achievements":{"1":{"name":"Ganador"}}}""", _now, "spanish");

        Assert.True(cache.TryRead(730, "english", out var en, out _));
        Assert.Contains("Win", en);
        Assert.True(cache.TryRead(730, "spanish", out var es, out _));
        Assert.Contains("Ganador", es);
        Assert.False(cache.TryRead(730, "german", out _, out _));
    }

    // ── LocalSchemaCacheProvider ─────────────────────────────────────────────

    [Fact]
    public async Task CacheProvider_Miss_Is_NotFound()
    {
        var p = new LocalSchemaCacheProvider(new TestPaths(_tmp), clock: new FrozenClock(_now));
        var r = await p.GetSchemaAsync(730);
        Assert.Equal(GoldbergSchemaStatus.UnavailableNotFound, r.Status);
        Assert.False(r.Complete);
        Assert.Equal("cache", p.Source);
        Assert.False(p.RequiresCredentials);
    }

    [Fact]
    public async Task CacheProvider_Fresh_Is_Available_LocalCache()
    {
        var cache = NewCache();
        cache.Write(730, ValidSchema, _now, "english");
        var p = new LocalSchemaCacheProvider(cache);
        var r = await p.GetSchemaAsync(730);
        Assert.Equal(GoldbergSchemaStatus.AvailableFromLocalCache, r.Status);
        Assert.True(r.Complete);
        Assert.Equal(ValidSchema, r.SchemaJson);
    }

    [Fact]
    public async Task CacheProvider_Stale_Is_Complete_But_Flagged()
    {
        var cache = NewCache();
        cache.Write(730, ValidSchema, _now - TimeSpan.FromDays(60), "english");
        var p = new LocalSchemaCacheProvider(cache);
        var r = await p.GetSchemaAsync(730);
        Assert.Equal(GoldbergSchemaStatus.StaleSchema, r.Status);
        Assert.True(r.Complete); // usable-with-warning, not "absent"
        Assert.NotNull(r.SchemaJson);
    }

    // ── BackendSchemaProvider ────────────────────────────────────────────────

    private BackendSchemaProvider NewBackend(StubHandler handler, IClock? clock = null) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("https://lua.tools") },
            NewCache(), clock ?? new FrozenClock(_now));

    [Fact]
    public async Task Backend_200_Bare_Schema_Is_Available_And_Caches()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, ValidSchema));
        var p = NewBackend(handler);
        var r = await p.GetSchemaAsync(730);

        Assert.Equal(GoldbergSchemaStatus.AvailableFromBackend, r.Status);
        Assert.True(r.Complete);
        Assert.Equal(ValidSchema, r.SchemaJson);
        Assert.Equal("backend", r.Source);
        // Write-through: the cache now serves it fresh.
        Assert.True(NewCache().TryRead(730, "english", out var cached, out _));
        Assert.Equal(ValidSchema, cached);
    }

    [Fact]
    public async Task Backend_Envelope_Uses_Inner_Schema_And_FetchedUtc()
    {
        var fetched = "2026-01-15T08:00:00+00:00";
        var envelope = $$"""{"schema":{{ValidSchema}},"fetchedUtc":"{{fetched}}"}""";
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, envelope));
        var r = await NewBackend(handler).GetSchemaAsync(730);

        Assert.Equal(GoldbergSchemaStatus.AvailableFromBackend, r.Status);
        Assert.Equal(ValidSchema, r.SchemaJson);
        Assert.Equal(DateTimeOffset.Parse(fetched), r.FetchedUtc);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, GoldbergSchemaStatus.UnavailableBackendMissing)]
    [InlineData(HttpStatusCode.Unauthorized, GoldbergSchemaStatus.UnavailableAccessDenied)]
    [InlineData(HttpStatusCode.Forbidden, GoldbergSchemaStatus.UnavailableAccessDenied)]
    [InlineData(HttpStatusCode.InternalServerError, GoldbergSchemaStatus.UnavailableUpstreamError)]
    [InlineData(HttpStatusCode.BadGateway, GoldbergSchemaStatus.UnavailableUpstreamError)]
    public async Task Backend_Status_Maps_To_Typed_Miss(HttpStatusCode code, GoldbergSchemaStatus expected)
    {
        var handler = new StubHandler(_ => Json(code, "{}"));
        var r = await NewBackend(handler).GetSchemaAsync(730);
        Assert.Equal(expected, r.Status);
        Assert.False(r.Complete);
        Assert.Null(r.SchemaJson);
    }

    [Fact]
    public async Task Backend_200_With_Garbage_Is_InvalidSchema()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, """{"bogus":true}"""));
        var r = await NewBackend(handler).GetSchemaAsync(730);
        Assert.Equal(GoldbergSchemaStatus.InvalidSchema, r.Status);
        Assert.False(r.Complete);
    }

    [Fact]
    public async Task Backend_Transport_Failure_Is_Offline_Status()
    {
        var p = new BackendSchemaProvider(
            new HttpClient(new ThrowingHandler()) { BaseAddress = new Uri("https://lua.tools") },
            NewCache());
        var r = await p.GetSchemaAsync(730);
        Assert.Equal(GoldbergSchemaStatus.UnavailableNoCredentials, r.Status);
    }

    // ── SteamWebApiSchemaProvider ────────────────────────────────────────────

    private SteamWebApiSchemaProvider NewWebApi(StubHandler handler, IReadOnlyDictionary<string, string> keys) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("https://api.steampowered.com") },
            new StubSecrets(keys), NewCache(), new FrozenClock(_now));

    [Fact]
    public async Task WebApi_Without_Key_Is_NoCredentials_And_Requires_Credentials()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, ApiEnvelope));
        var p = NewWebApi(handler, new Dictionary<string, string>());
        Assert.True(p.RequiresCredentials);

        var r = await p.GetSchemaAsync(730);
        Assert.Equal(GoldbergSchemaStatus.UnavailableNoCredentials, r.Status);
        Assert.Equal(0, handler.Calls); // never even asked Steam
    }

    [Fact]
    public async Task WebApi_Valid_Envelope_Canonicalizes_And_Caches()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, ApiEnvelope));
        var p = NewWebApi(handler, new Dictionary<string, string>
        { [SteamWebApiSchemaProvider.KeyId] = "test-key" });

        var r = await p.GetSchemaAsync(730);
        Assert.Equal(GoldbergSchemaStatus.AvailableFromWebApi, r.Status);
        Assert.True(r.Complete);
        Assert.Contains("\"achievements\"", r.SchemaJson);
        Assert.Contains("\"stats\"", r.SchemaJson);
        Assert.DoesNotContain("response", r.SchemaJson); // envelope stripped
        Assert.Equal(1, handler.Calls);
        // The key travels as a query param on the documented endpoint, and l= asks Steam
        // for display strings in the current UI language (en-US test culture → english).
        var uri = handler.LastRequest!.RequestUri!.ToString();
        Assert.Contains("GetSchemaForGame", uri);
        Assert.Contains("l=english", uri);
        Assert.Contains("key=test-key", uri);
    }

    [Fact]
    public async Task WebApi_Game_Without_Stats_Is_NotFound()
    {
        // Hidden app: game block exists but carries no availableGameStats at all.
        var noStats = """{"game":{"gameName":"Hidden App","gameVersion":"0"}}""";
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, noStats));
        var p = NewWebApi(handler, new Dictionary<string, string>
        { [SteamWebApiSchemaProvider.KeyId] = "k" });
        var r = await p.GetSchemaAsync(730);
        Assert.Equal(GoldbergSchemaStatus.UnavailableNotFound, r.Status);
    }

    [Fact]
    public async Task WebApi_Empty_Achievements_And_Stats_Is_NotFound()
    {
        // Endpoint answers but the game publishes literally nothing — zero usable data
        // is a miss, not a "complete" empty schema.
        var empty = """{"game":{"availableGameStats":{"achievements":[],"stats":[]}}}""";
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, empty));
        var p = NewWebApi(handler, new Dictionary<string, string>
        { [SteamWebApiSchemaProvider.KeyId] = "k" });
        var r = await p.GetSchemaAsync(730);
        Assert.Equal(GoldbergSchemaStatus.UnavailableNotFound, r.Status);
    }

    [Fact]
    public async Task WebApi_Tolerates_SnakeCase_And_Wrapped_Envelopes()
    {
        // Mirrors/manual replays may carry the snake_case or response-wrapped spelling.
        var snake = """{"response":{"game":{"available_game_stats":{"achievements":[{"name":"A"}],"stats":[]}}}}""";
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, snake));
        var p = NewWebApi(handler, new Dictionary<string, string>
        { [SteamWebApiSchemaProvider.KeyId] = "k" });
        var r = await p.GetSchemaAsync(730);
        Assert.Equal(GoldbergSchemaStatus.AvailableFromWebApi, r.Status);
        Assert.Contains("\"achievements\"", r.SchemaJson);
    }

    [Fact]
    public async Task WebApi_403_Is_AccessDenied()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.Forbidden, ""));
        var p = NewWebApi(handler, new Dictionary<string, string>
        { [SteamWebApiSchemaProvider.KeyId] = "bad-key" });
        var r = await p.GetSchemaAsync(730);
        Assert.Equal(GoldbergSchemaStatus.UnavailableAccessDenied, r.Status);
    }

    // ── ManualSchemaProvider ─────────────────────────────────────────────────

    private ManualSchemaProvider NewManual() =>
        new(Path.Combine(_tmp, "manual"), clock: new FrozenClock(_now));

    [Fact]
    public async Task Manual_Miss_Then_Import()
    {
        var p = NewManual();
        Assert.Equal(GoldbergSchemaStatus.UnavailableNotFound,
            (await p.GetSchemaAsync(730)).Status);

        string dir = Path.Combine(_tmp, "manual");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "730.json"), ValidSchema);

        var r = await p.GetSchemaAsync(730);
        Assert.Equal(GoldbergSchemaStatus.AvailableManualImport, r.Status);
        Assert.True(r.Complete);
        Assert.Equal(ValidSchema, r.SchemaJson);
    }

    [Fact]
    public async Task Manual_Invalid_File_Is_InvalidSchema()
    {
        string dir = Path.Combine(_tmp, "manual");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "730.json"), "{not a schema");
        var r = await NewManual().GetSchemaAsync(730);
        Assert.Equal(GoldbergSchemaStatus.InvalidSchema, r.Status);
        Assert.False(r.Complete);
    }

    // ── Composite: GoldbergSchemaService ─────────────────────────────────────

    private static GoldbergSchemaResult Hit(GoldbergSchemaStatus s, string source) =>
        GoldbergSchemaResult.Hit(s, ValidSchema, source, DateTimeOffset.UtcNow);

    [Fact]
    public void Composite_Orders_By_Contract_Regardless_Of_Registration()
    {
        var calls = new List<string>();
        var svc = new GoldbergSchemaService(
        [
            new StubProvider("manual", GoldbergSchemaResult.Missing(GoldbergSchemaStatus.UnavailableNotFound), calls),
            new StubProvider("cache", GoldbergSchemaResult.Missing(GoldbergSchemaStatus.UnavailableNotFound), calls),
            new StubProvider("webapi", GoldbergSchemaResult.Missing(GoldbergSchemaStatus.UnavailableNoCredentials), calls),
            new StubProvider("backend", GoldbergSchemaResult.Missing(GoldbergSchemaStatus.UnavailableBackendMissing), calls),
        ]);
        Assert.Equal(new[] { "cache", "backend", "webapi", "manual" },
            svc.Providers.Select(p => p.Source).ToArray());
    }

    [Fact]
    public async Task Composite_First_Complete_Wins_And_Short_Circuits()
    {
        var calls = new List<string>();
        var svc = new GoldbergSchemaService(
        [
            new StubProvider("cache", Hit(GoldbergSchemaStatus.AvailableFromLocalCache, "cache"), calls),
            new StubProvider("backend", Hit(GoldbergSchemaStatus.AvailableFromBackend, "backend"), calls),
        ]);
        var r = await svc.GetSchemaAsync(730);
        Assert.Equal(GoldbergSchemaStatus.AvailableFromLocalCache, r.Status);
        Assert.Equal(new[] { "cache" }, calls); // backend never consulted
    }

    [Fact]
    public async Task Composite_Fresh_Source_Beats_Stale_Cache()
    {
        var staleCache = GoldbergSchemaResult.Hit(
            GoldbergSchemaStatus.StaleSchema, ValidSchema, "cache", DateTimeOffset.UtcNow.AddDays(-60));
        var svc = new GoldbergSchemaService(
        [
            new StubProvider("cache", staleCache),
            new StubProvider("backend", Hit(GoldbergSchemaStatus.AvailableFromBackend, "backend")),
        ]);
        var r = await svc.GetSchemaAsync(730);
        Assert.Equal(GoldbergSchemaStatus.AvailableFromBackend, r.Status);
    }

    [Fact]
    public async Task Composite_Stale_Cache_Is_The_Offline_Fallback()
    {
        var staleCache = GoldbergSchemaResult.Hit(
            GoldbergSchemaStatus.StaleSchema, ValidSchema, "cache", DateTimeOffset.UtcNow.AddDays(-60));
        var svc = new GoldbergSchemaService(
        [
            new StubProvider("cache", staleCache),
            new StubProvider("backend", GoldbergSchemaResult.Missing(GoldbergSchemaStatus.UnavailableNoCredentials)),
            new StubProvider("webapi", GoldbergSchemaResult.Missing(GoldbergSchemaStatus.UnavailableNoCredentials)),
            new StubProvider("manual", GoldbergSchemaResult.Missing(GoldbergSchemaStatus.UnavailableNotFound)),
        ]);
        var r = await svc.GetSchemaAsync(730);
        Assert.Equal(GoldbergSchemaStatus.StaleSchema, r.Status);
        Assert.True(r.Complete);
        Assert.Equal(ValidSchema, r.SchemaJson);
    }

    [Fact]
    public async Task Composite_All_Miss_Reports_Most_Actionable_Status()
    {
        var svc = new GoldbergSchemaService(
        [
            new StubProvider("cache", GoldbergSchemaResult.Missing(GoldbergSchemaStatus.UnavailableNotFound)),
            new StubProvider("backend", GoldbergSchemaResult.Missing(GoldbergSchemaStatus.UnavailableBackendMissing)),
            new StubProvider("webapi", GoldbergSchemaResult.Missing(GoldbergSchemaStatus.UnavailableAccessDenied)),
            new StubProvider("manual", GoldbergSchemaResult.Missing(GoldbergSchemaStatus.UnavailableNotFound)),
        ]);
        var r = await svc.GetSchemaAsync(730);
        Assert.Equal(GoldbergSchemaStatus.UnavailableAccessDenied, r.Status); // user can fix the key
        Assert.False(r.Complete);
    }

    [Fact]
    public async Task Composite_No_Providers_Is_NotFound()
    {
        var r = await new GoldbergSchemaService([]).GetSchemaAsync(730);
        Assert.Equal(GoldbergSchemaStatus.UnavailableNotFound, r.Status);
    }

    // ── GoldbergSchemaImporter (manual import UI path) ────────────────────────

    [Fact]
    public async Task Import_Writes_Manual_File_That_Provider_Serves()
    {
        string src = Path.Combine(_tmp, "picked.json");
        Directory.CreateDirectory(_tmp);
        File.WriteAllText(src, ValidSchema);

        var importer = new GoldbergSchemaImporter(new TestPaths(_tmp));
        Assert.Equal(SchemaImportStatus.Imported, importer.Import(730, src));

        // Roundtrip: the file lands exactly where ManualSchemaProvider reads it.
        var provider = new ManualSchemaProvider(new TestPaths(_tmp));
        var result = await provider.GetSchemaAsync(730);
        Assert.Equal(GoldbergSchemaStatus.AvailableManualImport, result.Status);
        Assert.Equal("manual", result.Source);
    }

    [Fact]
    public void Import_Rejects_NonSchema_And_Writes_Nothing()
    {
        string src = Path.Combine(_tmp, "not-a-schema.json");
        Directory.CreateDirectory(_tmp);
        File.WriteAllText(src, """{"hello":"world"}""");

        var importer = new GoldbergSchemaImporter(new TestPaths(_tmp));
        Assert.Equal(SchemaImportStatus.InvalidSchema, importer.Import(730, src));
        Assert.False(File.Exists(Path.Combine(
            GoldbergSchemaCache.ManualDir(GoldbergSchemaCache.DefaultDir(new TestPaths(_tmp))), "730.json")));
    }

    [Fact]
    public void Import_Missing_Source_Is_Unreadable()
    {
        var importer = new GoldbergSchemaImporter(new TestPaths(_tmp));
        Assert.Equal(SchemaImportStatus.SourceUnreadable,
            importer.Import(730, Path.Combine(_tmp, "nope.json")));
    }
}
