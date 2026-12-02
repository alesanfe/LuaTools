using System.IO;
using LuaTools.Application.Abstractions;
using LuaTools.Domain.Depots;
using LuaTools.Infrastructure.Downloads.DepotKeys;
using Xunit;

namespace LuaTools.Tests;

/// <summary>
/// LT-KEYS-002: the typed depot-key chain — priority order, first-writer-wins, per-source
/// provenance, consent toggle, and validation. Key material must never appear in diagnostics.
/// </summary>
public sealed class DepotKeyResolverTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "lt-keys-" + Guid.NewGuid().ToString("N"));

    private static readonly string KeyLua = new('a', 64);
    private static readonly string KeyLuaDisabled = new('d', 64);
    private static readonly string KeyVdf = new('b', 64);
    private static readonly string KeyVdfOnly = new('c', 64);
    private const string BadKey = "not-a-real-key";

    public void Dispose()
    {
        try { Directory.Delete(_tmp, recursive: true); } catch { /* best effort */ }
    }

    // ── Fixture: shared fake-Steam tree + isolated settings ──────────

    private readonly SteamFixture _fx;

    public DepotKeyResolverTests() => _fx = SteamFixture.Create(_tmp);

    private (SteamService steam, SettingsService settings) FakeSteam()
    {
        var settings = _fx.Settings(_tmp);
        return (_fx.SteamService(settings), settings);
    }

    private void WriteLua(long appId, string body) => _fx.WithLua(appId, body);

    private void WriteConfigVdf(params (long depot, string key)[] pairs) => _fx.WithDepotKeys(pairs);

    private static DepotKeyResolver Chain(SteamService steam, SettingsService? settings = null) =>
        new([
            new LuaDepotKeyProvider(steam),
            new ConfigVdfDepotKeyProvider(steam, settings),
        ]);

    // ── Priority and merge ───────────────────────────────────────────

    [Fact]
    public void Lua_Wins_Over_ConfigVdf_For_The_Same_Depot()
    {
        var (steam, settings) = FakeSteam();
        WriteLua(10, $"addappid(100, 1, \"{KeyLua}\")");
        WriteConfigVdf((100, KeyVdf), (200, KeyVdfOnly));

        var result = Chain(steam, settings).Resolve(10);

        Assert.Equal(KeyLua, result.Keys[100]);       // lua outranks config.vdf
        Assert.Equal(KeyVdfOnly, result.Keys[200]);   // config.vdf covers what lua lacks
        Assert.Equal(2, result.Keys.Count);
    }

    [Fact]
    public void Disabled_Lua_Entries_Still_Supply_Their_Key()
    {
        var (steam, settings) = FakeSteam();
        WriteLua(10, $"addappid(100)\n-- addappid(300, 1, \"{KeyLuaDisabled}\")");

        var result = Chain(steam, settings).Resolve(10);

        Assert.Equal(KeyLuaDisabled, result.Keys[300]); // depot switched off ≠ key lost
        Assert.DoesNotContain(100, result.Keys.Keys);   // keyless entry yields nothing
    }

    [Fact]
    public void Malformed_Lua_Key_Is_Skipped_And_ConfigVdf_Still_Supplies()
    {
        var (steam, settings) = FakeSteam();
        WriteLua(10, $"addappid(100, 1, \"{BadKey}\")");
        WriteConfigVdf((100, KeyVdf));

        var result = Chain(steam, settings).Resolve(10);

        Assert.Equal(KeyVdf, result.Keys[100]); // the bad lua value must not shadow a good key
        var luaNote = Assert.Single(result.Sources, s => s.ProviderId == "lua");
        Assert.Equal(0, luaNote.KeyCount);
    }

    // ── Provenance ───────────────────────────────────────────────────

    [Fact]
    public void Notes_Report_Each_Source_Status_And_Counts()
    {
        var (steam, settings) = FakeSteam();
        WriteLua(10, $"addappid(100, 1, \"{KeyLua}\")");
        WriteConfigVdf((100, KeyVdf), (200, KeyVdfOnly));

        var result = Chain(steam, settings).Resolve(10);

        var lua = Assert.Single(result.Sources, s => s.ProviderId == "lua");
        Assert.Equal(DepotKeySourceStatus.Ok, lua.Status);
        Assert.Equal(1, lua.KeyCount);
        var vdf = Assert.Single(result.Sources, s => s.ProviderId == "config-vdf");
        Assert.Equal(1, vdf.KeyCount); // 100 contributed nothing — lua already owns it
        Assert.Equal(new[] { "lua", "config-vdf" }, result.ContributingSources);
    }

    [Fact]
    public void Missing_Sources_Report_Unavailable_Not_Error()
    {
        var (steam, settings) = FakeSteam(); // no lua, no config.vdf

        var result = Chain(steam, settings).Resolve(10);

        Assert.Empty(result.Keys);
        Assert.All(result.Sources, s => Assert.Equal(DepotKeySourceStatus.Unavailable, s.Status));
    }

    [Fact]
    public void Disabled_Setting_Reports_Disabled_And_Reads_Nothing()
    {
        var (steam, settings) = FakeSteam();
        settings.LocalDepotKeys = false;
        WriteConfigVdf((100, KeyVdf));

        var result = Chain(steam, settings).Resolve(10);

        Assert.Empty(result.Keys);
        var vdf = Assert.Single(result.Sources, s => s.ProviderId == "config-vdf");
        Assert.Equal(DepotKeySourceStatus.Disabled, vdf.Status);
    }

    // ── Robustness ───────────────────────────────────────────────────

    [Fact]
    public void A_Throwing_Provider_Becomes_An_Unavailable_Note_Not_A_Crash()
    {
        var resolver = new DepotKeyResolver(
            [new ThrowingProvider(), new StaticProvider(50, KeyVdf)]);

        var result = resolver.Resolve(10);

        Assert.Equal(KeyVdf, result.Keys[50]);
        var note = Assert.Single(result.Sources, s => s.ProviderId == "boom");
        Assert.Equal(DepotKeySourceStatus.Unavailable, note.Status);
    }

    [Fact]
    public void Priority_Order_Is_Honored_Regardless_Of_Registration_Order()
    {
        var resolver = new DepotKeyResolver(
            [new StaticProvider(5, KeyVdf, id: "late", priority: 90),
             new StaticProvider(5, KeyLua, id: "early", priority: 1)]);

        var result = resolver.Resolve(10);

        Assert.Equal(KeyLua, result.Keys[5]);
        Assert.Equal("early", result.Sources[0].ProviderId);
    }

    [Fact]
    public void Diagnostics_Never_Contain_Key_Material()
    {
        var (steam, settings) = FakeSteam();
        WriteLua(10, $"addappid(100, 1, \"{BadKey}\")\naddappid(200, 1, \"{KeyLua}\")");
        WriteConfigVdf((100, KeyVdf));

        var result = Chain(steam, settings).Resolve(10);

        string all = string.Join("|", result.Sources.Select(s => $"{s.ProviderId}:{s.Diagnostic}"));
        foreach (var key in new[] { KeyLua, KeyVdf, KeyLuaDisabled, KeyVdfOnly, BadKey })
            Assert.DoesNotContain(key, all);
    }

    [Fact]
    public void Depot_Downloader_Service_Delegates_To_The_Chain()
    {
        var (steam, settings) = FakeSteam();
        WriteLua(10, $"addappid(100, 1, \"{KeyLua}\")");
        WriteConfigVdf((200, KeyVdfOnly));

        var svc = new DepotDownloaderService(gh: null!, steam, auth: null!, cache: null!,
            log: Microsoft.Extensions.Logging.Abstractions.NullLogger<DepotDownloaderService>.Instance,
            keyResolver: Chain(steam, settings));

        var keys = svc.ResolveKeys(10);
        Assert.Equal(KeyLua, keys[100]);
        Assert.Equal(KeyVdfOnly, keys[200]);

        var detailed = svc.ResolveKeysDetailed(10);
        Assert.Equal(new[] { "lua", "config-vdf" }, detailed.Sources.Select(s => s.ProviderId));
    }

    // ── Fakes ────────────────────────────────────────────────────────

    private sealed class StaticProvider(long depot, string key, string id = "static", int priority = 50)
        : IDepotKeyProvider
    {
        public string Id => id;
        public int Priority => priority;
        public DepotKeyResolution Resolve(long appId) =>
            new(new Dictionary<long, string> { [depot] = key }, DepotKeySourceStatus.Ok);
    }

    private sealed class ThrowingProvider : IDepotKeyProvider
    {
        public string Id => "boom";
        public int Priority => 1;
        public DepotKeyResolution Resolve(long appId) => throw new IOException("disk on fire");
    }
}
