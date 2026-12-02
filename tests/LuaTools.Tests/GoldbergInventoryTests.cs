using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using LuaTools.Application.Abstractions;
using LuaTools.Infrastructure.FileSystem;
using LuaTools.Infrastructure.Goldberg;
using Xunit;

namespace LuaTools.Tests;

/// <summary>Inventory item-definition pipeline: the keyed GetItemDefMeta → digest →
/// GetItemDefArchive flow, canonicalization to the emulator's defs object, and the
/// items.json/default_items.json writer.</summary>
public sealed class GoldbergInventoryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"lt-inv-{Guid.NewGuid():N}");

    public void Dispose() { try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ } }

    private sealed class StubSecrets(string? key) : IProviderSecrets
    {
        public string? HubcapApiKey => null;
        public string? KeyFor(string keyId) => keyId == "steam-webapi" ? key : null;
    }

    private sealed class RoutingHandler(Dictionary<string, Func<HttpResponseMessage>> routes)
        : HttpMessageHandler
    {
        public List<string> Requests = [];
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken ct)
        {
            var url = request.RequestUri!.ToString();
            Requests.Add(url);
            foreach (var (needle, respond) in routes)
                if (url.Contains(needle, StringComparison.OrdinalIgnoreCase))
                    return Task.FromResult(respond());
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json"),
    };

    private static HttpClient Client(RoutingHandler h) =>
        new(h) { BaseAddress = new Uri("https://api.steampowered.com") };

    // ── GetItemsJsonAsync ───────────────────────────────────────────

    [Fact]
    public async Task NoKey_ReturnsNull_WithoutHttp()
    {
        var handler = new RoutingHandler(new Dictionary<string, Func<HttpResponseMessage>>(StringComparer.Ordinal));
        var provider = new SteamWebApiInventoryProvider(Client(handler), new StubSecrets(null));

        Assert.Null(await provider.GetItemsJsonAsync(440));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task DigestThenArchive_ReturnsCanonicalDefs()
    {
        const string archive = """
            [{"itemdefid":2001,"name":"Foster Bundle","tradable":false,"item_quality":0,
              "drop_interval":0.5,"custom":{"nested":true}}]
            """;
        var handler = new RoutingHandler(new Dictionary<string, Func<HttpResponseMessage>>(StringComparer.Ordinal)
        {
            ["GetItemDefMeta"] = () => Json("""{"response":{"result":"OK","digest":"abc123"}}"""),
            ["GetItemDefArchive"] = () => Json(archive),
        });
        var provider = new SteamWebApiInventoryProvider(Client(handler), new StubSecrets("KEY"));

        var json = await provider.GetItemsJsonAsync(440);

        Assert.NotNull(json);
        Assert.Contains("GetItemDefMeta", handler.Requests[0]);
        Assert.Contains("key=KEY", handler.Requests[0]);
        Assert.Contains("digest=abc123", handler.Requests[1]);
        // Defs object keyed by itemdefid; every leaf stringified like the reference items.json.
        Assert.Contains("\"2001\"", json);
        Assert.Contains("\"name\":\"Foster Bundle\"", json);
        Assert.Contains("\"tradable\":\"false\"", json);
        Assert.Contains("\"item_quality\":\"0\"", json);
        Assert.Contains("\"drop_interval\":\"0.5\"", json);
    }

    [Fact]
    public async Task MetaForbidden_ReturnsNull_SkipsArchive()
    {
        var handler = new RoutingHandler(new Dictionary<string, Func<HttpResponseMessage>>(StringComparer.Ordinal)
        {
            ["GetItemDefMeta"] = () => new HttpResponseMessage(HttpStatusCode.Forbidden),
        });
        var provider = new SteamWebApiInventoryProvider(Client(handler), new StubSecrets("KEY"));

        Assert.Null(await provider.GetItemsJsonAsync(440));
        Assert.Single(handler.Requests); // archive never attempted
    }

    [Fact]
    public async Task ArchiveWrappedInResponse_StillParses()
    {
        var handler = new RoutingHandler(new Dictionary<string, Func<HttpResponseMessage>>(StringComparer.Ordinal)
        {
            ["GetItemDefMeta"] = () => Json("""{"response":{"digest":"d"}}"""),
            ["GetItemDefArchive"] = () => Json("""{"response":[{"itemdefid":7,"name":"X"}]}"""),
        });
        var provider = new SteamWebApiInventoryProvider(Client(handler), new StubSecrets("KEY"));

        var json = await provider.GetItemsJsonAsync(440);
        Assert.Contains("\"7\"", json);
    }

    // ── Canonicalize ────────────────────────────────────────────────

    [Fact]
    public void Canonicalize_SkipsDefsWithoutId_AndEmpty()
    {
        Assert.Null(SteamWebApiInventoryProvider.Canonicalize("[]"));
        Assert.Null(SteamWebApiInventoryProvider.Canonicalize("not json"));
        Assert.Null(SteamWebApiInventoryProvider.Canonicalize("""[{"name":"no id"}]"""));
        Assert.Contains("\"9\"",
            SteamWebApiInventoryProvider.Canonicalize("""[{"itemdefid":9,"name":"ok"},{"name":"skip"}]""")!);
    }

    // ── GoldbergInventoryFiles.Write ────────────────────────────────

    [Fact]
    public void Write_EmitsItemsAndDefaultFallback()
    {
        Directory.CreateDirectory(_root);
        GoldbergInventoryFiles.Write(_root,
            """{"2001":{"name":"A","tradable":"false"},"2002":{"name":"B"}}""",
            PhysicalFileSystem.Instance);

        Assert.True(File.Exists(Path.Combine(_root, "items.json")));
        string fallback = File.ReadAllText(Path.Combine(_root, "default_items.json"));
        Assert.Contains("\"2001\"", fallback);
        Assert.Contains("\"definition\":2001", fallback);
        Assert.Contains("\"quantity\":1", fallback);
    }

    [Fact]
    public void Write_GarbageOrEmpty_WritesNothing()
    {
        Directory.CreateDirectory(_root);
        GoldbergInventoryFiles.Write(_root, null, PhysicalFileSystem.Instance);
        GoldbergInventoryFiles.Write(_root, "not json", PhysicalFileSystem.Instance);
        GoldbergInventoryFiles.Write(_root, "{}", PhysicalFileSystem.Instance);

        Assert.False(File.Exists(Path.Combine(_root, "items.json")));
        Assert.False(File.Exists(Path.Combine(_root, "default_items.json")));
    }

    [Fact]
    public void Write_NonNumericDefId_OnlyInItems_NotInFallback()
    {
        Directory.CreateDirectory(_root);
        // A defid that isn't a positive int can't become an inventory instance — it stays a
        // definition (items.json) but is skipped in default_items.json (definition must stoi()).
        GoldbergInventoryFiles.Write(_root,
            """{"abc":{"name":"X"},"55":{"name":"Y"}}""", PhysicalFileSystem.Instance);

        string fallback = File.ReadAllText(Path.Combine(_root, "default_items.json"));
        Assert.DoesNotContain("\"abc\"", fallback);
        Assert.Contains("\"55\"", fallback);
    }
}
