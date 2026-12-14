using LuaTools.Domain.Downloads;
using LuaTools.Infrastructure.Downloads;
using LuaTools.Presentation.Services.Platform;
using Xunit;

namespace LuaTools.Tests;

public class DownloadHistoryEntryTests
{
    private static DownloadHistoryEntry Entry(string? message) => new(
        new DownloadHistoryRecord("id", "Manifest", 730, "Game", "Sub", 0, "Failed", message, 0),
        new ResourcesAppStrings());

    [Fact]
    public void LegacyAddDownloadKey_RendersLocalizedMessage()
    {
        var strings = new ResourcesAppStrings();

        Assert.Equal(
            strings.Format(LuaTools.Domain.StringKey.Add_Err_Download,
                strings.Get(LuaTools.Domain.StringKey.Nav_SignInDiscord)),
            Entry(nameof(LuaTools.Domain.StringKey.Add_Err_Download)).Message);
    }

    [Fact]
    public void LegacyDependencyKey_RendersLocalizedMessage()
    {
        var strings = new ResourcesAppStrings();

        Assert.Equal(
            strings.Get(LuaTools.Domain.StringKey.Downloads_Err_Dependency),
            Entry(nameof(LuaTools.Domain.StringKey.Downloads_Err_Dependency)).Message);
    }

    [Fact]
    public void OrdinaryMessage_IsNotRewritten()
        => Assert.Equal("network exploded", Entry("network exploded").Message);
}
