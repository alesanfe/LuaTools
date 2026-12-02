using System.IO;
using LuaTools.Domain;
using Microsoft.Win32;

namespace LuaTools.Infrastructure.Local;

/// <summary>
/// Local runtime/dependency detection — registry reads and PE header inspection only, nothing is
/// executed or installed. Reports .NET Desktop Runtime, VC++ 2015–2022 (x86/x64/ARM64), DirectX,
/// and the architecture of a chosen executable.
/// </summary>
public static class DependencyDetector
{
    /// <summary>Installed runtimes worth checking before launching a game. Windows-only reads —
    /// on other OSes the checks just report "not found".</summary>
    public static IReadOnlyList<DepCheck> Scan()
    {
        var results = new List<DepCheck>();

        // VC++ 2015–2022 redistributables live under the shared 14.0 key.
        foreach (var arch in new[] { "x64", "x86", "arm64" })
        {
            var v = RegValue(
                $@"SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\{arch}", "Version");
            results.Add(new DepCheck($"VC++ 2015–2022 ({arch})", v is not null, v ?? "not installed"));
        }

        // .NET shared host versions.
        foreach (var arch in new[] { "x64", "x86", "arm64" })
        {
            var v = RegValue(
                $@"SOFTWARE\dotnet\Setup\InstalledVersions\{arch}\sharedhost", "Version");
            results.Add(new DepCheck($".NET Runtime ({arch})", v is not null, v ?? "not installed"));
        }

        // DirectX version marker.
        var dx = RegValue(@"SOFTWARE\Microsoft\DirectX", "Version");
        results.Add(new DepCheck("DirectX", dx is not null, dx ?? "not detected"));

        // Vulkan loader presence.
        var vk = RegValue(@"SOFTWARE\Khronos\Vulkan\Drivers", null);
        results.Add(new DepCheck("Vulkan", vk is not null, vk ?? "not detected"));

        return results;
    }

    /// <summary>Checks relevant to a specific executable: its PE machine type plus the runtimes
    /// a build of that architecture would need.</summary>
    public static IReadOnlyList<DepCheck> ScanExe(string exePath)
    {
        var results = new List<DepCheck>(Scan());
        var arch = PeArch(exePath);
        results.Insert(0, new DepCheck("Executable arch", arch is not null, arch ?? "unreadable"));
        return results;
    }

    /// <summary>PE machine type — "x64"/"x86"/"ARM64" — read from the COFF header, no execution.</summary>
    internal static string? PeArch(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            Span<byte> dos = stackalloc byte[64];
            if (fs.Read(dos) < 64 || dos[0] != 'M' || dos[1] != 'Z') return null;
            int peOffset = BitConverter.ToInt32(dos.Slice(0x3C, 4));
            fs.Seek(peOffset, SeekOrigin.Begin);
            Span<byte> head = stackalloc byte[6];
            if (fs.Read(head) < 6) return null;
            if (head[0] != 'P' || head[1] != 'E' || head[2] != 0 || head[3] != 0) return null;
            ushort machine = BitConverter.ToUInt16(head.Slice(4, 2));
            return machine switch
            {
                0x014c => "x86",
                0x8664 => "x64",
                0x01c0 => "ARM",
                0xaa64 => "ARM64",
                0x0200 => "IA64",
                _ => $"0x{machine:x4}",
            };
        }
        catch { return null; }
    }

    private static string? RegValue(string subKey, string? name)
    {
        if (!OperatingSystem.IsWindows()) return null;
        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        {
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Default })
            {
                try
                {
                    using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                    using var key = baseKey.OpenSubKey(subKey);
                    var v = key?.GetValue(name ?? "");
                    if (v is not null) return v.ToString();
                }
                catch { /* hive/view unavailable — try the next */ }
            }
        }
        return null;
    }
}
