using System.IO;
using System.Text.Json;
using LuaTools.Domain;
using LuaTools.Infrastructure.FileSystem;
using LuaTools.Infrastructure.Security;
using Xunit;

namespace LuaTools.Tests;

/// <summary>
/// SUP-003 / LT-SEC-003: run-time substitute-binary checks — the provenance record written at
/// install is verified against the live exe before it runs, and a foreign steamcmd must at
/// least be a genuine signed binary.
/// </summary>
public sealed class ToolVerificationTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "lt-tver-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_tmp, recursive: true); } catch { /* best effort */ }
    }

    private string WriteExe(string name, string contents)
    {
        Directory.CreateDirectory(_tmp);
        string p = Path.Combine(_tmp, name);
        File.WriteAllText(p, contents);
        return p;
    }

    private void WriteProvenance(string tool, string? exeSha)
    {
        var p = new ToolProvenance(tool, "https://example.test/a.zip", "1.0", "aa",
            SignatureStatus.Valid.ToString(), DateTimeOffset.UtcNow, ExeSha256: exeSha);
        ToolProvenanceStore.Write(_tmp, p);
    }

    [Fact]
    public void Provenance_RoundTrips_With_ExeHash()
    {
        WriteProvenance("mytool", "deadbeef");
        var back = ToolProvenanceStore.Read(_tmp, "mytool");
        Assert.Equal("deadbeef", back!.ExeSha256);
        Assert.Equal("mytool", back.Tool);
    }

    [Fact]
    public void Verify_Match_When_Hash_Agree()
    {
        string exe = WriteExe("mytool.exe", "original bytes");
        WriteProvenance("mytool", FileHash.Sha256(exe));
        Assert.Equal(ToolVerification.Match, ToolProvenanceStore.VerifyManagedExe(exe));
    }

    [Fact]
    public void Verify_Mismatch_When_Binary_Substituted()
    {
        string exe = WriteExe("mytool.exe", "original bytes");
        WriteProvenance("mytool", FileHash.Sha256(exe));
        File.WriteAllText(exe, "attacker's bytes");
        Assert.Equal(ToolVerification.Mismatch, ToolProvenanceStore.VerifyManagedExe(exe));
    }

    [Fact]
    public void Verify_Unprovenanced_When_No_Record_Or_No_Hash()
    {
        string exe = WriteExe("ghost.exe", "bytes");
        Assert.Equal(ToolVerification.Unprovenanced, ToolProvenanceStore.VerifyManagedExe(exe));

        // A record written before exe hashes existed is honest "can't judge", not "tampered".
        WriteProvenance("ghost", exeSha: null);
        Assert.Equal(ToolVerification.Unprovenanced, ToolProvenanceStore.VerifyManagedExe(exe));
    }

    [Fact]
    public void Verify_Missing_When_Exe_Gone()
    {
        Assert.Equal(ToolVerification.Missing,
            ToolProvenanceStore.VerifyManagedExe(Path.Combine(_tmp, "nope.exe")));
    }

    [Fact]
    public void Verify_Tool_Name_Defaults_To_Exe_Stem()
    {
        // DepotDownloaderMod.exe ↔ tool "DepotDownloaderMod"; steamcmd.exe ↔ "steamcmd".
        string exe = WriteExe("DepotDownloaderMod.exe", "tool bytes");
        WriteProvenance("DepotDownloaderMod", FileHash.Sha256(exe));
        Assert.Equal(ToolVerification.Match, ToolProvenanceStore.VerifyManagedExe(exe));
    }
}
