using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace LuaTools.Tests;

public partial class VanillaRevertTests
{
    private sealed class FakeBstUpdateServer : HttpMessageHandler
    {
        private readonly Dictionary<string, byte[]> _assets = new(StringComparer.OrdinalIgnoreCase);
        private string _manifest = "";

        public int ManifestRequests { get; private set; }
        public int ZipRequests { get; private set; }

        public void Publish(string version, IReadOnlyDictionary<string, byte[]> files)
        {
            byte[] zip = CreateZip(files);
            _assets[ZipUrl(version)] = zip;
            string payloadHash = Sha256Bytes(files["OpenSteamTool.dll"]);
            _manifest = $"version = \"{version}\"\npath = \"opensteamtool/{version}/OpenSteamTool.dll\"\nsha256 = \"{payloadHash}\"\n";
        }

        public GithubProxy Proxy() => new(new NegativeCacheService(), null, this);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string url = request.RequestUri?.ToString() ?? "";
            if (url == AppConfig.BstManifestUrl)
            {
                ManifestRequests++;
                if (_manifest.Length == 0)
                    return Response(HttpStatusCode.NotFound);
                return Response(HttpStatusCode.OK, new StringContent(_manifest, Encoding.UTF8, "application/toml"));
            }

            if (_assets.TryGetValue(url, out byte[]? zip))
            {
                ZipRequests++;
                return Response(HttpStatusCode.OK, new ByteArrayContent(zip));
            }

            return Response(HttpStatusCode.NotFound);
        }

        private static Task<HttpResponseMessage> Response(HttpStatusCode status, HttpContent? content = null) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = content });

        private static string ZipUrl(string version) =>
            $"https://github.com/madoiscool/BetterSteamTools/releases/download/{version}/OpenSteamTool-{version}-Release.zip";
    }

    private (UnlockerService Service, SettingsService Settings, FakeBstUpdateServer Server) LifecycleHarness()
    {
        var (steam, settings) = Steam();
        var server = new FakeBstUpdateServer();
        var cache = new CacheService(Path.Combine(_dataDir, "cache.json"));
        var service = new UnlockerService(steam, settings, cache, server.Proxy(),
            paths: new TestPaths(_dataDir));

        UnlockerService.IsSteamRunningHook = () => false;
        UnlockerService.StopSteamHook = () => { };
        UnlockerService.StartSteamHook = _ => true;
        return (service, settings, server);
    }

    private static Dictionary<string, byte[]> BuildFiles(string marker) => new(StringComparer.OrdinalIgnoreCase)
    {
        ["dwmapi.dll"] = Encoding.UTF8.GetBytes("dwmapi-" + marker),
        ["xinput1_4.dll"] = Encoding.UTF8.GetBytes("xinput-" + marker),
        ["OpenSteamTool.dll"] = Encoding.UTF8.GetBytes("payload-" + marker),
    };

    private static byte[] CreateZip(IReadOnlyDictionary<string, byte[]> files)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, bytes) in files)
            {
                var entry = archive.CreateEntry(name);
                using var stream = entry.Open();
                stream.Write(bytes, 0, bytes.Length);
            }
        }
        return ms.ToArray();
    }

    private static string Sha256Bytes(byte[] bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private string ReadRootText(string name) =>
        File.ReadAllText(Path.Combine(_steamRoot, name));

    private void AssertNoManagedModeResidue(params string[] filesAllowedToRemain)
    {
        var allowed = filesAllowedToRemain.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string file in VanillaBackupService.ModePayloadFiles)
        {
            if (allowed.Contains(file)) continue;
            Assert.False(File.Exists(Path.Combine(_steamRoot, file)), file + " must not remain");
        }
        Assert.Empty(Directory.EnumerateFiles(_steamRoot, "*.old*"));
        Assert.Empty(Directory.EnumerateFiles(_steamRoot, "*.new"));
    }

    [Fact]
    public async Task Lifecycle_Install_Update_Revert_Restores_Backup_And_Leaves_No_Managed_Residue()
    {
        var (svc, settings, server) = LifecycleHarness();
        const string vanillaDwmapi = "vanilla-dwmapi";
        const string vanillaToml = "schema_version = 1\n# user-owned\n";
        WriteRootFile("dwmapi.dll", vanillaDwmapi);
        WriteRootFile("opensteamtool.toml", vanillaToml);
        server.Publish("v1.0.0", BuildFiles("one"));

        var initial = await svc.GetStateAsync(UnlockerMode.Bst, forceRefresh: true);
        Assert.Equal(ModeStatus.NotInstalled, initial.Status);

        var first = await svc.InstallAsync(UnlockerMode.Bst);
        Assert.True(first.Success, first.Error ?? "install failed");
        Assert.Equal("payload-one", ReadRootText("OpenSteamTool.dll"));
        Assert.Equal("Bst", settings.SelectedMode);
        Assert.True(svc.Backup.HasBackup);
        Assert.Equal(vanillaDwmapi, File.ReadAllText(Path.Combine(svc.Backup.Root, "dwmapi.dll")));
        Assert.Contains("config/stplug-in", ReadRootText("opensteamtool.toml"));

        var installed = await svc.GetStateAsync(UnlockerMode.Bst, forceRefresh: true);
        Assert.Equal(ModeStatus.UpToDate, installed.Status);

        server.Publish("v1.1.0", BuildFiles("two"));
        var stale = await svc.GetStateAsync(UnlockerMode.Bst, forceRefresh: true);
        Assert.Equal(ModeStatus.UpdateAvailable, stale.Status);
        Assert.Equal("v1.1.0", stale.LatestVersion);
        Assert.Equal("payload-one", ReadRootText("OpenSteamTool.dll"));

        var second = await svc.InstallAsync(UnlockerMode.Bst);
        Assert.True(second.Success, second.Error ?? "update failed");
        Assert.Equal("payload-two", ReadRootText("OpenSteamTool.dll"));
        Assert.Equal(vanillaDwmapi, File.ReadAllText(Path.Combine(svc.Backup.Root, "dwmapi.dll")));
        Assert.True(File.Exists(Path.Combine(_dataDir, "cache.json")));

        string luaDir = Path.Combine(_steamRoot, "config", "stplug-in");
        string manifestDir = Path.Combine(_steamRoot, "config", "depotcache");
        Directory.CreateDirectory(luaDir);
        Directory.CreateDirectory(manifestDir);
        string lua = Path.Combine(luaDir, "730.lua");
        string depotManifest = Path.Combine(manifestDir, "731_123.manifest");
        File.WriteAllText(lua, "addappid(730)");
        File.WriteAllText(depotManifest, "manifest-bytes");

        var revert = svc.RevertToVanilla(cleanLuas: true, cleanManifests: true);
        Assert.True(revert.Success, string.Join(", ", revert.FailedFiles.Concat(revert.HashMismatchFiles)));
        Assert.Equal(vanillaDwmapi, ReadRootText("dwmapi.dll"));
        Assert.Equal(vanillaToml, ReadRootText("opensteamtool.toml"));
        Assert.False(File.Exists(lua));
        Assert.False(File.Exists(depotManifest));
        Assert.Null(settings.SelectedMode);
        AssertNoManagedModeResidue("dwmapi.dll", "opensteamtool.toml");
        Assert.Equal(2, server.ZipRequests);

        var journals = ReadJournals();
        Assert.Equal(2, journals.Count(j => j.Kind == "install-mode"));
        Assert.Equal(1, journals.Count(j => j.Kind == "revert-vanilla"));
        Assert.All(journals, journal =>
        {
            Assert.Equal("completed", journal.State);
            Assert.All(journal.Steps, step => Assert.Equal("done", step.State));
        });
    }

    [Fact]
    public async Task Lifecycle_Uninstall_Without_Backup_Removes_All_Mode_Files()
    {
        var (svc, settings, server) = LifecycleHarness();
        server.Publish("v1.0.0", BuildFiles("one"));

        var install = await svc.InstallAsync(UnlockerMode.Bst);
        Assert.True(install.Success, install.Error ?? "install failed");
        Assert.False(svc.Backup.HasBackup);
        Assert.Equal("Bst", settings.SelectedMode);

        var revert = svc.RevertToVanilla(cleanLuas: false, cleanManifests: false);
        Assert.True(revert.Success, string.Join(", ", revert.FailedFiles.Concat(revert.HashMismatchFiles)));
        Assert.Null(settings.SelectedMode);
        AssertNoManagedModeResidue();

        string[] topLevelFiles = Directory.EnumerateFiles(_steamRoot)
            .Select(path => Path.GetFileName(path)!)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        Assert.Equal(new[] { "steam.exe" }, topLevelFiles);
    }
}
