using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using LuaTools.Infrastructure.Goldberg;
using SteamKit2;
using Xunit;

namespace LuaTools.Tests;

/// <summary>Steam Input controller-config pipeline: PICS published-file selection, the
/// keyless details fetch, and the VDF→preset-text conversion (SAC SaveControllerVdfObj port).</summary>
public sealed class GoldbergControllerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"lt-ctrl-{Guid.NewGuid():N}");

    public void Dispose() { try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ } }

    // ── KV builders (same shape as GoldbergSettingsWriterTests) ─────

    private static KeyValue Node(string name, string? value, params KeyValue[] children)
    {
        var kv = new KeyValue(name, value);
        foreach (var c in children) kv.Children.Add(c);
        return kv;
    }

    private static KeyValue Kv(string name, params KeyValue[] children) => Node(name, null, children);
    private static KeyValue Leaf(string name, string value) => Node(name, value);

    private static KeyValue AppInfoWithController(params KeyValue[] entries) =>
        Kv("appinfo", Kv("config", Kv("steamcontrollerconfigdetails", entries)));

    // ── SelectPublishedFileId ───────────────────────────────────────

    [Fact]
    public void SelectPublishedFileId_PrefersXbox360OverPs4()
    {
        var appInfo = AppInfoWithController(
            Kv("2125279140", Leaf("controller_type", "controller_ps4"), Leaf("enabled_branches", "default")),
            Kv("1172518660", Leaf("controller_type", "controller_xbox360"), Leaf("enabled_branches", "default")));

        Assert.Equal(1172518660ul, GoldbergControllerConfig.SelectPublishedFileId(appInfo));
    }

    [Fact]
    public void SelectPublishedFileId_SkipsBranchesWithoutDefault()
    {
        var appInfo = AppInfoWithController(
            Kv("111", Leaf("controller_type", "controller_xbox360"), Leaf("enabled_branches", "beta")),
            Kv("222", Leaf("controller_type", "controller_ps4"), Leaf("enabled_branches", "default, beta")));

        Assert.Equal(222ul, GoldbergControllerConfig.SelectPublishedFileId(appInfo));
    }

    [Fact]
    public void SelectPublishedFileId_IgnoresUnsupportedControllerTypes()
    {
        var appInfo = AppInfoWithController(
            Kv("333", Leaf("controller_type", "controller_vr_tracker"), Leaf("enabled_branches", "default")));

        Assert.Null(GoldbergControllerConfig.SelectPublishedFileId(appInfo));
    }

    [Fact]
    public void SelectPublishedFileId_NullWithoutConfigSection()
    {
        Assert.Null(GoldbergControllerConfig.SelectPublishedFileId(Kv("appinfo", Kv("common"))));
        Assert.Null(GoldbergControllerConfig.SelectPublishedFileId(null));
    }

    // ── ConvertPresets (VDF → preset files) ─────────────────────────

    /// <summary>Mini VDF exercising every SAC branch: digital (button_diamond), trigger
    /// (left_trigger), joystick_move (joystick), an inactive binding (skipped) and a preset
    /// named after no action category (skipped entirely).</summary>
    private const string MiniVdf = """
        "controller_mappings"
        {
            "version" "3"
            "actions"
            {
                "FPSControls" { }
                "MenuControls" { }
            }
            "group"
            {
                "id" "0"
                "mode" "four_buttons"
                "inputs"
                {
                    "button_A" { "activators" { "Full_Press" { "bindings" { "binding" "game_action FPSControls attack" } } } }
                    "button_B" { "activators" { "Full_Press" { "bindings" { "binding" "game_action FPSControls jump" } } } }
                }
            }
            "group"
            {
                "id" "1"
                "mode" "trigger"
                "inputs"
                {
                    "click" { "activators" { "Full_Press" { "bindings" { "binding" "game_action FPSControls reload" } } } }
                }
            }
            "group"
            {
                "id" "2"
                "mode" "joystick_move"
                "gameactions" { "FPSControls" "move" }
                "inputs"
                {
                    "button_X" { "activators" { "Full_Press" { "bindings" { "binding" "game_action FPSControls look" } } } }
                }
            }
            "group"
            {
                "id" "3"
                "mode" "dpad"
                "inputs"
                {
                    "dpad_north" { "activators" { "Full_Press" { "bindings" { "binding" "game_action MenuControls menu_up" } } } }
                }
            }
            "preset"
            {
                "id" "0"
                "name" "FPSControls"
                "group_source_bindings"
                {
                    "0" "button_diamond active"
                    "1" "left_trigger active"
                    "2" "joystick active"
                    "3" "dpad inactive"
                }
            }
            "preset"
            {
                "id" "1"
                "name" "NotACategory"
                "group_source_bindings" { "0" "button_diamond active" }
            }
        }
        """;

    [Fact]
    public void ConvertPresets_DigitalTriggerJoystick_AllBind()
    {
        var presets = GoldbergControllerVdf.ConvertPresets(MiniVdf);

        Assert.Single(presets.Keys);
        var fps = presets["FPSControls"];
        // Digital group via button_diamond: keymap buttons → tokens.
        Assert.Contains("attack=A\n", fps);
        Assert.Contains("jump=B\n", fps);
        // Trigger group via left_trigger: every input forced to DLTRIGGER.
        Assert.Contains("reload=DLTRIGGER\n", fps);
        // Joystick_move: gameactions → suffixed pseudo-binding; inputs → forced LSTICK.
        Assert.Contains("move=LJOY=joystick_move\n", fps);
        Assert.Contains("look=LSTICK\n", fps);
        // "dpad inactive" never contributes — menu_up must not appear.
        Assert.DoesNotContain("menu_up", fps);
        // Non-category preset produced nothing.
        Assert.DoesNotContain("NotACategory", presets.Keys);
    }

    [Fact]
    public void ConvertPresets_MultiBindingAction_JoinsSorted()
    {
        const string vdf = """
            "controller_mappings"
            {
                "actions" { "FPSControls" { } }
                "group"
                {
                    "id" "0" "mode" "four_buttons"
                    "inputs"
                    {
                        "button_B" { "activators" { "Full_Press" { "bindings" { "binding" "game_action FPSControls fire" } } } }
                        "button_A" { "activators" { "Full_Press" { "bindings" { "binding" "game_action FPSControls fire" } } } }
                    }
                }
                "preset"
                {
                    "name" "FPSControls"
                    "group_source_bindings" { "0" "button_diamond active" }
                }
            }
            """;

        var presets = GoldbergControllerVdf.ConvertPresets(vdf);
        Assert.Contains("fire=A,B\n", presets["FPSControls"]);
    }

    [Fact]
    public void ConvertPresets_DuplicateGroups_PromoteToArray()
    {
        // Real VDFs repeat "group"/"preset" keys — the JSON view must see arrays, not lose entries.
        const string vdf = """
            "controller_mappings"
            {
                "actions" { "FPSControls" { } }
                "group" { "id" "0" "mode" "four_buttons" "inputs" { "button_A" { "activators" { "Full_Press" { "bindings" { "binding" "game_action FPSControls one" } } } } } }
                "group" { "id" "1" "mode" "four_buttons" "inputs" { "button_B" { "activators" { "Full_Press" { "bindings" { "binding" "game_action FPSControls two" } } } } } }
                "preset" { "name" "FPSControls" "group_source_bindings" { "0" "button_diamond active" "1" "button_diamond active" } }
            }
            """;

        var fps = GoldbergControllerVdf.ConvertPresets(vdf)["FPSControls"];
        Assert.Contains("one=A\n", fps);
        Assert.Contains("two=B\n", fps);
    }

    [Fact]
    public void ConvertPresets_Garbage_ReturnsEmpty()
    {
        Assert.Empty(GoldbergControllerVdf.ConvertPresets(""));
        Assert.Empty(GoldbergControllerVdf.ConvertPresets("not vdf at all"));
        Assert.Empty(GoldbergControllerVdf.ConvertPresets("\"controller_mappings\" { }"));
    }

    // ── Write ───────────────────────────────────────────────────────

    [Fact]
    public void Write_PresetsLandUnderController_SanitizesNames()
    {
        Directory.CreateDirectory(_root);
        var presets = new Dictionary<string, string>
        {
            ["FPSControls"] = "attack=A\n",
            ["../evil"] = "x=y\n",
        };

        GoldbergControllerConfig.Write(_root, presets, LuaTools.Infrastructure.FileSystem.PhysicalFileSystem.Instance);

        Assert.True(File.Exists(Path.Combine(_root, "controller", "FPSControls.txt")));
        Assert.Equal("attack=A\n", File.ReadAllText(Path.Combine(_root, "controller", "FPSControls.txt")));
        // "../evil" must not escape the controller dir.
        Assert.False(File.Exists(Path.Combine(_root, "evil.txt")));
        Assert.False(File.Exists(Path.Combine(_root, "controller", "..", "evil.txt")));
    }

    // ── FetchPresetsAsync (keyless details → CDN VDF) ───────────────

    private sealed class RoutingHandler(Dictionary<string, Func<HttpResponseMessage>> routes)
        : HttpMessageHandler
    {
        public List<string> Requests = [];
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken ct)
        {
            var url = request.RequestUri!.ToString();
            Requests.Add($"{request.Method} {url}");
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

    private static HttpResponseMessage Text(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "text/plain"),
    };

    [Fact]
    public async Task FetchPresetsAsync_DetailsThenVdf_ReturnsPresets()
    {
        var details = """
            {"response":{"publishedfiledetails":[{"file_url":"https://cdn.steamusercontent.com/cc_controller_config.vdf"}]}}
            """;
        var handler = new RoutingHandler(new Dictionary<string, Func<HttpResponseMessage>>(StringComparer.Ordinal)
        {
            ["GetPublishedFileDetails"] = () => Json(details),
            ["cdn.steamusercontent.com"] = () => Text(MiniVdf),
        });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.steampowered.com") };

        var presets = await GoldbergControllerConfig.FetchPresetsAsync(1172518660ul, http);

        Assert.NotNull(presets);
        Assert.True(presets!.ContainsKey("FPSControls"));
        Assert.Contains(handler.Requests, r => r.StartsWith("POST", StringComparison.Ordinal)
            && r.Contains("GetPublishedFileDetails", StringComparison.Ordinal));
    }

    [Fact]
    public async Task FetchPresetsAsync_Details404_ReturnsNull()
    {
        var handler = new RoutingHandler(new Dictionary<string, Func<HttpResponseMessage>>(StringComparer.Ordinal)
        {
            ["GetPublishedFileDetails"] = () => new HttpResponseMessage(HttpStatusCode.NotFound),
        });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.steampowered.com") };

        Assert.Null(await GoldbergControllerConfig.FetchPresetsAsync(1ul, http));
        // Only the details call — no CDN fetch attempted.
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task FetchPresetsAsync_VdfWithoutPresets_ReturnsNull()
    {
        var details = """
            {"response":{"publishedfiledetails":[{"file_url":"https://cdn.steamusercontent.com/x.vdf"}]}}
            """;
        var handler = new RoutingHandler(new Dictionary<string, Func<HttpResponseMessage>>(StringComparer.Ordinal)
        {
            ["GetPublishedFileDetails"] = () => Json(details),
            ["cdn.steamusercontent.com"] = () => Text("garbage"),
        });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.steampowered.com") };

        Assert.Null(await GoldbergControllerConfig.FetchPresetsAsync(1ul, http));
    }
}
