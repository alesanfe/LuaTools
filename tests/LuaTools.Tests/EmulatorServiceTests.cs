using System.IO;
using LuaTools.Infrastructure.Processes;
using Xunit;

namespace LuaTools.Tests;

/// <summary>
/// The emulator deploy is pure file work once the payload folder exists: steam_api*.dll swap with
/// a one-time .bak, steam_appid.txt marker, and .bak restore on revert. These run against real
/// temp dirs — the interesting behavior IS the filesystem semantics.
/// </summary>
public sealed class EmulatorServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"lt-emu-{Guid.NewGuid():N}");
    private readonly string _game;
    private readonly string _payload;
    private readonly EmulatorService _svc;

    public EmulatorServiceTests()
    {
        _game = Path.Combine(_root, "game");
        _payload = Path.Combine(_root, "payload");
        Directory.CreateDirectory(_game);
        Directory.CreateDirectory(_payload);

        // Fake SAC bundle layout: Goldberg/regular/{x64,x86}/steam_api*.dll
        string x64 = Path.Combine(_payload, "Goldberg", "regular", "x64");
        string x86 = Path.Combine(_payload, "Goldberg", "regular", "x86");
        Directory.CreateDirectory(x64);
        Directory.CreateDirectory(x86);
        File.WriteAllBytes(Path.Combine(x64, "steam_api64.dll"), [1, 2, 3, 4]);
        File.WriteAllBytes(Path.Combine(x86, "steam_api.dll"), [5, 6, 7, 8]);

        // The service only needs library.GetInstallDir for the public entry points; ApplyCore/
        // RevertCore/FindTargets take the folder directly. A null library is fine here.
        _svc = new EmulatorService(null!, null!);
    }

    public void Dispose() { try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ } }

    private string WriteGameDll(string rel, byte[] content)
    {
        string path = Path.Combine(_game, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
        return path;
    }

    [Fact]
    public void ApplyCore_SwapsDlls_BackupsOnce_WritesAppId()
    {
        string dll64 = WriteGameDll("bin/steam_api64.dll", [9, 9, 9]);
        string dll86 = WriteGameDll("steam_api.dll", [8, 8]);

        var result = _svc.ApplyCore(_game, _payload, 730);

        Assert.Equal(2, result.Patched);
        Assert.Equal(0, result.Skipped);
        Assert.Equal(2, result.Total);
        Assert.False(result.Failed);

        // Live dlls now carry the emu payload bytes.
        Assert.Equal([1, 2, 3, 4], File.ReadAllBytes(dll64));
        Assert.Equal([5, 6, 7, 8], File.ReadAllBytes(dll86));

        // Originals preserved exactly once.
        Assert.Equal([9, 9, 9], File.ReadAllBytes(dll64 + ".bak"));
        Assert.Equal([8, 8], File.ReadAllBytes(dll86 + ".bak"));

        // Appid marker beside each dll.
        Assert.Equal("730", File.ReadAllText(Path.Combine(_game, "bin", "steam_appid.txt")));
        Assert.Equal("730", File.ReadAllText(Path.Combine(_game, "steam_appid.txt")));
    }

    [Fact]
    public void ApplyCore_Reapply_KeepsOriginalBak()
    {
        string dll = WriteGameDll("steam_api64.dll", [9, 9, 9]);
        _svc.ApplyCore(_game, _payload, 730);
        File.WriteAllBytes(dll, [7, 7]); // user "re-patched" or modified the live dll

        _svc.ApplyCore(_game, _payload, 730);

        Assert.Equal([9, 9, 9], File.ReadAllBytes(dll + ".bak")); // .bak still the TRUE original
        Assert.Equal([1, 2, 3, 4], File.ReadAllBytes(dll));      // live is emu again
    }

    [Fact]
    public void ApplyCore_NoSteamApiDlls_PatchesNothing()
    {
        WriteGameDll("game.exe.dir/readme.txt", [1]);
        var result = _svc.ApplyCore(_game, _payload, 730);
        Assert.Equal(0, result.Total);
        Assert.False(result.Failed);
    }

    [Fact]
    public void ApplyCore_MissingPayload_SkipsThatArch()
    {
        File.Delete(Path.Combine(_payload, "Goldberg", "regular", "x64", "steam_api64.dll"));
        string dll64 = WriteGameDll("steam_api64.dll", [9]);
        string dll86 = WriteGameDll("steam_api.dll", [8]);

        var result = _svc.ApplyCore(_game, _payload, 730);

        Assert.Equal(1, result.Patched);
        Assert.Equal(1, result.Skipped);
        Assert.Equal([9], File.ReadAllBytes(dll64));   // untouched — no payload for it
        Assert.Equal([5, 6, 7, 8], File.ReadAllBytes(dll86));
    }

    [Fact]
    public void RevertCore_RestoresBaks()
    {
        string dll = WriteGameDll("steam_api64.dll", [9, 9, 9]);
        _svc.ApplyCore(_game, _payload, 730);
        Assert.Equal([1, 2, 3, 4], File.ReadAllBytes(dll));

        var result = _svc.RevertCore(_game);

        Assert.Equal(1, result.Patched);   // restored count rides the Patched slot
        Assert.False(File.Exists(dll + ".bak"));
        Assert.Equal([9, 9, 9], File.ReadAllBytes(dll));
    }

    [Fact]
    public void ApplyCore_WritesSteamSettings_BesideEachDll()
    {
        WriteGameDll("bin/steam_api64.dll", [9]);
        WriteGameDll("steam_api.dll", [8]);

        _svc.ApplyCore(_game, _payload, 730);

        foreach (string dir in new[] { _game, Path.Combine(_game, "bin") })
        {
            string settings = Path.Combine(dir, "steam_settings");
            Assert.True(Directory.Exists(settings));
            Assert.Equal("730", File.ReadAllText(Path.Combine(settings, "steam_appid.txt")));
            Assert.Contains("[user::general]",
                File.ReadAllText(Path.Combine(settings, "configs.user.ini")));
        }
    }

    [Fact]
    public void ApplyCore_PreservesExistingSteamSettings()
    {
        string dll = WriteGameDll("steam_api64.dll", [9]);
        string settings = Path.Combine(_game, "steam_settings");
        Directory.CreateDirectory(settings);
        string keep = Path.Combine(settings, "my_config.txt");
        File.WriteAllText(keep, "user-owned");

        _svc.ApplyCore(_game, _payload, 730);

        Assert.Equal("user-owned", File.ReadAllText(keep));      // untouched
        Assert.False(File.Exists(Path.Combine(settings, "configs.user.ini"))); // dir skipped wholesale
        Assert.Equal([9], File.ReadAllBytes(dll + ".bak"));       // dll swap still happened
    }

    [Fact]
    public void ApplyCore_WithSchema_WritesAchievements_And_Icons()
    {
        WriteGameDll("steam_api64.dll", [9]);
        string icons = Path.Combine(_root, "icons");
        Directory.CreateDirectory(icons);
        File.WriteAllText(Path.Combine(icons, "a.png"), "ICON");

        const string schema = """
            {"achievements":[{"name":"ACH_A","displayName":"Alpha","description":"Do it",
                "hidden":0,"icon":"https://cdn.x/a.png","icongray":"https://cdn.x/missing.png"}]}
            """;
        _svc.ApplyCore(_game, _payload, 730, schemaJson: schema, schemaIconDir: icons);

        string settings = Path.Combine(_game, "steam_settings");
        string json = File.ReadAllText(Path.Combine(settings, "achievements.json"));
        Assert.Contains("\"ACH_A\"", json);
        Assert.Contains("achievement_images/a.png", json);
        Assert.DoesNotContain("missing.png", json);               // unstaged icon → empty field
        Assert.Equal("ICON", File.ReadAllText(
            Path.Combine(settings, "achievement_images", "a.png")));
        Assert.False(File.Exists(Path.Combine(settings, "stats.txt"))); // types unknowable — never guessed
    }

    [Fact]
    public void ApplyCore_WithSchema_NoIcons_Still_WritesAchievements()
    {
        WriteGameDll("steam_api64.dll", [9]);
        const string schema = """{"achievements":[{"name":"ACH_B","hidden":1}]}""";
        _svc.ApplyCore(_game, _payload, 730, schemaJson: schema);

        string settings = Path.Combine(_game, "steam_settings");
        Assert.Contains("\"ACH_B\"",
            File.ReadAllText(Path.Combine(settings, "achievements.json")));
        Assert.False(Directory.Exists(Path.Combine(settings, "achievement_images")));
    }

    [Fact]
    public void ApplyCore_InvalidSchema_WritesNoAchievementFile()
    {
        WriteGameDll("steam_api64.dll", [9]);
        _svc.ApplyCore(_game, _payload, 730, schemaJson: """{"stats":[{"name":"s"}]}""");

        string settings = Path.Combine(_game, "steam_settings");
        Assert.True(Directory.Exists(settings));                   // base files still written
        Assert.False(File.Exists(Path.Combine(settings, "achievements.json")));
    }

    [Fact]
    public void ApplyCore_WithInventory_WritesItemsPair()
    {
        WriteGameDll("steam_api64.dll", [9]);
        const string items = """{"2001":{"name":"Foster Bundle","tradable":"false","item_quality":"0"}}""";

        _svc.ApplyCore(_game, _payload, 730, inventoryJson: items);

        string settings = Path.Combine(_game, "steam_settings");
        Assert.Contains("\"2001\"", File.ReadAllText(Path.Combine(settings, "items.json")));
        // Fallback inventory in the emu's {itemId:{definition,quantity}} shape.
        string fallback = File.ReadAllText(Path.Combine(settings, "default_items.json"));
        Assert.Contains("\"definition\":2001", fallback);
        Assert.Contains("\"quantity\":1", fallback);
    }

    [Fact]
    public void ApplyCore_WithControllerPresets_WritesPresetFiles()
    {
        WriteGameDll("steam_api64.dll", [9]);
        var presets = new Dictionary<string, string>
        {
            ["FPSControls"] = "attack=A\njump=B\n",
        };

        _svc.ApplyCore(_game, _payload, 730, controllerPresets: presets);

        string ctrl = Path.Combine(_game, "steam_settings", "controller");
        Assert.Equal("attack=A\njump=B\n",
            File.ReadAllText(Path.Combine(ctrl, "FPSControls.txt")));
    }

    [Fact]
    public void ApplyCore_NullEnrichment_WritesNoExtraFiles()
    {
        WriteGameDll("steam_api64.dll", [9]);
        _svc.ApplyCore(_game, _payload, 730);

        string settings = Path.Combine(_game, "steam_settings");
        Assert.False(File.Exists(Path.Combine(settings, "items.json")));
        Assert.False(File.Exists(Path.Combine(settings, "default_items.json")));
        Assert.False(Directory.Exists(Path.Combine(settings, "controller")));
    }

    [Fact]
    public void FindTargets_FindsNested_IgnoresBaksAndLookalikes()
    {
        WriteGameDll("a/steam_api64.dll", [1]);
        WriteGameDll("b/c/steam_api.dll", [2]);
        WriteGameDll("steam_api64.dll.bak", [3]);       // backup — must not match
        WriteGameDll("steam_api_fake.dll", [4]);        // lookalike — PayloadRelPath rejects
        WriteGameDll("other.dll", [5]);

        var targets = _svc.FindTargets(_game);

        Assert.Equal(2, targets.Count);
        Assert.Contains(targets, t => t.EndsWith("steam_api64.dll", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(targets, t => t.EndsWith("steam_api.dll", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void PayloadRelPath_MapsBothArches_RejectsOthers()
    {
        Assert.Contains("x64", EmulatorService.PayloadRelPath("steam_api64.dll")!);
        Assert.Contains("x86", EmulatorService.PayloadRelPath("steam_api.dll")!);
        Assert.Null(EmulatorService.PayloadRelPath("steam_api.dll.bak"));
        Assert.Null(EmulatorService.PayloadRelPath("d3d11.dll"));
    }
}
