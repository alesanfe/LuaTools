using System.IO;
using Xunit;

namespace LuaTools.Tests;

/// <summary>
/// Choosing the folder a game is actually in, for games Steam has no install row for.
/// A wrong answer points Steam at the wrong folder, so most of these pin what the matcher refuses.
/// </summary>
public sealed class InstallDirMatcherTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "lt-adopt-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
        GC.SuppressFinalize(this);
    }

    private string Dir(string name, string? exe = "game.exe")
    {
        string full = Path.Combine(_root, name);
        Directory.CreateDirectory(full);
        if (exe is not null)
        {
            string target = Path.Combine(full, exe);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllText(target, "MZ");
        }
        return full;
    }

    private string? Match(string? installDir, string? exe, params string[] dirs) =>
        InstallDirMatcher.Match(installDir, exe, dirs, PhysicalFileSystem.Instance);

    [Fact]
    public void ExactName_Wins()
    {
        string wanted = Dir("ASTRONEER");
        Dir("ASTRONEERs", "other.exe");

        Assert.Equal(wanted, Match("ASTRONEER", "game.exe", Directory.GetDirectories(_root)));
    }

    [Fact]
    public void TrailingS_StillMatches()
    {
        string wanted = Dir("ASTRONEERs");

        Assert.Equal(wanted, Match("ASTRONEER", "game.exe", Directory.GetDirectories(_root)));
    }

    [Fact]
    public void ExeInSubfolder_Matches()
    {
        string wanted = Dir("Astro", Path.Combine("Binaries", "Win64", "Astro-Win64-Shipping.exe"));

        Assert.Equal(wanted, Match("Astro", "Binaries/Win64/Astro-Win64-Shipping.exe", Directory.GetDirectories(_root)));
    }

    [Fact]
    public void VersionSuffixAndCopyTail_AreIgnored()
    {
        string wanted = Dir("Elden Ring v1.10.1");

        Assert.Equal(wanted, Match("Elden Ring", "game.exe", Directory.GetDirectories(_root)));
    }

    [Fact]
    public void UnrelatedFolder_DoesNotMatch()
    {
        Dir("Steamworks Shared");

        Assert.Null(Match("ASTRONEER", "game.exe", Directory.GetDirectories(_root)));
    }

    [Fact]
    public void MatchingNameButNoExe_DoesNotMatch()
    {
        Dir("ASTRONEER", exe: null);

        Assert.Null(Match("ASTRONEER", "game.exe", Directory.GetDirectories(_root)));
    }

    [Fact]
    public void MissingLaunchExe_StillRequiresSomeExe()
    {
        string wanted = Dir("ASTRONEER");
        Dir("ASTRONEER copies", exe: null);

        Assert.Equal(wanted, Match("ASTRONEER", null, Directory.GetDirectories(_root)));
    }

    [Fact]
    public void LaunchExeCannotEscapeTheCandidate()
    {
        string wanted = Dir("ASTRONEER");
        File.WriteAllText(Path.Combine(_root, "outside.exe"), "MZ");

        Assert.Null(Match("ASTRONEER", "../outside.exe", [wanted]));
    }

    [Fact]
    public void NoInstallDir_DoesNotMatch()
    {
        Dir("ASTRONEER");

        Assert.Null(Match(null, "game.exe", Directory.GetDirectories(_root)));
        Assert.Null(Match("   ", "game.exe", Directory.GetDirectories(_root)));
    }

    [Fact]
    public void EmptyCandidateList_DoesNotMatch() =>
        Assert.Null(Match("ASTRONEER", "game.exe", []));

    [Theory]
    [InlineData("ASTRONEERs", "astroneer")]
    [InlineData("  ELDEN   Ring  ", "elden ring")]
    [InlineData("Elden Ring (1.0)", "elden ring")]
    [InlineData("Elden Ring - copy", "elden ring")]
    [InlineData("Astroneer", "astroneer")]
    public void Normalize_FoldsDecoration(string input, string expected) =>
        Assert.Equal(expected, InstallDirMatcher.Normalize(input));
}
