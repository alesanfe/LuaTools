using System.IO;
using System.Text.Json;
using LuaTools.Infrastructure.Platform;
using LuaTools.Infrastructure.Processes;
using SteamKit2;
using Xunit;

namespace LuaTools.Tests;

/// <summary>
/// The steam_settings generator mirrors what SAC's EMUGameInfo produces, but sourced from the
/// PICS appinfo KV (anonymous CM) instead of the keyed Web API. These cover the KV→flat-data
/// extraction and the file tree — the part that must never write files Goldberg would misread.
/// </summary>
public sealed class GoldbergSettingsWriterTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"lt-gold-{Guid.NewGuid():N}");

    public void Dispose() { try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ } }

    // ── KV builders ────────────────────────────────────────────────

    private static KeyValue Node(string name, string? value, params KeyValue[] children)
    {
        var kv = new KeyValue(name, value);
        foreach (var c in children) kv.Children.Add(c);
        return kv;
    }

    private static KeyValue Kv(string name, params KeyValue[] children) => Node(name, null, children);
    private static KeyValue Leaf(string name, string value) => Node(name, value);

    /// <summary>Appinfo shaped like real PICS output: common.supported_languages with per-lang
    /// supported flags, extended.listofdlc csv, depots with numeric ids + branches + dlcappid.</summary>
    private static KeyValue AppInfoTree() => Kv("appinfo",
        Kv("common",
            Leaf("name", "Test Game"),
            Kv("supported_languages",
                Kv("english", Leaf("supported", "1")),
                Kv("schinese", Leaf("supported", "0")),   // not supported → filtered out
                Kv("french", Leaf("supported", "true")))),
        Kv("extended", Leaf("listofdlc", "111, 222")),
        Kv("depots",
            Kv("100", Leaf("dlcappid", "333")),
            Kv("200"),
            Kv("branches",
                Kv("public",
                    Leaf("description", ""), Leaf("pwdrequired", "0"),
                    Leaf("buildid", "123"), Leaf("timeupdated", "456")),
                Kv("beta",
                    Leaf("pwdrequired", "1"), Leaf("buildid", "124")))));

    // ── Extraction ─────────────────────────────────────────────────

    [Fact]
    public void TryExtract_Null_ReturnsNull()
    {
        Assert.Null(GoldbergSettingsWriter.TryExtract(null));
    }

    [Fact]
    public void TryExtract_TreeWithoutKnownSections_ReturnsNull()
    {
        Assert.Null(GoldbergSettingsWriter.TryExtract(Kv("appinfo", Kv("unrelated", Leaf("x", "1")))));
    }

    [Fact]
    public void TryExtract_ParsesLanguagesDepotsDlcsBranches()
    {
        var info = GoldbergSettingsWriter.TryExtract(AppInfoTree());

        Assert.NotNull(info);
        Assert.Equal(["english", "french"], info.Languages);          // schinese filtered out
        Assert.Equal([100u, 200u], info.DepotIds);                    // "branches" not a depot
        Assert.Equal([333u, 111u, 222u], info.DlcIds);                // depot dlcappid + listofdlc, deduped
        Assert.Equal(2, info.Branches.Count);
        Assert.Equal("public", info.Branches[0].Name);
        Assert.False(info.Branches[0].IsProtected);
        Assert.Equal(123u, info.Branches[0].BuildId);
        Assert.True(info.Branches[1].IsProtected);                    // pwdrequired=1
    }

    // ── Writing ────────────────────────────────────────────────────

    [Fact]
    public void Write_ProducesCoreFiles_AndAppInfoFiles()
    {
        string dir = Path.Combine(_root, "settings");
        var info = GoldbergSettingsWriter.TryExtract(AppInfoTree())!;

        GoldbergSettingsWriter.Write(dir, 730, info, "english",
            id => id == 111 ? "DLC One" : null, PhysicalFileSystem.Instance);

        Assert.Equal("730", File.ReadAllText(Path.Combine(dir, "steam_appid.txt")));

        string user = File.ReadAllText(Path.Combine(dir, "configs.user.ini"));
        Assert.Contains("[user::general]", user);
        Assert.Contains("language=english", user);
        Assert.Contains("account_steamid=76561197960287930", user);

        Assert.Contains("[main::connectivity]", File.ReadAllText(Path.Combine(dir, "configs.main.ini")));
        Assert.Contains("enable_experimental_overlay=0",
            File.ReadAllText(Path.Combine(dir, "configs.overlay.ini")));

        Assert.Equal("english\nfrench",
            File.ReadAllText(Path.Combine(dir, "supported_languages.txt")));
        Assert.Equal("100\n200", File.ReadAllText(Path.Combine(dir, "depots.txt")));

        using var branches = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "branches.json")));
        Assert.Equal(2, branches.RootElement.GetArrayLength());
        Assert.Equal("public", branches.RootElement[0].GetProperty("name").GetString());
        Assert.Equal(123, branches.RootElement[0].GetProperty("build_id").GetInt32());
        Assert.False(branches.RootElement[0].GetProperty("protected").GetBoolean());

        string app = File.ReadAllText(Path.Combine(dir, "configs.app.ini"));
        Assert.Contains("[app::dlcs]", app);
        Assert.Contains("unlock_all=0", app);
        Assert.Contains("111=DLC One", app);                          // resolver hit
        Assert.Contains("222=Unknown Steam app 222", app);            // resolver miss → SAC fallback
        Assert.Contains("333=Unknown Steam app 333", app);
    }

    [Fact]
    public void Write_NullAppInfo_WritesOnlyCoreFiles()
    {
        string dir = Path.Combine(_root, "bare");
        GoldbergSettingsWriter.Write(dir, 730, null, "english", null, PhysicalFileSystem.Instance);

        Assert.True(File.Exists(Path.Combine(dir, "steam_appid.txt")));
        Assert.True(File.Exists(Path.Combine(dir, "configs.user.ini")));
        // No KV → none of the derived files; configs.app.ini stays absent so Goldberg keeps
        // its unlock_all=1 default rather than an empty explicit DLC list.
        Assert.False(File.Exists(Path.Combine(dir, "configs.app.ini")));
        Assert.False(File.Exists(Path.Combine(dir, "supported_languages.txt")));
        Assert.False(File.Exists(Path.Combine(dir, "depots.txt")));
        Assert.False(File.Exists(Path.Combine(dir, "branches.json")));
    }

    [Fact]
    public void Write_AppInfoWithoutDlcs_OmitsConfigsAppIni()
    {
        string dir = Path.Combine(_root, "nodlc");
        var info = new GoldbergSettingsWriter.AppInfo(["english"], [100], [], []);
        GoldbergSettingsWriter.Write(dir, 730, info, "english", null, PhysicalFileSystem.Instance);

        Assert.True(File.Exists(Path.Combine(dir, "supported_languages.txt")));
        Assert.False(File.Exists(Path.Combine(dir, "configs.app.ini")));
    }

    [Fact]
    public void LanguageName_ReturnsKnownGoldbergName()
    {
        string name = GoldbergSettingsWriter.LanguageName();
        Assert.Contains(name, new[]
        {
            "arabic", "bulgarian", "schinese", "tchinese", "czech", "danish", "dutch",
            "english", "finnish", "french", "german", "greek", "hungarian", "italian",
            "japanese", "koreana", "norwegian", "polish", "portuguese", "brazilian",
            "romanian", "russian", "spanish", "latam", "swedish", "thai", "turkish",
            "ukrainian", "vietnamese",
        });
    }
}
