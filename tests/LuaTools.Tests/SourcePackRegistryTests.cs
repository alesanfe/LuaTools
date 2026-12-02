using System.IO;
using LuaTools.Application.Sources;
using LuaTools.Infrastructure.Sources;
using Xunit;

namespace LuaTools.Tests;

/// <summary>
/// Source packs are user-supplied data that names fetch urls. These pin down the vetting: a file that
/// breaks a rule is refused with a reason, and one bad entry never takes the file's good ones with it.
/// </summary>
public sealed class SourcePackRegistryTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"lt-packs-{Guid.NewGuid():N}");
    private readonly SourcePackRegistry _reg;

    public SourcePackRegistryTests()
    {
        Directory.CreateDirectory(_dir);
        _reg = new SourcePackRegistry(_dir);
    }

    public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ } }

    private string Write(string fileName, string json)
    {
        string path = Path.Combine(_dir, fileName);
        File.WriteAllText(path, json);
        return path;
    }

    // The built-in ManifestHub pack always occupies Packs[0] with 6 sources — these helpers
    // expose only what the user's files contributed.
    private List<PackSource> UserSources => _reg.Sources.Skip(7).ToList();
    private LoadedPack UserPack => _reg.Packs[1];

    private static string Pack(string name, params string[] sources) => $$"""
        { "schema": 1, "name": "{{name}}", "sources": [{{string.Join(',', sources)}}] }
        """;

    private static string Source(string name, string kind = "manifestZip",
        string url = "https://example.com/{appid}.zip") =>
        $$"""{ "name": "{{name}}", "kind": "{{kind}}", "url": "{{url}}" }""";

    [Fact]
    public void EmptyFolder_LoadsOnlyTheBuiltinPack()
    {
        _reg.Reload(["Ryuu"]);
        Assert.Single(_reg.Packs); // the built-in ManifestHub mirrors pack
        Assert.Equal("(built-in)", _reg.Packs[0].FileName);
        Assert.Equal(7, _reg.Sources.Count); // 3 repos × lua+depot, plus the archive.org lua mirror
        Assert.Null(_reg.Packs[0].Error);
    }

    [Fact]
    public void BuiltinPack_Sources_Vet_Clean()
    {
        _reg.Reload(["Ryuu"]);
        var kinds = _reg.Sources.Select(s => s.Kind).ToList();
        Assert.Equal(4, kinds.Count(k => k == SourceKind.LuaFile));
        Assert.Equal(3, kinds.Count(k => k == SourceKind.DepotManifest));
        Assert.All(_reg.Sources, s =>
        {
            Assert.StartsWith("https://", s.Url, StringComparison.OrdinalIgnoreCase);
            // GitHub sources carry a jsDelivr mirror; archive.org is itself the alternate
            // failure domain, so it declares none.
            Assert.InRange(s.Mirrors.Count, 0, 1);
        });
    }

    [Fact]
    public void UserPack_CannotShadow_A_BuiltinName()
    {
        Write("shadow.json", Pack("Shadow", Source("steamtoolsapp-lua")));
        _reg.Reload(["Ryuu"]);
        Assert.Equal(7, _reg.Sources.Count); // user entry refused, builtins intact
        Assert.NotNull(_reg.Packs[1].Error);
    }

    [Fact]
    public void ValidPack_LoadsItsSources()
    {
        Write("mine.json", Pack("Mine",
            Source("example-zip", url: "https://example.com/{appid}.zip"),
            Source("example-lua", kind: "luaFile", url: "https://example.com/{appid}.lua")));

        _reg.Reload(["Ryuu"]);

        Assert.Equal(2, UserSources.Count);
        Assert.Equal(SourceKind.ManifestZip, UserSources[0].Kind);
        Assert.Equal(SourceKind.LuaFile, UserSources[1].Kind);
        Assert.Null(UserPack.Error);
    }

    [Fact]
    public void ReservedName_IsRefused()
    {
        Write("dup.json", Pack("Dup", Source("Ryuu")));

        _reg.Reload(["Ryuu"]);

        Assert.Empty(UserSources);
        Assert.Contains("already uses", UserPack.Error);
    }

    [Fact]
    public void NonHttps_IsRefused()
    {
        Write("plain.json", Pack("Plain", Source("o", url: "http://example.com/{appid}.zip")));

        _reg.Reload([]);

        Assert.Empty(UserSources);
        Assert.Contains("https", UserPack.Error);
    }

    [Fact]
    public void MissingAppIdToken_IsRefused()
    {
        Write("static.json", Pack("Static", Source("o", url: "https://example.com/file.zip")));

        _reg.Reload([]);

        Assert.Empty(UserSources);
        Assert.Contains("{appid}", UserPack.Error);
    }

    [Fact]
    public void UnknownKind_IsRefused()
    {
        Write("kind.json", Pack("Kind", Source("o", kind: "exe")));

        _reg.Reload([]);

        Assert.Empty(UserSources);
        Assert.Contains("unknown kind", UserPack.Error);
    }

    [Fact]
    public void FutureSchema_IsRefused()
    {
        Write("v2.json", """{ "schema": 2, "name": "V2", "sources": [] }""");

        _reg.Reload([]);

        Assert.Contains("newer LuaTools", UserPack.Error);
    }

    [Fact]
    public void BadEntry_DoesNotSinkGoodOnes()
    {
        Write("mixed.json", Pack("Mixed",
            Source("good-one"),
            Source("", url: "https://example.com/{appid}.zip")));

        _reg.Reload([]);

        Assert.Single(UserSources);
        Assert.Equal("good-one", UserSources[0].Name);
        Assert.NotNull(UserPack.Error);
    }

    [Fact]
    public void InvalidJson_ReportsParseError()
    {
        Write("broken.json", "{ not json");

        _reg.Reload([]);

        Assert.Equal(2, _reg.Packs.Count); // built-in + the broken user file
        Assert.NotNull(UserPack.Error);
    }

    [Fact]
    public void DepotManifest_NeedsDepotTokensNotAppId()
    {
        Write("depot.json", Pack("Depot",
            Source("good-depot", kind: "depotManifest",
                url: "https://example.com/{appid}/{depotid}_{manifestid}.manifest"),
            Source("bad-depot", kind: "depotManifest", url: "https://example.com/{appid}.manifest")));

        _reg.Reload([]);

        Assert.Single(UserSources);
        Assert.Equal("good-depot", UserSources[0].Name);
        Assert.Equal(SourceKind.DepotManifest, UserSources[0].Kind);
        Assert.Contains("{depotid}", UserPack.Error);
    }

    // ── Keyed sources (auth block) ──────────────────────────────────

    [Fact]
    public void KeyedSource_LoadsItsAuthDeclaration()
    {
        Write("keyed.json", Pack("Keyed",
            """{ "name": "ryuu-pack", "kind": "manifestZip", "url": "https://generator.ryuu.lol/api/download/{appid}?file_type=manifest", "auth": { "header": "X-Auth-Key", "key": "ryuu" } }"""));

        _reg.Reload([]);

        var src = Assert.Single(UserSources);
        Assert.NotNull(src.Auth);
        Assert.Equal("X-Auth-Key", src.Auth.Header);
        Assert.Null(src.Auth.Query);
        Assert.Equal("ryuu", src.Auth.KeyId);
    }

    [Fact]
    public void KeyedSource_QueryDelivery_Loads()
    {
        Write("keyed-q.json", Pack("KeyedQ",
            """{ "name": "tok", "kind": "luaFile", "url": "https://example.com/{appid}.lua", "auth": { "query": "auth_key", "key": "depotbox" } }"""));

        _reg.Reload([]);

        var src = Assert.Single(UserSources);
        Assert.Equal("auth_key", src.Auth!.Query);
        Assert.Null(src.Auth.Header);
    }

    [Fact]
    public void Auth_BothDeliveries_IsRefused()
    {
        Write("both.json", Pack("Both",
            """{ "name": "bad", "kind": "luaFile", "url": "https://example.com/{appid}.lua", "auth": { "header": "X-K", "query": "k", "key": "slot" } }"""));

        _reg.Reload([]);

        Assert.Empty(UserSources);
        Assert.Contains("exactly one", UserPack.Error);
    }

    [Fact]
    public void Auth_NoSecretSlot_IsRefused()
    {
        Write("nokey.json", Pack("NoKey",
            """{ "name": "bad", "kind": "luaFile", "url": "https://example.com/{appid}.lua", "auth": { "header": "X-K" } }"""));

        _reg.Reload([]);

        Assert.Empty(UserSources);
        Assert.Contains("secret slot", UserPack.Error);
    }

    [Fact]
    public void Auth_DirtyHeaderName_IsRefused()
    {
        Write("dirty.json", Pack("Dirty",
            "{ \"name\": \"bad\", \"kind\": \"luaFile\", \"url\": \"https://example.com/{appid}.lua\", \"auth\": { \"header\": \"X-K\\r\\nEvil\", \"key\": \"slot\" } }"));

        _reg.Reload([]);

        Assert.Empty(UserSources);
        Assert.Contains("invalid characters", UserPack.Error);
    }

    // ── Per-pack toggles ────────────────────────────────────────────

    [Fact]
    public void SetDisabled_RemovesPackSources_KeepsPackDeclared()
    {
        Write("mine.json", Pack("Mine",
            Source("one"), Source("two")));
        _reg.Reload([]);
        Assert.Equal(9, _reg.Sources.Count); // 7 built-in + 2 user

        _reg.SetDisabled("mine.json", true);

        Assert.Equal(7, _reg.Sources.Count);              // enabled set shrank immediately
        Assert.Equal(2, UserPack.Sources.Count);          // declared set intact for the UI
        Assert.True(_reg.IsDisabled("mine.json"));
        Assert.False(_reg.IsDisabled("other.json"));
    }

    [Fact]
    public void DisabledState_SurvivesReload_AndRegistryRestart()
    {
        Write("mine.json", Pack("Mine", Source("one")));
        _reg.Reload([]);
        _reg.SetDisabled("mine.json", true);

        _reg.Reload([]);                                   // same instance, fresh read
        Assert.Equal(7, _reg.Sources.Count);

        var fresh = new SourcePackRegistry(_dir);          // brand-new instance, same folder
        fresh.Reload([]);
        Assert.Equal(7, fresh.Sources.Count);              // state is on disk, not in memory
        Assert.True(fresh.IsDisabled("mine.json"));
    }

    [Fact]
    public void SetDisabled_CanSwitchBackOn()
    {
        Write("mine.json", Pack("Mine", Source("one")));
        _reg.Reload([]);
        _reg.SetDisabled("mine.json", true);
        Assert.Equal(7, _reg.Sources.Count);

        _reg.SetDisabled("mine.json", false);
        Assert.Equal(8, _reg.Sources.Count); // 7 built-in + the re-enabled user source
        Assert.False(_reg.IsDisabled("mine.json"));
    }

    [Fact]
    public void BuiltinPack_CannotBeDisabled()
    {
        _reg.Reload([]);
        Assert.Equal(7, _reg.Sources.Count);

        _reg.SetDisabled(SourcePackRegistry.BuiltinPackFileName, true);

        Assert.Equal(7, _reg.Sources.Count);               // no-op: the built-in has no file to switch off
        Assert.False(_reg.IsDisabled(SourcePackRegistry.BuiltinPackFileName));
    }

    [Fact]
    public void DisabledName_SurvivesPackRemoval()
    {
        // The off-switch is keyed by file name: deleting the pack keeps the name disabled,
        // so a pack re-added later under the same name stays off — what the user asked for.
        Write("mine.json", Pack("Mine", Source("one")));
        _reg.Reload([]);
        _reg.SetDisabled("mine.json", true);

        File.Delete(Path.Combine(_dir, "mine.json"));
        _reg.Reload([]);

        Assert.Equal(7, _reg.Sources.Count);
        Assert.True(_reg.IsDisabled("mine.json"));

        Write("mine.json", Pack("Mine", Source("one")));
        _reg.Reload([]);
        Assert.Equal(7, _reg.Sources.Count);               // still off after re-adding the file
    }
}
