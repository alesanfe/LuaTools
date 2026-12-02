using System.IO;
using LuaTools.Infrastructure.Security;
using Xunit;

namespace LuaTools.Tests;

/// <summary>
/// SUP-003: tools-versions.json pins. Empty/missing/corrupt file must equal "no pins" —
/// auto-update to latest stays the default until a release decision ships real pins.
/// </summary>
public class ToolVersionPinsTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), $"toolpins_{Guid.NewGuid():N}");

    public ToolVersionPinsTests() => Directory.CreateDirectory(_tmp);

    public void Dispose()
    {
        try { Directory.Delete(_tmp, recursive: true); } catch { }
        GC.SuppressFinalize(this);
    }

    private string WritePins(string json, string name = "tools-versions.json")
    {
        var path = Path.Combine(_tmp, name);
        File.WriteAllText(path, json);
        return path;
    }

    [Fact]
    public void MissingFile_YieldsNoPins()
    {
        var pins = ToolVersionPins.LoadFrom(
            PhysicalFileSystem.Instance, Path.Combine(_tmp, "nope.json"));
        Assert.Null(pins.GetPin("depotdownloader"));
    }

    [Fact]
    public void EmptyPins_YieldsNoPins()
    {
        var path = WritePins("""{"version":1,"pins":{}}""");
        var pins = ToolVersionPins.LoadFrom(PhysicalFileSystem.Instance, path);
        Assert.Null(pins.GetPin("steamless"));
    }

    [Fact]
    public void Pins_ResolveCaseInsensitively()
    {
        var path = WritePins("""{"version":1,"pins":{"DepotDownloader":"2.1.0","OST":"nightly-2024-01"}}""");
        var pins = ToolVersionPins.LoadFrom(PhysicalFileSystem.Instance, path);
        Assert.Equal("2.1.0", pins.GetPin("depotdownloader"));
        Assert.Equal("nightly-2024-01", pins.GetPin("ost"));
        Assert.Null(pins.GetPin("steamless")); // unpinned tool still floats
    }

    [Fact]
    public void FirstExistingFileWins_AppDataOverridesShipped()
    {
        var shipped = WritePins("""{"pins":{"steamless":"1.0.0"}}""", "shipped.json");
        var local = WritePins("""{"pins":{"steamless":"2.0.0"}}""", "local.json");
        var pins = ToolVersionPins.LoadFrom(PhysicalFileSystem.Instance, local, shipped);
        Assert.Equal("2.0.0", pins.GetPin("steamless"));
    }

    [Fact]
    public void CorruptFile_YieldsNoPins_NotACrash()
    {
        var path = WritePins("{ not json !!!");
        var pins = ToolVersionPins.LoadFrom(PhysicalFileSystem.Instance, path);
        Assert.Null(pins.GetPin("anything"));
    }

    [Fact]
    public void BlankValues_AreIgnored()
    {
        var path = WritePins("""{"pins":{"steamless":"  ","ost":"v3"}}""");
        var pins = ToolVersionPins.LoadFrom(PhysicalFileSystem.Instance, path);
        Assert.Null(pins.GetPin("steamless"));
        Assert.Equal("v3", pins.GetPin("ost"));
    }

    [Fact]
    public void ReleaseApiUrl_PinnedVsLatest()
    {
        Assert.Equal(
            "https://api.github.com/repos/o/r/releases/tags/v1.2.3",
            ToolVersionPins.ReleaseApiUrl("o/r", "v1.2.3"));
        Assert.Equal(
            "https://api.github.com/repos/o/r/releases/latest",
            ToolVersionPins.ReleaseApiUrl("o/r", null));
    }
}
