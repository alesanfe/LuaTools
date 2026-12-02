using System.IO;
using LuaTools.Domain.Health;
using LuaTools.Infrastructure.Configuration;
using Xunit;

namespace LuaTools.Tests;

/// <summary>
/// LT-DATA-002/003: the unified audit — every store verdict (Missing/Ok/Legacy/TooNew/Corrupt)
/// and quarantine-repair that preserves the user's bytes instead of silently resetting.
/// </summary>
public sealed class StoreHealthTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "shs-" + Guid.NewGuid().ToString("N"));
    private readonly StoreHealthService _svc = new();

    public StoreHealthTests() => Directory.CreateDirectory(_tmp);
    public void Dispose() { try { Directory.Delete(_tmp, true); } catch { } }

    private string Write(string name, string json)
    {
        string p = Path.Combine(_tmp, name);
        File.WriteAllText(p, json);
        return p;
    }

    private StoreProbe Probe(string path, int max = 1) => new("test", path, max);

    [Fact]
    public void Missing_File_Is_Fine()
    {
        var r = _svc.Audit(Probe(Path.Combine(_tmp, "nope.json"))).Single();
        Assert.Equal(StoreHealthStatus.Missing, r.Status);
    }

    [Fact]
    public void Current_Schema_Is_Ok()
    {
        var r = _svc.Audit(Probe(Write("ok.json", "{\"schemaVersion\":1,\"mods\":[]}"))).Single();
        Assert.Equal(StoreHealthStatus.Ok, r.Status);
        Assert.Equal(1, r.SchemaVersion);
    }

    [Fact]
    public void No_Schema_Is_Legacy_Not_Corrupt()
    {
        var r = _svc.Audit(Probe(Write("old.json", "[{\"id\":1}]"))).Single();
        Assert.Equal(StoreHealthStatus.Corrupt, r.Status); // array root — not even an object
        r = _svc.Audit(Probe(Write("old2.json", "{\"mods\":[]}"))).Single();
        Assert.Equal(StoreHealthStatus.LegacyFormat, r.Status);
    }

    [Fact]
    public void TooNew_Schema_Warns_Instead_Of_Downgrading()
    {
        var r = _svc.Audit(Probe(Write("new.json", "{\"schemaVersion\":9}"))).Single();
        Assert.Equal(StoreHealthStatus.TooNew, r.Status);
        Assert.False(r.Reparable); // quarantining a newer version would destroy good data
    }

    [Fact]
    public void Corrupt_Repairs_By_Quarantine()
    {
        string bad = Write("queue.json", "{ not json at all");
        var report = _svc.Audit(Probe(bad)).Single();
        Assert.Equal(StoreHealthStatus.Corrupt, report.Status);

        var moved = _svc.Repair([report]);

        Assert.Single(moved);
        Assert.False(File.Exists(bad)); // service boots clean
        Assert.Equal("{ not json at all", File.ReadAllText(moved[0])); // bytes preserved
    }

    [Fact]
    public void Glob_Probe_Audits_Every_Match()
    {
        string dir = Path.Combine(_tmp, "profiles");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "a.json"), "{\"schemaVersion\":1}");
        File.WriteAllText(Path.Combine(dir, "b.json"), "corrupt{");

        var reports = _svc.Audit(new StoreProbe("profiles", dir, int.MaxValue, "*.json"));

        Assert.Equal(2, reports.Count);
        Assert.Single(reports, r => r.Status == StoreHealthStatus.Corrupt);
    }
}
