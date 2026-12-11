using System.IO;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LuaTools.Tests;

/// <summary>
/// The repair pass end to end against a throwaway Steam install. The assertions focus on what it
/// leaves behind: no overwrite without a backup, no touching a healthy install, no invented entry
/// for a folder that is not plainly the game.
/// </summary>
public sealed class InstallStateRepairRoundTripTests : IDisposable
{
    private const long AppId = 424242;
    private const string InstallDir = "Some Game";

    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "lt-repair-" + Guid.NewGuid().ToString("N"));
    private readonly SteamFixture _fx;
    private readonly InstallStateRepairService _repair;

    private string SteamApps => _fx.SteamApps;
    private string Common => _fx.CommonDir;
    private string Acf => _fx.ManifestPath(AppId);

    public InstallStateRepairRoundTripTests()
    {
        _fx = SteamFixture.Create(_tmp);
        WriteMainLibraryIndex();

        var settings = _fx.Settings(_tmp);
        var steam = _fx.SteamService(settings);
        var library = _fx.Libraries(steam);
        var atomic = new AtomicFileWriter();
        var acfStore = new AppManifestStore(atomic, new ResourceLockService());
        _repair = new InstallStateRepairService(
            steam, library, acfStore, atomic, NullLogger<InstallStateRepairService>.Instance);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tmp, recursive: true); } catch { }
        GC.SuppressFinalize(this);
    }

    private void WriteMainLibraryIndex()
    {
        string escaped = _fx.Root.Replace("\\", "\\\\");
        File.WriteAllText(Path.Combine(SteamApps, "libraryfolders.vdf"),
            "\"libraryfolders\"\n{\n\t\"0\"\n\t{\n\t\t\"path\"\t\t\"" + escaped +
            "\"\n\t\t\"apps\"\n\t\t{\n\t\t}\n\t}\n}\n");
    }

    private string GameFolder(string name = InstallDir + "s")
    {
        string dir = Path.Combine(Common, name);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "game.exe"), "MZ");
        File.WriteAllText(Path.Combine(dir, "data.pak"), new string('x', 512));
        return dir;
    }

    private Task<InstallStateRepairResult> Run() =>
        _repair.RepairCoreAsync(AppId, InstallDir, "game.exe", "Some Game");

    [Fact]
    public async Task AdoptsTheFolderUnderItsRealName()
    {
        GameFolder();

        var result = await Run();

        Assert.True(result.Repaired, result.Reason);
        Assert.True(File.Exists(Acf));
        Assert.Contains("\"installdir\"\t\t\"Some Games\"", File.ReadAllText(Acf));
        Assert.Contains("\"StateFlags\"\t\t\"4\"", File.ReadAllText(Acf));
    }

    [Fact]
    public async Task TheResolvedFolderIsReturned()
    {
        string dir = GameFolder();

        Assert.Equal(dir, (await Run()).InstallDir);
    }

    [Fact]
    public async Task SizesTheRealFolder()
    {
        GameFolder();

        await Run();

        // 512 bytes of pak plus the 2-byte exe.
        Assert.Contains("\"SizeOnDisk\"\t\t\"514\"", File.ReadAllText(Acf));
    }

    [Fact]
    public async Task AddsTheAppToTheLibraryIndex()
    {
        GameFolder();

        await Run();

        string vdf = File.ReadAllText(Path.Combine(SteamApps, "libraryfolders.vdf"));
        Assert.Contains($"\"{AppId}\"", vdf);
    }

    [Fact]
    public async Task WritesTheAppIdForLaunchesOutsideSteam()
    {
        string dir = GameFolder();

        await Run();

        Assert.Equal(AppId.ToString(), File.ReadAllText(Path.Combine(dir, "steam_appid.txt")));
    }

    [Fact]
    public async Task ClearsOrphanedStaging()
    {
        GameFolder();
        string staging = Path.Combine(SteamApps, "downloading", AppId.ToString());
        Directory.CreateDirectory(staging);
        File.WriteAllText(Path.Combine(staging, "half.bin"), "x");

        await Run();

        Assert.False(Directory.Exists(staging));
    }

    [Fact]
    public async Task BacksUpAnExistingManifestBeforeReplacingIt()
    {
        GameFolder();
        File.WriteAllText(Acf, "\"AppState\"\n{\n\t\"StateFlags\"\t\t\"1538\"\n}\n");

        var result = await Run();

        Assert.True(result.Repaired, result.Reason);
        Assert.NotEmpty(Directory.GetFiles(SteamApps, "*.bak-*"));
        Assert.Contains("\"StateFlags\"\t\t\"4\"", File.ReadAllText(Acf));
    }

    [Fact]
    public async Task LeavesAnAlreadyInstalledGameAlone()
    {
        GameFolder();
        File.WriteAllText(Acf,
            "\"AppState\"\n{\n\t\"appid\"\t\t\"424242\"\n\t\"StateFlags\"\t\t\"4\"\n" +
            "\t\"installdir\"\t\t\"Some Games\"\n\t\"buildid\"\t\t\"1\"\n}\n");

        var result = await Run();

        Assert.False(result.Repaired);
        Assert.Equal("already-installed", result.Reason);
        Assert.Single(Directory.GetFiles(SteamApps, "appmanifest_*.acf"));
        Assert.Empty(Directory.GetFiles(SteamApps, "*.bak-*"));
    }

    [Fact]
    public async Task ReportsWhenThereIsNoFolderToAdopt()
    {
        var result = await Run();

        Assert.False(result.Repaired);
        Assert.Equal("no-candidate", result.Reason);
        Assert.False(File.Exists(Acf));
    }

    [Fact]
    public async Task ReportsWhenTheFolderHasNoGameInIt()
    {
        Directory.CreateDirectory(Path.Combine(Common, InstallDir + "s"));

        Assert.Equal("no-candidate", (await Run()).Reason);
    }

    [Fact]
    public async Task RegistersAReferencedSharedDepotOnItsOwner()
    {
        GameFolder();
        _fx.WithApp(228980, name: "Steamworks Common Redistributables",
            installDir: "Steamworks Common Redistributables", buildId: 100);
        _fx.WithLua(AppId,
            $"-- Build: 777\naddappid({AppId}, 1, \"aaa\")\n" +
            "addappid(228988, 1, \"bbb\") -- VC 2019 Redist (Shared from App 228980)\n" +
            "-- setManifestid(228988, \"6645201662696499616\", 29212173)\n");

        var result = await Run();

        Assert.True(result.Repaired, result.Reason);
        string ownerText = File.ReadAllText(_fx.ManifestPath(228980));
        Assert.Contains("\"228988\"", ownerText);
        Assert.Contains("6645201662696499616", ownerText);
    }

    [Fact]
    public async Task ReadsDepotsAndBuildFromTheLua()
    {
        GameFolder();
        _fx.WithLua(AppId,
            $"-- Build: 777\naddappid({AppId}, 1, \"aaa\")\naddappid({AppId + 1}, 1, \"bbb\")\n" +
            $"-- setManifestid({AppId + 1}, \"555666\", 1024)\n");

        await Run();

        string acf = File.ReadAllText(Acf);
        Assert.Contains("\"manifest\"\t\t\"555666\"", acf);
        Assert.Contains("\"buildid\"\t\t\"777\"", acf);
    }
}
