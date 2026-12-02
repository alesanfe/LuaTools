using System.IO;
using System.Text;
using LuaTools.Infrastructure.Configuration;
using LuaTools.Infrastructure.Platform;
using Xunit;

namespace LuaTools.Tests;

/// <summary>
/// LT-TEST-002: shared fake-Steam fixture. Builds a realistic install tree so tests don't
/// hand-roll VDF — <c>steam.exe</c> marker, <c>steamapps\libraryfolders.vdf</c>, per-app
/// <c>appmanifest_*.acf</c> with the field set Steam actually writes, <c>common\&lt;installdir&gt;</c>
/// payload dirs, <c>config\config.vdf</c> depot keys and <c>config\stplug-in\*.lua</c>.
/// Multi-library aware: apps and manifests can land in the main root or any added library.
/// </summary>
internal sealed class SteamFixture : IDisposable
{
    private readonly List<string> _libraries = [];

    private SteamFixture(string root) => Root = root;

    public string Root { get; }
    public string SteamApps => Path.Combine(Root, "steamapps");
    public string ConfigDir => Path.Combine(Root, "config");
    public string StPlugInDir => Path.Combine(ConfigDir, "stplug-in");
    public string ConfigVdfPath => Path.Combine(ConfigDir, "config.vdf");
    public string CommonDir => Path.Combine(SteamApps, "common");
    public IReadOnlyList<string> ExtraLibraries => _libraries;

    /// <summary>A steam root with steam.exe + steamapps + config dirs (no libraries yet —
    /// the main root is always a library to SteamLibraryService).</summary>
    public static SteamFixture Create(string baseDir, string name = "steam")
    {
        var f = new SteamFixture(Path.Combine(baseDir, name));
        Directory.CreateDirectory(f.SteamApps);
        Directory.CreateDirectory(f.ConfigDir);
        Directory.CreateDirectory(f.StPlugInDir);
        File.WriteAllText(Path.Combine(f.Root, "steam.exe"), "");
        return f;
    }

    /// <summary>SettingsService pointed at this steam root, isolated under <paramref name="dir"/>.</summary>
    public SettingsService Settings(string dir) =>
        new(Path.Combine(dir, "settings.json"), Path.Combine(dir, "secrets"))
        { SteamPathOverride = Root };

    public SteamService SteamService(SettingsService settings) => new(settings);
    public SteamLibraryService Libraries(SteamService steam) => new(steam);

    /// <summary>Registers an extra library in libraryfolders.vdf (its steamapps dir is created).</summary>
    public SteamFixture WithLibrary(string path)
    {
        Directory.CreateDirectory(Path.Combine(path, "steamapps"));
        Directory.CreateDirectory(Path.Combine(path, "steamapps", "common"));
        _libraries.Add(path);
        WriteLibraryFolders();
        return this;
    }

    /// <summary>Writes a realistic appmanifest and creates common\&lt;installdir&gt;.
    /// <paramref name="library"/> = null → main root; otherwise the library root path.</summary>
    public SteamFixture WithApp(long appId, string? name = null, string? installDir = null,
        long buildId = 100, long stateFlags = 4, long sizeOnDisk = 0,
        IReadOnlyDictionary<long, (long manifest, long size)>? depots = null,
        string? library = null)
    {
        string lib = library ?? Root;
        installDir ??= $"Game{appId}";
        var sb = new StringBuilder();
        sb.AppendLine("\"AppState\"").AppendLine("{");
        sb.AppendLine($"    \"appid\"         \"{appId}\"");
        sb.AppendLine("    \"Universe\"      \"1\"");
        sb.AppendLine($"    \"name\"          \"{name ?? installDir}\"");
        sb.AppendLine($"    \"StateFlags\"    \"{stateFlags}\"");
        sb.AppendLine("    \"LastUpdated\"   \"1700000000\"");
        sb.AppendLine($"    \"installdir\"    \"{installDir}\"");
        sb.AppendLine($"    \"SizeOnDisk\"    \"{sizeOnDisk}\"");
        sb.AppendLine($"    \"buildid\"       \"{buildId}\"");
        sb.AppendLine("    \"LastOwner\"     \"0\"");
        sb.AppendLine("    \"InstalledDepots\"").AppendLine("    {");
        if (depots is not null)
            foreach (var (depot, d) in depots)
            {
                sb.AppendLine($"        \"{depot}\"").AppendLine("        {");
                sb.AppendLine($"            \"manifest\" \"{d.manifest}\"");
                sb.AppendLine($"            \"size\"     \"{d.size}\"");
                sb.AppendLine("        }");
            }
        sb.AppendLine("    }").AppendLine("}");
        string steamapps = Path.Combine(lib, "steamapps");
        Directory.CreateDirectory(steamapps);
        File.WriteAllText(Path.Combine(steamapps, $"appmanifest_{appId}.acf"), sb.ToString());
        Directory.CreateDirectory(Path.Combine(steamapps, "common", installDir));
        return this;
    }

    /// <summary>Depot keys into config\config.vdf (the shape ConfigVdfDepotKeyProvider reads).</summary>
    public SteamFixture WithDepotKeys(params (long depot, string key)[] pairs)
    {
        var sb = new StringBuilder("\"Depots\"\n{\n");
        foreach (var (depot, key) in pairs)
            sb.AppendLine($"    \"{depot}\" {{ \"DecryptionKey\" \"{key}\" }}");
        sb.AppendLine("}");
        File.WriteAllText(ConfigVdfPath, sb.ToString());
        return this;
    }

    /// <summary>A stplug-in lua body (the shape LuaDepotKeyProvider/lua installs read).</summary>
    public SteamFixture WithLua(long appId, string body)
    {
        Directory.CreateDirectory(StPlugInDir);
        File.WriteAllText(Path.Combine(StPlugInDir, $"{appId}.lua"), body);
        return this;
    }

    public string ManifestPath(long appId, string? library = null) =>
        Path.Combine(library ?? Root, "steamapps", $"appmanifest_{appId}.acf");

    public string InstallPath(long appId, string? installDir = null, string? library = null) =>
        Path.Combine(library ?? Root, "steamapps", "common", installDir ?? $"Game{appId}");

    private void WriteLibraryFolders()
    {
        var sb = new StringBuilder("\"libraryfolders\"\n{\n");
        for (int i = 0; i < _libraries.Count; i++)
        {
            string escaped = _libraries[i].Replace("\\", "\\\\");
            sb.AppendLine($"    \"{i + 1}\"    {{ \"path\" \"{escaped}\" \"label\" \"\" }}");
        }
        sb.AppendLine("}");
        File.WriteAllText(Path.Combine(SteamApps, "libraryfolders.vdf"), sb.ToString());
    }

    public void Dispose() { }
}

/// <summary>LT-TEST-002: the fixture itself — tree shape, multi-library discovery, key lua/vdf surfaces.</summary>
public sealed class SteamFixtureTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "lt-fix-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_tmp, true); } catch { } }

    [Fact]
    public void Fixture_Tree_Is_Discovered_By_The_Real_Services()
    {
        using var fx = SteamFixture.Create(_tmp)
            .WithApp(620, buildId: 55, depots: new Dictionary<long, (long, long)> { [621] = (111, 50) })
            .WithApp(730);
        var settings = fx.Settings(_tmp);
        var libs = fx.Libraries(fx.SteamService(settings));

        var installed = libs.EnumerateInstalled().Select(g => g.AppId).OrderBy(x => x).ToArray();
        Assert.Equal(new long[] { 620, 730 }, installed);
        var manifests = libs.EnumerateManifests().Select(m => m.AppId).OrderBy(x => x).ToArray();
        Assert.Equal(installed, manifests);
        Assert.True(Directory.Exists(fx.InstallPath(620)));
    }

    [Fact]
    public void Extra_Library_Hosts_Apps()
    {
        string lib2 = Path.Combine(_tmp, "Lib2");
        using var fx = SteamFixture.Create(_tmp)
            .WithLibrary(lib2)
            .WithApp(620)
            .WithApp(730, library: lib2);
        var settings = fx.Settings(_tmp);
        var libs = fx.Libraries(fx.SteamService(settings));

        var apps = libs.EnumerateInstalled().Select(g => g.AppId).OrderBy(x => x).ToArray();
        Assert.Equal(new long[] { 620, 730 }, apps);
        Assert.True(File.Exists(fx.ManifestPath(730, lib2)));
    }

    [Fact]
    public void DepotKeys_And_Luas_Land_Where_Providers_Read()
    {
        string key = new('a', 64);
        using var fx = SteamFixture.Create(_tmp)
            .WithDepotKeys((100, key))
            .WithLua(10, $"addappid(100, 1, \"{key}\")");

        Assert.Contains(key, File.ReadAllText(fx.ConfigVdfPath));
        Assert.True(File.Exists(Path.Combine(fx.StPlugInDir, "10.lua")));
    }
}
