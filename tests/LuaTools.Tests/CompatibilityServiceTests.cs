using System.IO;
using LuaTools.Presentation.Services;
using LuaTools.Domain;
using LuaTools.Application.Abstractions;
using LuaTools.Domain.Downloads;
using Xunit;

namespace LuaTools.Tests;

/// <summary>PORT-003: the versioned matrix blocks known-bad combos before they operate.</summary>
public class CompatibilityServiceTests
{
    private static CompatEnvironment Healthy => new(
        OsBuild: 22631, Arch: "x64", DotNetRuntimeMajor: 8, SteamInstalled: true,
        FreeDiskBytes: 50L * 1024 * 1024 * 1024, BstVersion: "3.0.0", AppVersion: "1.1.3");

    private static CompatibilityMatrix M => CompatibilityService.Defaults;

    [Fact]
    public void A_Fully_Compatible_Host_Gets_No_Findings() =>
        Assert.Empty(CompatibilityService.Evaluate(Healthy, M));

    [Fact]
    public void Old_Windows_Build_Is_Blocking()
    {
        var f = Assert.Single(CompatibilityService.Evaluate(Healthy with { OsBuild = 10240 }, M));
        Assert.Equal(CompatSeverity.Blocking, f.Severity);
        Assert.Equal("os", f.Code);
    }

    [Fact]
    public void Non_X64_Is_Blocking()
    {
        var f = Assert.Single(CompatibilityService.Evaluate(Healthy with { Arch = "x86" }, M));
        Assert.Equal("arch", f.Code);
        Assert.Equal(CompatSeverity.Blocking, f.Severity);
    }

    [Fact]
    public void Missing_Steam_Is_A_Warning_Not_A_Blocker()
    {
        var f = Assert.Single(CompatibilityService.Evaluate(Healthy with { SteamInstalled = false }, M));
        Assert.Equal("steam", f.Code);
        Assert.Equal(CompatSeverity.Warning, f.Severity);
    }

    [Fact]
    public void Low_Disk_Space_Warns()
    {
        var f = Assert.Single(CompatibilityService.Evaluate(
            Healthy with { FreeDiskBytes = 10L * 1024 * 1024 }, M));
        Assert.Equal("disk", f.Code);
        Assert.Equal(CompatSeverity.Warning, f.Severity);
    }

    [Fact]
    public void Bst_Below_The_Pinned_Minimum_Blocks()
    {
        var m = M with { BstMinVersion = "4.0.0" };
        var f = Assert.Single(CompatibilityService.Evaluate(Healthy, m));
        Assert.Equal("dll", f.Code);
        Assert.Equal(CompatSeverity.Blocking, f.Severity);
    }

    [Fact]
    public void Unknown_Bst_Version_Is_Not_A_Violation()
    {
        var m = M with { BstMinVersion = "4.0.0" };
        // DLL not loaded yet → nothing to compare → no finding.
        Assert.Empty(CompatibilityService.Evaluate(Healthy with { BstVersion = null }, m));
    }

    [Fact]
    public void Several_Problems_All_Report()
    {
        var findings = CompatibilityService.Evaluate(
            Healthy with { OsBuild = 1, Arch = "arm64", SteamInstalled = false }, M);
        Assert.Equal(3, findings.Count);
        Assert.Contains(findings, f => f.Code is "os");
        Assert.Contains(findings, f => f.Code is "arch");
        Assert.Contains(findings, f => f.Code is "steam");
    }

    [Fact]
    public void Missing_Matrix_File_Falls_Back_To_Defaults()
    {
        var m = CompatibilityService.LoadMatrix(Path.Combine(Path.GetTempPath(), "nope_" + Guid.NewGuid().ToString("N")));
        Assert.Equal(CompatibilityService.Defaults, m);
    }

    [Fact]
    public void A_Matrix_From_The_Future_Is_Safely_Ignored()
    {
        string file = Path.Combine(Path.GetTempPath(), "compat_" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(file, """{"schemaVersion": 999, "minWindowsBuild": 1}""");
        try
        {
            var m = CompatibilityService.LoadMatrix(file);
            Assert.Equal(CompatibilityService.Defaults, m);
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void A_Corrupt_Matrix_Falls_Back_To_Defaults()
    {
        string file = Path.Combine(Path.GetTempPath(), "compat_" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(file, "{ not json");
        try
        {
            var m = CompatibilityService.LoadMatrix(file);
            Assert.Equal(CompatibilityService.Defaults, m);
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void Every_Code_Has_A_Localized_Rendering()
    {
        foreach (var code in new[] { "os", "arch", "runtime", "steam", "disk", "dll" })
        {
            var text = CompatFindingLocalizer.Localize(new(CompatSeverity.Blocking, code, [1, 2]));
            Assert.DoesNotContain("}: {", text); // not the raw-code fallback
        }
    }
}
