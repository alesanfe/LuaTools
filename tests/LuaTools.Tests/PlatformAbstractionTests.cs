using System.IO;
using LuaTools.Presentation.Services;
using LuaTools.Domain;
using LuaTools.Application.Abstractions;
using LuaTools.Domain.Downloads;
using LuaTools.Presentation.Services.Platform;
using Microsoft.Win32;
using Xunit;

namespace LuaTools.Tests;

/// <summary>PORT-001: the platform seams let a fake host feed Steam detection.</summary>
public class PlatformAbstractionTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "plat_" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_tmp, true); } catch { } }

    private sealed class FakeRegistry : IRegistryService
    {
        private readonly Dictionary<string, string?> _values = new();

        public FakeRegistry With(string subKey, string valueName, string? value)
        {
            _values[$"{subKey}\\{valueName}"] = value;
            return this;
        }

        public string? ReadValue(RegistryHive hive, RegistryView view, string subKey, string valueName) =>
            _values.GetValueOrDefault($"{subKey}\\{valueName}");

        public void SetValue(RegistryHive hive, RegistryView view, string subKey, string valueName, string value) =>
            _values[$"{subKey}\\{valueName}"] = value;

        public void DeleteValue(RegistryHive hive, RegistryView view, string subKey, string valueName) =>
            _values.Remove($"{subKey}\\{valueName}");
    }

    private SettingsService IsolatedSettings() =>
        new(Path.Combine(_tmp, "settings.json"), secretsDir: _tmp);

    private string FakeSteam()
    {
        string dir = Path.Combine(_tmp, "steam");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "steam.exe"), "");
        return dir;
    }

    [Fact]
    public void SteamService_Detects_The_Path_Through_The_Registry_Seam()
    {
        string steam = FakeSteam();
        var reg = new FakeRegistry()
            .With(@"SOFTWARE\Valve\Steam", "SteamPath", steam);

        var svc = new SteamService(IsolatedSettings(), reg);
        Assert.Equal(steam, svc.AutoDetectedPath);
        Assert.True(svc.IsValid);
    }

    [Fact]
    public void SteamService_No_Registry_Value_Means_Not_Detected()
    {
        var svc = new SteamService(IsolatedSettings(), new FakeRegistry());
        Assert.Null(svc.AutoDetectedPath);
        Assert.False(svc.IsValid);
    }

    [Fact]
    public void SteamService_Skips_Values_Without_A_Real_SteamExe()
    {
        var reg = new FakeRegistry()
            .With(@"SOFTWARE\Valve\Steam", "SteamPath", Path.Combine(_tmp, "nonexistent"));
        var svc = new SteamService(IsolatedSettings(), reg);
        Assert.Null(svc.AutoDetectedPath); // value present but steam.exe missing → falls through
    }

    [Fact]
    public void SteamLanguage_Goes_Through_The_Seam()
    {
        var reg = new FakeRegistry().With(@"SOFTWARE\Valve\Steam", "Language", "  SCHINESE ");
        Assert.Equal("schinese", SteamService.ReadLanguage(reg));
        Assert.Null(SteamService.ReadLanguage(new FakeRegistry()));
    }

    [Fact]
    public void PlatformPaths_Lays_Out_The_AppData_Tree()
    {
        var p = new PlatformPaths();
        Assert.Equal(Path.Combine(p.DataDir, "logs"), p.LogsDir);
        Assert.Equal(Path.Combine(p.DataDir, "secrets"), p.SecretsDir);
        Assert.EndsWith("LuaToolsGui", p.DataDir);
    }

    private sealed class CustomPaths(string root) : IPlatformPaths
    {
        public string DataDir => root;
        public string LogsDir => Path.Combine(root, "logs");
        public string SecretsDir => Path.Combine(root, "secrets");
        public string VaultDir => Path.Combine(root, "luavault");
        public string DepotCacheDir => Path.Combine(root, "depotcache");
        public string QueueFile => Path.Combine(root, "queue.json");
    }

    [Fact]
    public void A_Portable_Root_Redirects_The_Credential_Store()
    {
        var store = new SecureCredentialStore(new CustomPaths(Path.Combine(_tmp, "portable")));
        store.Set("steamgriddb", "secret-value");
        Assert.True(File.Exists(Path.Combine(_tmp, "portable", "secrets", "steamgriddb.key")));
        Assert.Equal("secret-value", store.Get("steamgriddb"));
    }

    [Fact]
    public void Protocol_Registration_Writes_The_Scheme_Keys_Through_The_Seam()
    {
        var reg = new FakeRegistry();
        new WindowsProtocolRegistrationService(reg).Register();

        string proto = @"Software\Classes\luatools";
        // The open-command key carries the exe path + "%1" — assert shape, not the machine-specific path.
        string? cmd = reg.ReadValue(RegistryHive.CurrentUser, RegistryView.Default,
            $@"{proto}\shell\open\command", "");
        Assert.NotNull(cmd);
        Assert.EndsWith("\" \"%1\"", cmd);

        Assert.Equal("URL:LuaTools Protocol",
            reg.ReadValue(RegistryHive.CurrentUser, RegistryView.Default, proto, ""));
        Assert.Equal("",
            reg.ReadValue(RegistryHive.CurrentUser, RegistryView.Default, proto, "URL Protocol"));
    }

}
