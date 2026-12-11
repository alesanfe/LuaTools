using Xunit;

namespace LuaTools.Tests;

/// <summary>
/// The appmanifest a repair pass writes. Steam reads these values literally: no FullyInstalled bit
/// leaves the entry an update, and without launch-time update behavior the scheduler can replace the
/// adopted build immediately.
/// </summary>
public sealed class InstallStateAcfTests
{
    private static readonly (long Id, string Gid, long Size)[] Depots = [(1, "111", 10), (2, "222", 20)];

    private static string Build(
        string installDir = "ASTRONEER",
        IReadOnlyDictionary<long, long>? shared = null,
        long buildId = 12345) =>
        InstallStateRepairService.BuildAcf(
            99, "ASTRONEER", installDir, Depots, shared ?? new Dictionary<long, long>(), 4096, buildId);

    [Fact]
    public void WritesFullyInstalled_WithNothingLeftToFetch()
    {
        string acf = Build();

        Assert.Contains("\"StateFlags\"\t\t\"4\"", acf);
        Assert.Contains("\"UpdateResult\"\t\t\"0\"", acf);
        Assert.Contains("\"BytesToDownload\"\t\t\"0\"", acf);
        Assert.Contains("\"StagingSize\"\t\t\"0\"", acf);
    }

    [Fact]
    public void PinsAutoUpdateToLaunchTime_SoTheAdoptedBuildIsNotImmediatelyReplaced() =>
        Assert.Contains("\"AutoUpdateBehavior\"\t\t\"1\"", Build());

    [Fact]
    public void WritesEveryDepotWithItsGidAndSize()
    {
        string acf = Build();

        Assert.Contains("\"manifest\"\t\t\"111\"", acf);
        Assert.Contains("\"size\"\t\t\"10\"", acf);
        Assert.Contains("\"manifest\"\t\t\"222\"", acf);
        Assert.Contains("\"size\"\t\t\"20\"", acf);
    }

    [Fact]
    public void RecordsTheInstallFolderAsItIs_NotARenamedOne() =>
        Assert.Contains("\"installdir\"\t\t\"Stronghold Crusader Definitive Editions\"",
            Build("Stronghold Crusader Definitive Editions"));

    [Fact]
    public void EscapesTheInstallDir()
    {
        string acf = Build(@"Weird \ ""Game""");

        Assert.Contains("Weird \\\\ \\\"Game\\\"", acf);
        var parsed = SteamAppManifest.Parse(acf);
        Assert.Equal(@"Weird \ ""Game""", parsed.InstallDir);
    }

    [Fact]
    public void WritesSharedDepotsWithTheirOwner()
    {
        string acf = Build(shared: new Dictionary<long, long> { [228988] = 228980 });

        Assert.Contains("\"SharedDepots\"", acf);
        Assert.Contains("\"228988\"\t\t\"228980\"", acf);
    }

    [Fact]
    public void KeepsTheBuildIdFromTheLua()
    {
        Assert.Contains("\"buildid\"\t\t\"12345\"", Build(buildId: 12345));
        Assert.Contains("\"TargetBuildID\"\t\t\"12345\"", Build(buildId: 12345));
    }

    [Fact]
    public void WritesTheRealSize() =>
        Assert.Contains("\"SizeOnDisk\"\t\t\"4096\"", Build());

    [Fact]
    public void NoDepots_StillProducesAValidManifest()
    {
        string acf = InstallStateRepairService.BuildAcf(
            99, "X", "X", [], new Dictionary<long, long>(), 0, 0);

        Assert.Contains("\"InstalledDepots\"", acf);
        Assert.Contains("\"StateFlags\"\t\t\"4\"", acf);
        Assert.Empty(SteamAppManifest.Parse(acf).Validate(99));
    }
}
