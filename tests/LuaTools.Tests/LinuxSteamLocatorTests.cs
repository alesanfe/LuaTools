using LuaTools.Infrastructure.Platform;
using Xunit;

namespace LuaTools.Tests;

/// <summary>Matrix tests for the Linux Steam root locator ported in ADR-0018 slice 1. The seams are
/// pure delegates, so the full filesystem matrix runs here on Windows without any Linux box.</summary>
public sealed class LinuxSteamLocatorTests
{
    private const string Home = "/home/testuser";

    private static Func<string, bool> Dirs(params string[] existing) =>
        path => existing.Contains(path, StringComparer.Ordinal);

    private static Func<string, string?> Env(IDictionary<string, string>? vars = null) =>
        key => vars is not null && vars.TryGetValue(key, out var v) ? v : null;

    private static string NativeSteamapps(string root) => $"{root}/steamapps";

    [Fact]
    public void Native_Xdg_Default_Layout_Is_Found_First()
    {
        var root = $"{Home}/.local/share/Steam";
        var result = LinuxSteamLocator.Locate(Dirs(NativeSteamapps(root)), Env(), Home);

        Assert.True(result.Found);
        Assert.Equal(root, result.Root);
        Assert.Equal(LinuxSteamFlavor.Native, result.Flavor);
    }

    [Fact]
    public void Xdg_Data_Home_Is_Honored_When_Absolute()
    {
        var root = "/custom/xdg/Steam";
        var env = Env(new Dictionary<string, string> { ["XDG_DATA_HOME"] = "/custom/xdg" });
        var result = LinuxSteamLocator.Locate(Dirs(NativeSteamapps(root)), env, Home);

        Assert.True(result.Found);
        Assert.Equal(root, result.Root);
    }

    [Fact]
    public void Relative_Xdg_Data_Home_Is_Rejected_Per_Spec()
    {
        var root = $"{Home}/.local/share/Steam";
        var env = Env(new Dictionary<string, string> { ["XDG_DATA_HOME"] = "relative/bad" });
        var result = LinuxSteamLocator.Locate(Dirs(NativeSteamapps(root)), env, Home);

        Assert.True(result.Found);
        Assert.Equal(root, result.Root); // fallback default, not the malformed relative path
    }

    [Fact]
    public void Legacy_DotSteam_Root_Is_The_First_Fallback()
    {
        var root = $"{Home}/.steam/root";
        var result = LinuxSteamLocator.Locate(Dirs($"{root}/config"), Env(), Home);

        Assert.True(result.Found);
        Assert.Equal(root, result.Root);
        Assert.Equal(LinuxSteamFlavor.Native, result.Flavor);
    }

    [Fact]
    public void Flatpak_Current_Layout_Is_Tagged_Flatpak()
    {
        var root = $"{Home}/.var/app/com.valvesoftware.Steam/.local/share/Steam";
        var result = LinuxSteamLocator.Locate(Dirs(NativeSteamapps(root)), Env(), Home);

        Assert.True(result.Found);
        Assert.Equal(LinuxSteamFlavor.Flatpak, result.Flavor);
    }

    [Fact]
    public void Flatpak_Legacy_Data_Layout_Is_Also_Detected()
    {
        var root = $"{Home}/.var/app/com.valvesoftware.Steam/data/Steam";
        var result = LinuxSteamLocator.Locate(Dirs(NativeSteamapps(root)), Env(), Home);

        Assert.True(result.Found);
        Assert.Equal(LinuxSteamFlavor.Flatpak, result.Flavor);
    }

    [Fact]
    public void Native_Wins_Over_Flatpak_When_Both_Exist()
    {
        var native = $"{Home}/.local/share/Steam";
        var flatpak = $"{Home}/.var/app/com.valvesoftware.Steam/.local/share/Steam";
        var result = LinuxSteamLocator.Locate(
            Dirs(NativeSteamapps(native), NativeSteamapps(flatpak)), Env(), Home);

        Assert.Equal(native, result.Root);
        Assert.Equal(LinuxSteamFlavor.Native, result.Flavor);
    }

    [Fact]
    public void Config_Alone_Validates_A_Fresh_Install_Without_Steamapps()
    {
        var root = $"{Home}/.local/share/Steam";
        var result = LinuxSteamLocator.Locate(Dirs($"{root}/config"), Env(), Home);

        Assert.True(result.Found);
    }

    [Fact]
    public void Manual_Path_Wins_Over_Autodetection()
    {
        var manual = "/mnt/games/Steam";
        var native = $"{Home}/.local/share/Steam";
        var result = LinuxSteamLocator.Locate(
            Dirs(NativeSteamapps(manual), NativeSteamapps(native)), Env(), Home, manualPath: manual);

        Assert.Equal(manual, result.Root);
        Assert.Equal(LinuxSteamFlavor.Manual, result.Flavor);
    }

    [Fact]
    public void Invalid_Manual_Path_Does_Not_Fall_Through_To_Autodetect()
    {
        // The user told us where Steam lives; silently writing into a different install would be worse
        // than reporting the configured path as wrong.
        var native = $"{Home}/.local/share/Steam";
        var result = LinuxSteamLocator.Locate(
            Dirs(NativeSteamapps(native)), Env(), Home, manualPath: "/wrong/path");

        Assert.False(result.Found);
        Assert.Null(result.Root);
    }

    [Fact]
    public void Nothing_Found_Reports_Every_Candidate_Tried()
    {
        var result = LinuxSteamLocator.Locate(Dirs(), Env(), Home);

        Assert.False(result.Found);
        Assert.Equal(5, result.CandidatesTried.Count); // xdg + 2 legacy + 2 flatpak
        Assert.Contains($"{Home}/.var/app/com.valvesoftware.Steam/data/Steam", result.CandidatesTried);
    }

    [Fact]
    public void Directory_Without_Markers_Is_Not_A_Steam_Root()
    {
        var root = $"{Home}/.local/share/Steam";
        var result = LinuxSteamLocator.Locate(Dirs(root), Env(), Home); // exists but empty

        Assert.False(result.Found);
    }
}
