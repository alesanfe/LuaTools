using System.IO;
using LuaTools.Infrastructure.Downloads;
using LuaTools.Infrastructure.Downloads.DepotKeys;
using Xunit;

namespace LuaTools.Tests;

/// <summary>
/// LT-DL-TOKEN-001: token resolution from installed luas + the access-denied signatures that
/// trigger the -apptoken retry. Evidence-pinned against DepotDownloaderMod's own source.
/// </summary>
public sealed class LuaAppTokenTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "lt-token-" + Guid.NewGuid().ToString("N"));
    private readonly SteamFixture _fx;

    public LuaAppTokenTests() => _fx = SteamFixture.Create(_tmp);

    public void Dispose()
    {
        try { Directory.Delete(_tmp, recursive: true); } catch { /* best effort */ }
    }

    [Fact]
    public void Resolve_Returns_The_Token_For_The_Owning_App()
    {
        var settings = _fx.Settings(_tmp);
        var steam = _fx.SteamService(settings);
        _fx.WithLua(10, "addappid(100, 1, \"" + new string('a', 64) + "\")\naddtoken(10, \"2764735786934684318\")\n");

        Assert.Equal(2764735786934684318ul, LuaAppTokenResolver.Resolve(PhysicalFileSystem.Instance, steam.StPlugInDir, 10));
    }

    [Fact]
    public void Resolve_Null_When_Lua_Carries_No_Token()
    {
        var settings = _fx.Settings(_tmp);
        var steam = _fx.SteamService(settings);
        _fx.WithLua(10, "addappid(100, 1, \"" + new string('a', 64) + "\")\n");

        Assert.Null(LuaAppTokenResolver.Resolve(PhysicalFileSystem.Instance, steam.StPlugInDir, 10));
    }

    [Fact]
    public void Resolve_Null_When_Lua_Missing_Or_Dir_Missing()
    {
        Assert.Null(LuaAppTokenResolver.Resolve(PhysicalFileSystem.Instance, null, 10));
        Assert.Null(LuaAppTokenResolver.Resolve(PhysicalFileSystem.Instance, _tmp, 999));
    }

    [Fact]
    public void Resolve_Skips_Kernel_Invalid_Tokens_Like_The_Kernel_Would()
    {
        var settings = _fx.Settings(_tmp);
        var steam = _fx.SteamService(settings);
        // Non-numeric token — the kernel ignores this line, so the model never carries it.
        _fx.WithLua(10, "addtoken(10, \"not-a-token\")\n");

        Assert.Null(LuaAppTokenResolver.Resolve(PhysicalFileSystem.Instance, steam.StPlugInDir, 10));
    }

    [Fact]
    public void AccessDenied_Signatures_Match_The_Mods_Own_Messages()
    {
        Assert.True(DepotDownloaderService.IsAccessDeniedLine("Depot 456789 is not available from this account."));
        Assert.True(DepotDownloaderService.IsAccessDeniedLine("Insufficient privileges to get access token for app 123"));
    }

    [Fact]
    public void AccessDenied_Rejects_Unrelated_Output()
    {
        Assert.False(DepotDownloaderService.IsAccessDeniedLine("Downloading depot 1234"));
        Assert.False(DepotDownloaderService.IsAccessDeniedLine("Connection timeout, retrying"));
        Assert.False(DepotDownloaderService.IsAccessDeniedLine(""));
    }
}
