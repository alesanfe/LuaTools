using LuaTools.Infrastructure.Platform;
using Xunit;

namespace LuaTools.Tests;

/// <summary>Matrix tests for the ported SLSsteam AdditionalApps surgery (ADR-0018 slice 3).</summary>
public sealed class LinuxSlssteamConfigTests
{
    [Fact]
    public void Add_First_Entry_Lands_Right_After_The_Key()
    {
        var template = LinuxSlssteamConfig.BuildTemplate([]);
        var result = LinuxSlssteamConfig.AddEntry(template, 480);

        Assert.NotNull(result);
        Assert.Contains("AdditionalApps:\n  - 480\n", result);
        Assert.True(LinuxSlssteamConfig.HasApp(result, 480));
    }

    [Fact]
    public void Add_Is_Idempotent()
    {
        var template = LinuxSlssteamConfig.BuildTemplate([]);
        var once = LinuxSlssteamConfig.AddEntry(template, 480)!;

        Assert.Null(LinuxSlssteamConfig.AddEntry(once, 480)); // no change needed
    }

    [Fact]
    public void Entries_Are_Read_Only_From_Inside_The_Block()
    {
        var template = LinuxSlssteamConfig.BuildTemplate([480, 1234]);
        var entries = LinuxSlssteamConfig.Entries(template);

        Assert.Equal([480, 1234], entries);
    }

    [Fact]
    public void Commented_Decoy_Key_Is_Not_Matched()
    {
        // stock templates carry "#AdditionalApps:" examples — an unanchored match would hit them
        var text = "#AdditionalApps:\n#  - 999\nAdditionalApps:\nDlcData:\n";
        var result = LinuxSlssteamConfig.AddEntry(text, 480);

        Assert.NotNull(result);
        int realKey = result.IndexOf("AdditionalApps:\n  - 480", StringComparison.Ordinal);
        Assert.True(realKey > 0);
        Assert.False(LinuxSlssteamConfig.HasApp(result, 999)); // commented entry is not an entry
    }

    [Fact]
    public void Remove_Deletes_Only_Inside_The_Block()
    {
        // hardening over the reference: a "- 480" line under a different key must survive
        var text = "AdditionalApps:\n  - 480\n  - 1234\nOtherKey:\n  - 480\n";
        var result = LinuxSlssteamConfig.RemoveEntry(text, 480);

        Assert.NotNull(result);
        Assert.False(LinuxSlssteamConfig.HasApp(result, 480));
        Assert.True(LinuxSlssteamConfig.HasApp(result, 1234));
        // the entry under OtherKey is preserved byte-wise
        Assert.Contains("OtherKey:\n  - 480", result);
    }

    [Fact]
    public void Remove_No_Match_Returns_Null()
    {
        var template = LinuxSlssteamConfig.BuildTemplate([480]);
        Assert.Null(LinuxSlssteamConfig.RemoveEntry(template, 999));
    }

    [Fact]
    public void Template_Preservation_Roundtrips_Entries()
    {
        // the EnsureDefaultConfig flow: read entries from the stub, rebuild full template with them
        var stub = "# Written by LuaTools\nAdditionalApps:\n  - 480\n";
        Assert.True(LinuxSlssteamConfig.NeedsFullTemplate(stub));

        var preserved = LinuxSlssteamConfig.Entries(stub);
        var rebuilt = LinuxSlssteamConfig.BuildTemplate(preserved);

        Assert.True(LinuxSlssteamConfig.HasApp(rebuilt, 480));
        Assert.False(LinuxSlssteamConfig.NeedsFullTemplate(rebuilt));
        Assert.Contains("NotifyInit: no", rebuilt);
    }

    [Fact]
    public void Missing_Key_Makes_Add_A_NoOp_Null()
    {
        Assert.Null(LinuxSlssteamConfig.AddEntry("no keys here at all\n", 480));
    }

    [Fact]
    public void Crlf_Files_Get_Crlf_Entries()
    {
        var text = "AdditionalApps:\r\nDlcData:\r\n";
        var result = LinuxSlssteamConfig.AddEntry(text, 480);

        Assert.Contains("AdditionalApps:\r\n  - 480\r\n", result);
    }
}
