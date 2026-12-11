using System.IO;
using System.Text;
using Xunit;

namespace LuaTools.Tests;

/// <summary>
/// PR77 port coverage: bootstrap launchers must not hide nested game executables, and
/// DRM-free executables must be filtered by their PE headers before Steamless is invoked.
/// </summary>
public sealed class SteamlessServiceTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "lt-steamless-" + Guid.NewGuid().ToString("N"));

    public SteamlessServiceTests() => Directory.CreateDirectory(_tmp);

    public void Dispose()
    {
        try { Directory.Delete(_tmp, true); } catch { /* temp cleanup is best-effort */ }
    }

    [Fact]
    public void ResolveExes_Configured_Launcher_Stays_First_And_Nested_Game_Is_Scanned()
    {
        string launcher = WriteFile("launcher.exe", MinimalPe(".text"));
        string nestedGame = WriteFile(Path.Combine("bin", "game.exe"), MinimalPe(".bind"));
        string unpacked = WriteFile(Path.Combine("bin", "game.unpacked.exe"), MinimalPe(".text"));
        string redist = WriteFile(Path.Combine("bin", "vcredist_x64.exe"), MinimalPe(".text"));

        var resolved = NewService().ResolveExes(_tmp, ["launcher.exe"]);

        // "launcher" is a scan exclusion, but an explicit Steam launch target is authoritative.
        Assert.Equal(Path.GetFullPath(launcher), resolved[0]);
        Assert.Contains(Path.GetFullPath(nestedGame), resolved);
        Assert.DoesNotContain(Path.GetFullPath(unpacked), resolved);
        Assert.DoesNotContain(Path.GetFullPath(redist), resolved);
        Assert.Equal(resolved.Count, resolved.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void ResolveExes_Without_Launch_Configuration_Still_Uses_Filtered_Recursive_Scan()
    {
        string nestedGame = WriteFile(Path.Combine("engine", "game.exe"), MinimalPe(".bind"));
        string bootstrap = WriteFile("bootstrapper.exe", MinimalPe(".bind"));

        var resolved = NewService().ResolveExes(_tmp, []);

        Assert.Contains(Path.GetFullPath(nestedGame), resolved);
        Assert.DoesNotContain(Path.GetFullPath(bootstrap), resolved);
    }

    [Fact]
    public void MayHaveSteamStub_Requires_Bind_Section_In_Valid_PE()
    {
        var service = NewService();
        string protectedExe = WriteFile("protected.exe", MinimalPe(".bind"));
        string plainExe = WriteFile("plain.exe", MinimalPe(".text"));
        string invalidExe = WriteFile("invalid.exe", [1, 2, 3, 4]);

        Assert.True(service.MayHaveSteamStub(protectedExe));
        Assert.False(service.MayHaveSteamStub(plainExe));
        Assert.False(service.MayHaveSteamStub(invalidExe));
    }

    private static SteamlessService NewService()
    {
        // Dependencies are real but unused by these resolution/header test seams; keeping them
        // real avoids null-forgiveness coupling if the seams later gain validation.
        string isolated = Path.Combine(Path.GetTempPath(), "lt-steamless-deps-" + Guid.NewGuid().ToString("N"));
        var settings = new SettingsService(Path.Combine(isolated, "settings.json"));
        var steam = new SteamService(settings);
        var cache = new CacheService();
        return new SteamlessService(
            new GithubProxy(new NegativeCacheService()),
            new SteamLibraryService(steam),
            new SteamDepotInfo(),
            cache);
    }

    private string WriteFile(string relativePath, byte[] bytes)
    {
        string path = Path.Combine(_tmp, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    /// <summary>
    /// Smallest PE32 header shape PEReader accepts, with one named section. This is a header
    /// fixture only — it is not executable code and contains no protected-binary bytes.
    /// </summary>
    private static byte[] MinimalPe(string sectionName)
    {
        var pe = new byte[0x400];
        pe[0] = (byte)'M';
        pe[1] = (byte)'Z';
        WriteU32(pe, 0x3C, 0x80);

        pe[0x80] = (byte)'P';
        pe[0x81] = (byte)'E';
        WriteU16(pe, 0x84, 0x014C);  // IMAGE_FILE_MACHINE_I386
        WriteU16(pe, 0x86, 1);       // one section
        WriteU16(pe, 0x94, 0x00E0);  // PE32 optional-header size
        WriteU16(pe, 0x96, 0x0102);  // executable | 32-bit machine

        const int opt = 0x98;
        WriteU16(pe, opt, 0x010B);          // PE32
        WriteU32(pe, opt + 4, 0x200);       // SizeOfCode
        WriteU32(pe, opt + 32, 0x1000);     // SectionAlignment
        WriteU32(pe, opt + 36, 0x200);      // FileAlignment
        WriteU32(pe, opt + 56, 0x2000);     // SizeOfImage
        WriteU32(pe, opt + 60, 0x200);      // SizeOfHeaders
        WriteU16(pe, opt + 68, 3);          // IMAGE_SUBSYSTEM_WINDOWS_CUI
        WriteU32(pe, opt + 92, 16);         // NumberOfRvaAndSizes

        int section = opt + 0xE0;
        byte[] name = Encoding.ASCII.GetBytes(sectionName);
        Array.Copy(name, 0, pe, section, Math.Min(name.Length, 8));
        WriteU32(pe, section + 8, 1);       // VirtualSize
        WriteU32(pe, section + 12, 0x1000); // VirtualAddress
        WriteU32(pe, section + 16, 0x200);  // SizeOfRawData
        WriteU32(pe, section + 20, 0x200);  // PointerToRawData
        WriteU32(pe, section + 36, 0x40000040); // initialized data | readable
        return pe;
    }

    private static void WriteU16(byte[] bytes, int offset, ushort value) =>
        BitConverter.GetBytes(value).CopyTo(bytes, offset);

    private static void WriteU32(byte[] bytes, int offset, uint value) =>
        BitConverter.GetBytes(value).CopyTo(bytes, offset);
}
