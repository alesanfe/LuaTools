using System.IO;
using LuaTools.Domain.AppInfo;
using LuaTools.Infrastructure.Platform;
using Xunit;

namespace LuaTools.Tests;

/// <summary>
/// LT-ACF-004: manifest-watch scans — first pass seeds silently, later passes report
/// Added/Removed/BuildUpdated/InstallDirMoved/DepotsChanged/StateChanged, and a corrupt
/// manifest is skipped without poisoning the baseline.
/// </summary>
public sealed class ManifestReconcilerTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "mrc-" + Guid.NewGuid().ToString("N"));
    private readonly SteamFixture _fx;
    private readonly ManifestReconciler _reconciler;

    public ManifestReconcilerTests()
    {
        _fx = SteamFixture.Create(_tmp);
        var libs = _fx.Libraries(_fx.SteamService(_fx.Settings(_tmp)));
        _reconciler = new ManifestReconciler(libs, storePath: Path.Combine(_tmp, "watch.json"));
    }

    public void Dispose() { try { Directory.Delete(_tmp, true); } catch { } }

    private void WriteManifest(long appId, long build = 100, string installDir = "Game",
        long flags = 4, IReadOnlyDictionary<long, (long manifest, long size)>? depots = null) =>
        _fx.WithApp(appId, installDir: installDir, buildId: build, stateFlags: flags, depots: depots);

    [Fact]
    public async Task First_Scan_Is_A_Silent_Baseline()
    {
        WriteManifest(620);
        WriteManifest(730);
        var changes = await _reconciler.ScanAsync();
        Assert.Empty(changes); // seeding 128 apps as "Added" would be noise
    }

    [Fact]
    public async Task Build_And_State_Changes_Are_Reported()
    {
        WriteManifest(620, build: 100, flags: 4);
        await _reconciler.ScanAsync();

        WriteManifest(620, build: 101, flags: 6); // Steam updated + state moved on
        var changes = await _reconciler.ScanAsync();

        Assert.Equal(2, changes.Count);
        var build = Assert.Single(changes, c => c.Kind == ManifestChangeKind.BuildUpdated);
        Assert.Equal("100", build.Old);
        Assert.Equal("101", build.New);
        Assert.Single(changes, c => c.Kind == ManifestChangeKind.StateChanged);
    }

    [Fact]
    public async Task Added_Removed_Moved_Depots_Are_Reported()
    {
        WriteManifest(620, depots: new Dictionary<long, (long, long)> { [621] = (111, 0) });
        WriteManifest(730);
        await _reconciler.ScanAsync();

        File.Delete(_fx.ManifestPath(730)); // uninstalled
        WriteManifest(620, installDir: "Game-Moved",
            depots: new Dictionary<long, (long, long)> { [621] = (222, 0) });
        WriteManifest(800); // newly installed
        var changes = await _reconciler.ScanAsync();

        Assert.Contains(changes, c => c.Kind == ManifestChangeKind.Added && c.AppId == 800);
        Assert.Contains(changes, c => c.Kind == ManifestChangeKind.Removed && c.AppId == 730);
        var moved = Assert.Single(changes, c => c.Kind == ManifestChangeKind.InstallDirMoved);
        Assert.Equal("Game", moved.Old);
        Assert.Equal("Game-Moved", moved.New);
        var depots = Assert.Single(changes, c => c.Kind == ManifestChangeKind.DepotsChanged);
        Assert.Contains("222", depots.New);
    }

    [Fact]
    public async Task Corrupt_Manifest_Is_Skipped_Not_Poisoning()
    {
        WriteManifest(620);
        await _reconciler.ScanAsync();

        File.WriteAllText(_fx.ManifestPath(620), "\"AppState\" { truncated");
        var changes = await _reconciler.ScanAsync();

        Assert.Empty(changes); // not "Removed then Added" — the baseline entry survives
        WriteManifest(620); // heals
        Assert.Empty(await _reconciler.ScanAsync());
    }
}
