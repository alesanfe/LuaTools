using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using LuaTools.Infrastructure.FileSystem;
using LuaTools.Infrastructure.Goldberg;
using Xunit;

namespace LuaTools.Tests;

/// <summary>
/// The schema→steam_settings consumer: <see cref="GoldbergSchemaParser"/> reduces every
/// validated schema shape to typed achievements, <see cref="GoldbergSchemaFiles"/> emits the
/// achievements.json array + staged images Goldberg actually reads, and
/// <see cref="GoldbergSchemaIcons"/> stages those images best-effort. stats.txt is asserted
/// ABSENT — the Web API schema carries no stat types, so writing one would be a guess.
/// </summary>
public sealed class GoldbergSchemaFilesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"lt-gsf-{Guid.NewGuid():N}");

    public void Dispose() { try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ } }

    private string Dir(string name)
    {
        string d = Path.Combine(_root, name);
        Directory.CreateDirectory(d);
        return d;
    }

    // ── Parser: shape normalization ─────────────────────────────────

    private const string Canonical = """
        {"achievements":[
            {"name":"ACH_A","displayName":"Alpha","description":"Do alpha","hidden":0,
             "icon":"https://cdn.x/a.png","icongray":"https://cdn.x/a_gray.png"},
            {"name":"ACH_B","displayName":"Beta","description":"Do beta","hidden":1}
        ],"stats":[{"name":"score","defaultvalue":0}]}
        """;

    [Fact]
    public void Parser_Canonical_Array_Shape()
    {
        var data = GoldbergSchemaParser.TryParse(Canonical)!;
        Assert.Equal(2, data.Achievements.Count);
        Assert.Equal("ACH_A", data.Achievements[0].Name);
        Assert.Equal("Alpha", data.Achievements[0].DisplayName);
        Assert.False(data.Achievements[0].Hidden);
        Assert.True(data.Achievements[1].Hidden);
        Assert.Null(data.Achievements[1].IconUrl);
    }

    [Fact]
    public void Parser_Raw_GetSchemaForGame_Body()
    {
        const string raw = """
            {"game":{"gameName":"G","gameVersion":"1","availableGameStats":{
                "achievements":[{"name":"ACH_X","displayName":"X","hidden":0}],
                "stats":[{"name":"s"}]}}}
            """;
        var data = GoldbergSchemaParser.TryParse(raw)!;
        Assert.Single(data.Achievements);
        Assert.Equal("ACH_X", data.Achievements[0].Name);
    }

    [Fact]
    public void Parser_Tolerates_Wrappers_And_SnakeCase()
    {
        const string wrapped = """
            {"response":{"game":{"available_game_stats":{
                "achievements":[{"name":"ACH_Y"}],"stats":[]}}}}
            """;
        const string schemaWrapped = """
            {"schema":{"achievements":[{"name":"ACH_Z"}]}}
            """;
        Assert.Equal("ACH_Y", GoldbergSchemaParser.TryParse(wrapped)!.Achievements[0].Name);
        Assert.Equal("ACH_Z", GoldbergSchemaParser.TryParse(schemaWrapped)!.Achievements[0].Name);
    }

    [Fact]
    public void Parser_Object_Keyed_Achievements_Use_Key_As_Name_Fallback()
    {
        const string keyed = """
            {"achievements":{"ACH_K":{"displayName":"Keyed","hidden":false},
                              "ACH_K2":{"name":"ACH_K2","displayName":"Named"}}}
            """;
        var data = GoldbergSchemaParser.TryParse(keyed)!;
        Assert.Equal(2, data.Achievements.Count);
        Assert.Equal("ACH_K", data.Achievements[0].Name);   // fell back to the object key
        Assert.Equal("ACH_K2", data.Achievements[1].Name);  // explicit name wins
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("""{"stats":[{"name":"s"}]}""")]           // stats only, no achievements node
    [InlineData("""{"game":{"gameName":"no stats block"}}""")]
    public void Parser_Returns_Null_Without_Achievement_Data(string? json) =>
        Assert.Null(GoldbergSchemaParser.TryParse(json));

    [Fact]
    public void Parser_Drops_Nameless_And_Dedupes()
    {
        const string json = """
            {"achievements":[
                {"displayName":"No name"},
                {"name":"ACH_1"},
                {"name":"ach_1"},
                {"name":"ACH_2"}]}
            """;
        var data = GoldbergSchemaParser.TryParse(json)!;
        Assert.Equal(["ACH_1", "ACH_2"], data.Achievements.Select(a => a.Name).ToArray());
    }

    [Theory]
    [InlineData("0", false)]
    [InlineData("1", true)]
    [InlineData("true", true)]
    [InlineData("\"1\"", true)]
    [InlineData("\"true\"", true)]
    [InlineData("\"0\"", false)]
    [InlineData("null", false)]
    public void Parser_Coerces_Hidden(string rawValue, bool expected)
    {
        var json = $$"""{"achievements":[{"name":"A","hidden":{{rawValue}}}]}""";
        Assert.Equal(expected, GoldbergSchemaParser.TryParse(json)!.Achievements[0].Hidden);
    }

    [Fact]
    public void Parser_Missing_Hidden_Defaults_False()
    {
        var data = GoldbergSchemaParser.TryParse("""{"achievements":[{"name":"A"}]}""")!;
        Assert.False(data.Achievements[0].Hidden);
    }

    [Fact]
    public void Parser_Localized_Text_Falls_Back_To_English()
    {
        const string json = """
            {"achievements":[{"name":"A",
                "displayName":{"spanish":"Alpha ES","english":"Alpha EN"},
                "description":{"klingon":"tlhIngan","token":"raw"}}]}
            """;
        var es = GoldbergSchemaParser.TryParse(json, "spanish")!.Achievements[0];
        Assert.Equal("Alpha ES", es.DisplayName);          // requested language wins
        Assert.Equal("raw", es.Description);               // no spanish/english → "token"

        var en = GoldbergSchemaParser.TryParse(json, "english")!.Achievements[0];
        Assert.Equal("Alpha EN", en.DisplayName);
        Assert.Equal("raw", en.Description);
    }

    // ── Icon filename planning ──────────────────────────────────────

    [Theory]
    [InlineData("https://cdn.x/apps/730/abc123.jpg", "abc123.jpg")]
    [InlineData("https://cdn.x/a%20b/icon_gray.png", "icon_gray.png")]
    [InlineData("https://cdn.x/dir/weird<icon>.jpg", "weird_icon_.jpg")]
    [InlineData("data:image/png;base64,AAA", null)]
    [InlineData("notaurl", null)]
    [InlineData("ftp://x/f.png", null)]
    [InlineData("https://cdn.x/", null)]
    [InlineData(null, null)]
    public void IconFileName_Sanitizes_Or_Rejects(string? url, string? expected) =>
        Assert.Equal(expected, GoldbergSchemaParser.IconFileName(url));

    [Fact]
    public void PlanIconFiles_Dedupes_Urls_And_Suffixes_Collisions()
    {
        const string json = """
            {"achievements":[
                {"name":"A","icon":"https://x/1.png","icongray":"https://x/1g.png"},
                {"name":"B","icon":"https://x/1.png","icongray":"https://x/2.png"},
                {"name":"C","icon":"https://x/dir/1.png"}]}
            """;
        var data = GoldbergSchemaParser.TryParse(json)!;
        var map = GoldbergSchemaParser.PlanIconFiles(data);

        Assert.Equal(4, map.Count);                                  // 1.png shared by A+B; 4 distinct urls
        Assert.Equal("1.png", map["https://x/1.png"]);
        Assert.Equal("1g.png", map["https://x/1g.png"]);
        Assert.Equal("2.png", map["https://x/2.png"]);
        Assert.Equal("1-2.png", map["https://x/dir/1.png"]);          // filename collision → suffix
    }

    // ── Writer ──────────────────────────────────────────────────────

    private static readonly PhysicalFileSystem Fs = PhysicalFileSystem.Instance;

    [Fact]
    public void Write_Emits_Goldberg_Array_And_StatsTxt_Absent()
    {
        string dir = Dir("settings");
        GoldbergSchemaFiles.Write(dir, Canonical, null, "english", Fs);

        string path = Path.Combine(dir, "achievements.json");
        Assert.True(File.Exists(path));
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var arr = doc.RootElement;
        Assert.Equal(JsonValueKind.Array, arr.ValueKind);
        Assert.Equal(2, arr.GetArrayLength());

        var first = arr[0];
        Assert.Equal("ACH_A", first.GetProperty("name").GetString());
        Assert.Equal("Alpha", first.GetProperty("displayName").GetString());
        Assert.Equal("Do alpha", first.GetProperty("description").GetString());
        Assert.Equal(0, first.GetProperty("hidden").GetInt32());
        Assert.Equal("", first.GetProperty("icon").GetString());       // no staged dir → empty
        Assert.Equal("", first.GetProperty("icongray").GetString());
        Assert.Equal(1, arr[1].GetProperty("hidden").GetInt32());

        // The deliberate absences: no stats.txt (types unknowable), no images dir.
        Assert.False(File.Exists(Path.Combine(dir, "stats.txt")));
        Assert.False(File.Exists(Path.Combine(dir, "stats.json")));
        Assert.False(Directory.Exists(Path.Combine(dir, "achievement_images")));
    }

    [Fact]
    public void Write_With_Staged_Icons_References_And_Copies_Them()
    {
        string settings = Dir("settings2");
        string icons = Dir("icons");
        File.WriteAllText(Path.Combine(icons, "a.png"), "ICON-A");
        // a_gray.png deliberately NOT staged → that icon field must come out "".

        GoldbergSchemaFiles.Write(settings, Canonical, icons, "english", Fs);

        using var doc = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(settings, "achievements.json")));
        var first = doc.RootElement[0];
        Assert.Equal("achievement_images/a.png", first.GetProperty("icon").GetString());
        Assert.Equal("", first.GetProperty("icongray").GetString());   // unstaged → empty

        string images = Path.Combine(settings, "achievement_images");
        Assert.Equal("ICON-A", File.ReadAllText(Path.Combine(images, "a.png")));
        Assert.False(File.Exists(Path.Combine(images, "a_gray.png"))); // never copied
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not json")]
    [InlineData("""{"stats":[{"name":"s"}]}""")]
    [InlineData("""{"achievements":[]}""")]
    public void Write_No_Achievements_Writes_Nothing(string? json)
    {
        string dir = Dir("empty");
        GoldbergSchemaFiles.Write(dir, json, null, "english", Fs);
        Assert.False(File.Exists(Path.Combine(dir, "achievements.json")));
    }

    // ── Icon staging ────────────────────────────────────────────────

    private sealed class ImgHandler(Func<string, byte[]?> respond) : HttpMessageHandler
    {
        public readonly List<string> Urls = [];
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken ct)
        {
            string url = request.RequestUri!.ToString();
            Urls.Add(url);
            var bytes = respond(url);
            return Task.FromResult(bytes is null
                ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new ByteArrayContent(bytes) });
        }
    }

    [Fact]
    public async Task StageAsync_Downloads_Missing_And_Skips_Present()
    {
        var map = new Dictionary<string, string>
        {
            ["https://x/one.png"] = "one.png",
            ["https://x/two.png"] = "two.png",
        };
        string dir = Dir("stage");
        File.WriteAllText(Path.Combine(dir, "one.png"), "OLD"); // already staged → skip

        var handler = new ImgHandler(u => u.EndsWith("two.png") ? [1, 2, 3] : null);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://x") };
        await GoldbergSchemaIcons.StageAsync(map, dir, http, Fs);

        Assert.Equal("OLD", File.ReadAllText(Path.Combine(dir, "one.png"))); // untouched
        Assert.Equal([1, 2, 3], File.ReadAllBytes(Path.Combine(dir, "two.png")));
        Assert.Single(handler.Urls);                                        // only "two" fetched
        Assert.False(File.Exists(Path.Combine(dir, "two.png.part")));       // no litter
    }

    [Fact]
    public async Task StageAsync_Failure_Leaves_No_Partial_File()
    {
        var map = new Dictionary<string, string> { ["https://x/bad.png"] = "bad.png" };
        string dir = Dir("stagefail");
        var handler = new ImgHandler(_ => throw new HttpRequestException("boom"));
        using var http = new HttpClient(handler);
        await GoldbergSchemaIcons.StageAsync(map, dir, http, Fs);

        Assert.False(File.Exists(Path.Combine(dir, "bad.png")));
        Assert.False(File.Exists(Path.Combine(dir, "bad.png.part")));
        Assert.Empty(Directory.GetFiles(dir));
    }
}
