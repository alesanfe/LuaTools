using LuaTools.Infrastructure.Downloads;
using LuaTools.Domain.Downloads;
using Xunit;

namespace LuaTools.Tests;

// UX-001: history provenance — source + verification labels, honest when unrecorded.
public class ProvenanceTests
{
    private static DownloadHistoryEntry Entry(string? source, string? verification) => new(
        new DownloadHistoryRecord("id", "Manifest", 730, "Game", "Sub", 0, "Completed", null, 0,
            null, source, verification), new ResourcesAppStrings());

    [Fact]
    public void NoProvenance_Hidden()
    {
        var e = Entry(null, null);
        Assert.False(e.HasProvenance);
        Assert.Equal("", e.ProvenanceLabel);
    }

    [Fact]
    public void SourceResolvesThroughSourceMeta()
    {
        var e = Entry("Sadie (Morrenus)", null);
        Assert.True(e.HasProvenance);
        Assert.Equal("Sadie (Hubcap)", e.ProvenanceLabel); // display name, not the raw key
    }

    [Fact]
    public void UnknownSource_SurfacesRawName()
        => Assert.Equal("weird-mirror", Entry("weird-mirror", null).ProvenanceLabel);

    [Fact]
    public void DepotHash_VerifiedLabelShown()
    {
        var e = Entry("depot", "depot-hash");
        Assert.Contains("depot", e.ProvenanceLabel);
        Assert.Contains(e.ProvenanceLabel.Split(" · ")[1],
            new[] { "depot hash verified", "hash de depot verificado" }); // locale-dependent
    }

    [Fact]
    public void VaultHash_VerifiedLabelShown()
    {
        var e = Entry("luavault", "vault-hash");
        Assert.True(e.HasProvenance);
        var parts = e.ProvenanceLabel.Split(" · ");
        Assert.Equal("LuaVault", parts[0]); // SourceMeta display name
        Assert.Contains(parts[1], new[] { "vault hash verified", "hash de vault verificado" });
    }

    [Fact]
    public void PluginSource_ResolvesToPluginLabel()
        => Assert.Equal("Plugin", Entry("plugin", null).ProvenanceLabel);

    [Fact]
    public void OldRecordWithoutFields_DeserializesClean()
    {
        // a downloads.json written before provenance existed has no keys → nulls, no crash
        var rec = new DownloadHistoryRecord("i", "Dlc", 1, "T", "S", 1, "Completed", null, 0);
        Assert.Null(rec.Source);
        Assert.Null(rec.Verification);
    }
}
