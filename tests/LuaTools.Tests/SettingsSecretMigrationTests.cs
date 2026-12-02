using System.IO;
using LuaTools.Presentation.Services;
using LuaTools.Domain;
using LuaTools.Application.Abstractions;
using LuaTools.Domain.Downloads;
using Xunit;

namespace LuaTools.Tests;

/// <summary>SEC-005: API keys live in the DPAPI store, never in settings.json.</summary>
public class SettingsSecretMigrationTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), $"sec_{Guid.NewGuid():N}");
    private string SettingsPath => Path.Combine(_tmp, "settings.json");
    private string SecretsDir => Path.Combine(_tmp, "secrets");

    public void Dispose()
    {
        try { if (Directory.Exists(_tmp)) Directory.Delete(_tmp, recursive: true); } catch { }
    }

    [Fact]
    public void Set_Stores_Key_In_Dpapi_Not_In_Json()
    {
        var svc = new SettingsService(SettingsPath, SecretsDir);
        svc.FastFetch = true; // keep settings.json non-empty so the file exists to inspect
        svc.HubcapApiKey = "smm_secret123";

        // Reachable via the property...
        Assert.Equal("smm_secret123", svc.HubcapApiKey);
        Assert.Equal("smm_secret123", new SecureCredentialStore(SecretsDir).Get("hubcap"));

        // ...but the plaintext never touches settings.json.
        string json = File.ReadAllText(SettingsPath);
        Assert.DoesNotContain("smm_secret123", json);
        Assert.DoesNotContain("HubcapApiKey\":\"smm", json);
    }

    [Fact]
    public void Legacy_Plaintext_Key_Is_Migrated_On_Load()
    {
        Directory.CreateDirectory(_tmp);
        File.WriteAllText(SettingsPath, """{"HubcapApiKey":"smm_legacy456","FastFetch":true}""");

        var svc = new SettingsService(SettingsPath, SecretsDir);

        Assert.Equal("smm_legacy456", svc.HubcapApiKey);
        Assert.Equal("smm_legacy456", new SecureCredentialStore(SecretsDir).Get("hubcap"));
        // Migration rewrote the file — the secret is scrubbed from disk.
        Assert.DoesNotContain("smm_legacy456", File.ReadAllText(SettingsPath));
        Assert.True(svc.FastFetch);
    }

    [Fact]
    public void Clear_Removes_The_Stored_Key()
    {
        var svc = new SettingsService(SettingsPath, SecretsDir);
        svc.HubcapApiKey = "smm_x";
        svc.HubcapApiKey = null;

        Assert.Null(svc.HubcapApiKey);
        Assert.False(new SecureCredentialStore(SecretsDir).IsConfigured("hubcap"));
    }
}
