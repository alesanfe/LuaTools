using System.IO;
using System.Text.Json;
using LuaTools.Domain.Lua;
using Xunit;

namespace LuaTools.Tests;

/// <summary>
/// RES-004/UX-001: index.json carries an Ed25519 signature (install-local key in signing.key).
/// A bad signature must make the vault ignore the index rather than follow tampered metadata;
/// unsigned files from before signing existed stay readable.
/// </summary>
public class VaultIndexSignatureTests : IDisposable
{
    private const long AppId = 386940;
    private const string Lua = "addappid(386940)\nsetManifestid(228983,\"abc\")\n";

    private readonly string _tmp = Path.Combine(Path.GetTempPath(), $"vaultsig_{Guid.NewGuid():N}");
    private readonly string _plugIn;
    private readonly string _vaultRoot;
    private readonly LuaVault _vault;

    public VaultIndexSignatureTests()
    {
        _plugIn = Path.Combine(_tmp, "stplug-in");
        _vaultRoot = Path.Combine(_tmp, "luavault");
        Directory.CreateDirectory(_plugIn);
        _vault = new LuaVault(() => _plugIn, _vaultRoot);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tmp, recursive: true); } catch { /* best effort */ }
        GC.SuppressFinalize(this);
    }

    private string IndexFile => Path.Combine(_vaultRoot, AppId.ToString(), "index.json");

    private LuaVariant CaptureOne()
    {
        var luaPath = Path.Combine(_tmp, "live.lua");
        File.WriteAllText(luaPath, Lua);
        return _vault.Capture(AppId, luaPath, "live")!;
    }

    [Fact]
    public void Capture_WritesASignedIndex()
    {
        CaptureOne();
        var json = File.ReadAllText(IndexFile);
        Assert.Contains("\"Signature\"", json);
        using var doc = JsonDocument.Parse(json);
        Assert.False(string.IsNullOrWhiteSpace(
            doc.RootElement.GetProperty("Signature").GetString()));
        Assert.True(File.Exists(Path.Combine(_vaultRoot, "signing.key")));
    }

    [Fact]
    public void TamperedIndex_IsRejected()
    {
        CaptureOne();
        // Flip a field inside the JSON — the signature no longer covers the bytes.
        var json = File.ReadAllText(IndexFile).Replace("\"live\"", "\"evil\"");
        File.WriteAllText(IndexFile, json);

        Assert.Empty(_vault.GetVariants(AppId));
    }

    [Fact]
    public void UnsignedIndex_FromBeforeSigning_IsAccepted()
    {
        var dir = Path.Combine(_vaultRoot, AppId.ToString());
        Directory.CreateDirectory(dir);
        var legacy = new LuaTools.Infrastructure.FileSystem.VaultIndex
        {
            AppId = AppId,
            Variants =
            [
                new LuaVariant(new string('a', 64), "live", null, null,
                    DateTime.UtcNow, null, new Dictionary<string, string>(), 0, 0),
            ],
        };
        File.WriteAllText(Path.Combine(dir, "index.json"),
            JsonSerializer.Serialize(legacy));

        var variants = _vault.GetVariants(AppId);
        Assert.Single(variants);
        Assert.Equal(new string('a', 64), variants[0].Hash);
    }

    [Fact]
    public void Signature_SurvivesANewVaultInstance()
    {
        CaptureOne();
        var reopened = new LuaVault(() => _plugIn, _vaultRoot);
        Assert.Single(reopened.GetVariants(AppId));
    }

    [Fact]
    public void IndexSignedByAnotherInstall_IsRejected()
    {
        CaptureOne();
        var foreignRoot = Path.Combine(_tmp, "other-vault");
        var foreign = new LuaVault(() => _plugIn, foreignRoot);
        var luaPath = Path.Combine(_tmp, "live2.lua");
        File.WriteAllText(luaPath, Lua + "-- foreign\n");
        foreign.Capture(AppId, luaPath, "live");

        // Copy the foreign-signed index over ours — its signing.key differs.
        Directory.CreateDirectory(Path.Combine(_vaultRoot, AppId.ToString()));
        File.Copy(Path.Combine(foreignRoot, AppId.ToString(), "index.json"), IndexFile, overwrite: true);

        Assert.Empty(_vault.GetVariants(AppId));
    }

    [Fact]
    public void TamperedIndex_FallsBackToSignedBackup()
    {
        CaptureOne();
        var luaPath = Path.Combine(_tmp, "live2.lua");
        File.WriteAllText(luaPath, Lua + "-- v2\n");
        _vault.Capture(AppId, luaPath, "live"); // second save writes .bak of the first index

        File.WriteAllText(IndexFile, File.ReadAllText(IndexFile).Replace("\"live\"", "\"evil\""));

        var variants = _vault.GetVariants(AppId);
        Assert.Single(variants); // the .bak still verifies — first capture's variant
    }
}
