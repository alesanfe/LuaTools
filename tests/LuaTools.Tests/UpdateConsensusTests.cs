using System.IO;
using LuaTools.Presentation.Services;
using LuaTools.Domain;
using LuaTools.Application.Abstractions;
using LuaTools.Domain.Downloads;
using Xunit;

namespace LuaTools.Tests;

/// <summary>SUP-001: multi-repo consensus rules — a compromised backup mirror must never be able to
/// push a fake "newer" update.</summary>
public class UpdateConsensusTests
{
    private static bool Match(string? v1, string? s1, string? v2, string? s2) =>
        UpdateService.UpdateConsensus.TargetMatches(v1, s1, v2, s2);

    [Fact]
    public void Primary_Repo_Needs_No_Consensus() =>
        Assert.False(UpdateService.UpdateConsensus.NeedsConsensus(0));

    [Fact]
    public void Backup_Repos_Need_Consensus()
    {
        Assert.True(UpdateService.UpdateConsensus.NeedsConsensus(1));
        Assert.True(UpdateService.UpdateConsensus.NeedsConsensus(2));
    }

    [Fact]
    public void Same_Version_And_Hash_Is_A_Vote() =>
        Assert.True(Match("1.2.3", "deadbeef", "1.2.3", "deadbeef"));

    [Fact]
    public void Same_Version_Different_Hash_Is_No_Vote() =>
        Assert.False(Match("1.2.3", "deadbeef", "1.2.3", "cafe00"));

    [Fact]
    public void Different_Version_Is_No_Vote() =>
        Assert.False(Match("1.2.3", "deadbeef", "1.2.4", "deadbeef"));

    [Fact]
    public void Missing_Metadata_Is_No_Vote()
    {
        Assert.False(Match(null, "deadbeef", "1.2.3", "deadbeef"));
        Assert.False(Match("1.2.3", null, "1.2.3", "deadbeef"));
        Assert.False(Match("1.2.3", "deadbeef", null, "deadbeef"));
    }

    [Fact]
    public void Hash_Compare_Is_Case_Insensitive() =>
        Assert.True(Match("1.2.3", "DEADBEEF", "1.2.3", "deadbeef"));
}

/// <summary>LT-UPDATE-001: channel normalization — only an explicit "beta" opts into
/// prereleases; anything else (incl. corrupted/typo values) falls back to stable.</summary>
public class UpdateChannelTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "lt-chan-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_tmp, recursive: true); } catch { } }

    [Theory]
    [InlineData(null, "stable")]
    [InlineData("", "stable")]
    [InlineData("stable", "stable")]
    [InlineData("BETA", "beta")]
    [InlineData("nightly", "stable")] // unrecognized → never silently prerelease
    [InlineData("beta ", "stable")]  // no trimming — strict token
    public void Normalize_Maps_To_Known_Channels(string? input, string want) =>
        Assert.Equal(want, UpdateChannels.Normalize(input));

    [Fact]
    public void Prerelease_Only_On_Beta()
    {
        Assert.False(UpdateChannels.IncludesPrerelease("stable"));
        Assert.True(UpdateChannels.IncludesPrerelease("beta"));
        Assert.False(UpdateChannels.IncludesPrerelease("garbage"));
    }

    [Fact]
    public void Service_Reads_Channel_From_Settings()
    {
        var s = new SettingsService(Path.Combine(_tmp, "settings.json"), Path.Combine(_tmp, "secrets"));
        Assert.Equal("stable", new UpdateService(s).Channel);
        s.UpdateChannel = "beta";
        Assert.Equal("beta", new UpdateService(s).Channel);
    }
}

/// <summary>
/// LT-UPDATE-001: the rollback point — recorded before apply, loadable for a later
/// <c>update rollback</c>, consumed by Clear, corrupt file degrades to "no point".
/// </summary>
public sealed class UpdateRollbackStoreTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "lt-urb-" + Guid.NewGuid().ToString("N"));
    private string File => Path.Combine(_tmp, "update-rollback.json");
    private UpdateRollbackStore Store() => new(File);

    public void Dispose() { try { Directory.Delete(_tmp, true); } catch { } }

    [Fact]
    public void Save_Load_RoundTrips()
    {
        Store().Save("1.2.3", "1.3.0", new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var p = Store().Load();
        Assert.NotNull(p);
        Assert.Equal("1.2.3", p.PreviousVersion);
        Assert.Equal("1.3.0", p.AppliedVersion);
        Assert.True(System.IO.File.Exists(File));
    }

    [Fact]
    public void No_Record_And_Corrupt_File_Read_As_No_Point()
    {
        Assert.Null(Store().Load());
        Directory.CreateDirectory(_tmp);
        System.IO.File.WriteAllText(File, "{not json");
        Assert.Null(Store().Load());
        System.IO.File.WriteAllText(File, """{"schemaVersion":1,"appliedVersion":"9"}""");
        Assert.Null(Store().Load()); // previousVersion missing → nothing to roll back to
    }

    [Fact]
    public void Clear_Removes_The_Point()
    {
        Store().Save("1.0.0", "1.1.0", DateTimeOffset.UtcNow);
        Assert.True(Store().Load() is not null);
        Store().Clear();
        Assert.Null(Store().Load());
        Assert.False(System.IO.File.Exists(File));
    }

    [Fact]
    public void Service_Exposes_CanRollback()
    {
        var store = Store();
        var svc = new UpdateService(rollbackStore: store);
        Assert.False(svc.CanRollback);
        store.Save("1.0.0", "1.1.0", DateTimeOffset.UtcNow);
        Assert.True(svc.CanRollback);
    }
}
