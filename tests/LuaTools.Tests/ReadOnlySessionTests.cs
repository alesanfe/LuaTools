using System.IO;
using LuaTools.Domain.Downloads;
using LuaTools.Domain.Health;
using LuaTools.Infrastructure.Configuration;
using LuaTools.Infrastructure.Downloads;
using LuaTools.Infrastructure.Platform;
using Xunit;

namespace LuaTools.Tests;

/// <summary>
/// ReadOnlySession.Enabled is a process-wide static — toggling it while OTHER tests run in
/// parallel makes their gated writes silently no-op (LuaVault index, queue snapshot...).
/// A non-parallel collection runs these tests only when nothing else is running.
/// </summary>
[CollectionDefinition(nameof(ReadOnlySerial), DisableParallelization = true)]
public sealed class ReadOnlySerial;

/// <summary>
/// LT-LOCK-002: a viewer instance reads shared stores but every write is a no-op —
/// queue snapshot, queue clear, settings save, store repair.
/// </summary>
[Collection(nameof(ReadOnlySerial))]
public sealed class ReadOnlySessionTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "ros-" + Guid.NewGuid().ToString("N"));

    public ReadOnlySessionTests() => Directory.CreateDirectory(_tmp);
    public void Dispose()
    {
        ReadOnlySession.Enabled = false; // static — always reset, whatever failed
        try { Directory.Delete(_tmp, true); } catch { }
    }

    [Fact]
    public void Queue_Save_And_Clear_Are_No_Ops()
    {
        ReadOnlySession.Enabled = true;
        string file = Path.Combine(_tmp, "queue.json");
        File.WriteAllText(file, "{\"version\":1,\"items\":[]}");
        var p = new QueuePersistence(new AtomicFileWriter(), file);

        p.Save([]);
        Assert.Equal("{\"version\":1,\"items\":[]}", File.ReadAllText(file)); // untouched
        p.Clear();
        Assert.True(File.Exists(file)); // not the owner's file to drop
    }

    [Fact]
    public void Settings_Save_Writes_Nothing()
    {
        ReadOnlySession.Enabled = true;
        string file = Path.Combine(_tmp, "settings.json");
        var settings = new SettingsService(file, Path.Combine(_tmp, "secrets"));

        settings.FastFetch = false; // a real persisted field
        // SettingsService.Save is private — it runs inside the setter. The proof is the
        // file never appearing.
        Assert.False(File.Exists(file));
    }

    [Fact]
    public void Repair_Refuses_To_Quarantine()
    {
        ReadOnlySession.Enabled = true;
        string bad = Path.Combine(_tmp, "queue.json");
        File.WriteAllText(bad, "{ corrupt");
        var svc = new StoreHealthService();
        var report = svc.Audit(new StoreProbe("q", bad, int.MaxValue)).Single();
        Assert.Equal(StoreHealthStatus.Corrupt, report.Status);

        Assert.Empty(svc.Repair([report]));
        Assert.True(File.Exists(bad)); // the owner repairs its own files
    }
}
