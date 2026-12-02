using Xunit;

namespace LuaTools.Tests;

/// <summary>LT-ACF-001: the typed appmanifest model — every field the spec requires, plus the
/// preservation guarantees (unknown keys, duplicates, casing) the regex reader never had.</summary>
public class SteamAppManifestTests
{
    /// <summary>A realistic appmanifest, including fields no code path knows about yet.</summary>
    internal const string Fixture = """
        "AppState"
        {
            "appid"		"620"
            "Universe"		"1"
            "LauncherPath"		"C:\\Steam\\steam.exe"
            "name"		"Portal 2"
            "StateFlags"		"4"
            "installdir"		"Portal 2"
            "LastUpdated"		"1699000000"
            "LastPlayed"		"0"
            "SizeOnDisk"		"12345678"
            "StagingSize"		"0"
            "buildid"		"8765432"
            "LastOwner"		"76561198000000000"
            "UpdateResult"		"0"
            "BytesToDownload"		"0"
            "BytesDownloaded"		"0"
            "BytesToStage"		"0"
            "BytesStaged"		"0"
            "TargetBuildID"		"0"
            "AutoUpdateBehavior"		"0"
            "AllowOtherDownloadsWhileRunning"		"0"
            "ScheduledAutoUpdate"		"0"
            "InstalledDepots"
            {
                "621"
                {
                    "manifest"		"111222333444555"
                    "size"		"4096"
                }
            }
            "UserConfig"		{ "language"		"english" }
            "MountedConfig"		{ "language"		"english" }
            "SomeFutureKey"		"preserved-value"
            "dup"		"first"
            "dup"		"second"
        }
        """;

    [Fact]
    public void Typed_Getters_Read_Every_Spec_Field()
    {
        var m = SteamAppManifest.Parse(Fixture);
        Assert.Equal(620, m.AppId);
        Assert.Equal(1, m.Universe);
        Assert.Equal(@"C:\Steam\steam.exe", m.LauncherPath);
        Assert.Equal("Portal 2", m.Name);
        Assert.Equal(4, m.StateFlags);
        Assert.Equal("Portal 2", m.InstallDir);
        Assert.Equal(1699000000, m.LastUpdated);
        Assert.Equal(0, m.LastPlayed);
        Assert.Equal(12345678, m.SizeOnDisk);
        Assert.Equal(0, m.StagingSize);
        Assert.Equal(8765432, m.BuildId);
        Assert.Equal(76561198000000000, m.LastOwner);
        Assert.Equal(0, m.UpdateResult);
        Assert.Equal(0, m.BytesToDownload);
        Assert.Equal(0, m.BytesDownloaded);
        Assert.Equal(0, m.BytesToStage);
        Assert.Equal(0, m.BytesStaged);
        Assert.Equal(0, m.TargetBuildId);
        Assert.Equal(0, m.AutoUpdateBehavior);
        Assert.Equal(0, m.AllowOtherDownloadsWhileRunning);
        Assert.Equal(0, m.ScheduledAutoUpdate);
        Assert.NotNull(m.InstalledDepots);
        Assert.NotNull(m.UserConfig);
        Assert.NotNull(m.MountedConfig);
    }

    [Fact]
    public void Unknown_Duplicate_And_Casing_Survive_An_Unchanged_RoundTrip()
    {
        var m = SteamAppManifest.Parse(Fixture);
        var reparsed = SteamAppManifest.Parse(m.Serialize());
        Assert.True(m.Root.SemanticsEqual(reparsed.Root));
        Assert.Equal("preserved-value", reparsed.GetText("SomeFutureKey"));
        var dup = reparsed.AppState!.Items.Where(i => i.Name == "dup").ToList();
        Assert.Equal(2, dup.Count);
    }

    [Fact]
    public void Malformed_Numeric_Field_Throws_On_Read() =>
        Assert.Throws<AcfFormatException>(() =>
            SteamAppManifest.Parse("\"AppState\" { \"buildid\" \"not-a-number\" }").BuildId);

    [Fact]
    public void Validate_Reports_Structural_Problems()
    {
        var missing = SteamAppManifest.Parse("\"Other\" { \"x\" \"1\" }");
        Assert.Contains(missing.Validate(620), p => p.Contains("AppState"));

        var mismatch = SteamAppManifest.Parse(Fixture);
        Assert.Contains(mismatch.Validate(621), p => p.Contains("mismatch"));

        var rooted = SteamAppManifest.Parse(Fixture);
        rooted.SetText("installdir", @"C:\elsewhere");
        Assert.Contains(rooted.Validate(620), p => p.Contains("installdir"));
    }

    [Fact]
    public void Depot_Manifest_Read_Write_Preserves_Other_Depot_Keys()
    {
        var m = SteamAppManifest.Parse(Fixture);
        Assert.Equal(111222333444555, m.ManifestIdForDepot(621));

        m.SetDepotManifest(621, 999888777, 8192);
        m.SetDepotManifest(622, 555); // new depot entry created lazily

        Assert.Equal(999888777, m.ManifestIdForDepot(621));
        Assert.Equal(555, m.ManifestIdForDepot(622));
        var d621 = m.InstalledDepots!.GetTable("621")!;
        Assert.Equal("8192", d621.GetText("size"));
        // Unknown content still rides along untouched.
        Assert.Equal("preserved-value", m.GetText("SomeFutureKey"));
        Assert.True(SteamAppManifest.Parse(m.Serialize()).Root.SemanticsEqual(m.Root));
    }

    [Fact]
    public void SumDepotSizes_Totals_What_Steam_Would_Report()
    {
        var m = SteamAppManifest.Parse(Fixture);
        m.SetDepotManifest(621, 1, 4096);
        m.SetDepotManifest(622, 2, 8192);
        Assert.Equal(4096 + 8192, m.SumDepotSizes());

        var bare = SteamAppManifest.Parse("\"AppState\" { \"appid\" \"620\" \"installdir\" \"x\" \"buildid\" \"1\" }");
        Assert.Equal(0, bare.SumDepotSizes()); // no InstalledDepots at all
    }

    [Fact]
    public void Mutations_Keep_Validate_Clean()
    {
        var m = SteamAppManifest.Parse(Fixture);
        Assert.Empty(m.Validate(620));
        m.SetDepotManifest(621, 1, 1);
        m.SetLong("LastUpdated", 1700000000);
        Assert.Empty(m.Validate(620));
    }
}
