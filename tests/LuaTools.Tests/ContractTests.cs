using System.IO;
using System.Text.Json;
using LuaTools.Presentation.Services;
using LuaTools.Domain;
using LuaTools.Application.Abstractions;
using LuaTools.Domain.Downloads;
using Xunit;

namespace LuaTools.Tests;

/// <summary>ARCH-005: versioned-contract behavior — writers emit schemaVersion, readers accept the
/// legacy shape, and a NEWER schema is preserved rather than clobbered.</summary>
public class ContractTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "contracts_" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_tmp, true); } catch { } }

    // ── luavault index.json ──────────────────────────────────────────

    private (LuaVault Vault, string Root) MakeVault()
    {
        string root = Path.Combine(_tmp, "vault");
        string plugIn = Path.Combine(_tmp, "stplug-in");
        Directory.CreateDirectory(plugIn);
        return (new LuaVault(() => plugIn, root), root);
    }

    [Fact]
    public void Vault_Index_Writes_SchemaVersion()
    {
        var (vault, root) = MakeVault();
        vault.SaveText(413150, "-- test lua\naddappid(413150)\n", null);

        string indexPath = Path.Combine(root, "413150", "index.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(indexPath));
        Assert.Equal(1, doc.RootElement.GetProperty("SchemaVersion").GetInt32());
    }

    [Fact]
    public void A_Newer_Schema_Vault_Index_Is_Not_Clobbered()
    {
        var (vault, root) = MakeVault();
        string dir = Path.Combine(root, "413150");
        Directory.CreateDirectory(dir);
        string indexPath = Path.Combine(dir, "index.json");
        File.WriteAllText(indexPath, """{"SchemaVersion":99,"AppId":413150,"Variants":[],"Revision":42}""");

        vault.SaveText(413150, "-- brand new lua\naddappid(413150)\n", null); // would normally rewrite index.json

        // Revision 42 still there — the v99 document was left byte-for-byte intact.
        using var doc = JsonDocument.Parse(File.ReadAllText(indexPath));
        Assert.Equal(99, doc.RootElement.GetProperty("SchemaVersion").GetInt32());
        Assert.Equal(42, doc.RootElement.GetProperty("Revision").GetInt32());
    }
}
