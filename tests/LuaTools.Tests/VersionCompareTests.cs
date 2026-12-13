using LuaTools.Infrastructure.Platform;
using Xunit;

namespace LuaTools.Tests;

/// <summary>INT-002: the version-compatibility gate compares consumer versions against the
/// signed floor. Because the gate fails closed, unparseable input must never count as satisfying.</summary>
public class VersionCompareTests
{
    [Theory]
    [InlineData("1.2.0", "1.2.0", 0)]
    [InlineData("1.2.1", "1.2.0", 1)]
    [InlineData("1.1.9", "1.2.0", -1)]
    [InlineData("1.10.0", "1.9.0", 1)]   // numeric, not lexicographic
    [InlineData("v1.2.0", "1.2.0", 0)]   // leading v ignored
    [InlineData("1.2.0+abc123", "1.2.0", 0)]  // build metadata ignored
    [InlineData("1.2", "1.2.0", 0)]      // missing segments are zero
    public void Compare_Numeric_Core(string a, string b, int sign)
    {
        int? cmp = VersionCompare.Compare(a, b);
        Assert.NotNull(cmp);
        Assert.Equal(sign, System.Math.Sign(cmp!.Value));
    }

    [Fact]
    public void Release_Sorts_Above_Prerelease_Of_Same_Core()
    {
        Assert.True(VersionCompare.Compare("1.2.0", "1.2.0-fork.1") > 0);
        Assert.True(VersionCompare.Compare("1.2.0-fork.1", "1.2.0") < 0);
    }

    [Theory]
    [InlineData("1.2.0", "1.2.0", true)]
    [InlineData("1.3.0", "1.2.0", true)]
    [InlineData("1.1.3", "1.2.0", false)]   // the gate scenario: app older than the floor
    [InlineData("garbage", "1.2.0", false)] // fails closed
    [InlineData("1.2.0", "garbage", false)] // fails closed
    [InlineData("", "1.2.0", false)]
    public void MeetsMinimum_Fails_Closed(string current, string required, bool expected)
        => Assert.Equal(expected, VersionCompare.MeetsMinimum(current, required));

    [Fact]
    public void Unparseable_Compare_Returns_Null()
    {
        Assert.Null(VersionCompare.Compare("abc", "1.0.0"));
        Assert.Null(VersionCompare.Compare("1.0.0", ""));
    }

    // Note: no "small floor passes" case — under xunit the entry assembly is testhost, whose
    // version is not under our control. null and unreachable floors are the deterministic cases.
    [Theory]
    [InlineData(null, true)]       // no floor declared — always compatible
    [InlineData("999.0.0", false)] // no real client satisfies this — gate engages
    public void ManifestCompatibility_Gate(string? floor, bool expected)
    {
        var manifest = new LuaTools.Domain.UpdateManifest("v1.0.0", "OpenSteamTool.dll", "aa", floor);
        Assert.Equal(expected, ManifestCompatibility.IsCompatibleWithThisApp(manifest));
    }
}
