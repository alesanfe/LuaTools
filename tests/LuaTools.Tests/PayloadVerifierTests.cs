using System.IO;
using System.Security.Cryptography;
using LuaTools.Presentation.Services;
using LuaTools.Domain;
using LuaTools.Application.Abstractions;
using LuaTools.Domain.Downloads;
using Xunit;

namespace LuaTools.Tests;

public class PayloadVerifierTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), $"pv_{Guid.NewGuid():N}");

    public void Dispose()
    {
        try { if (Directory.Exists(_tmp)) Directory.Delete(_tmp, recursive: true); } catch { }
    }

    private string WriteFile(string name, byte[] bytes)
    {
        Directory.CreateDirectory(_tmp);
        string p = Path.Combine(_tmp, name);
        File.WriteAllBytes(p, bytes);
        return p;
    }

    private static string Sha(byte[] b) =>
        Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant();

    [Fact]
    public void Good_Hash_Passes()
    {
        var bytes = "payload"u8.ToArray();
        string p = WriteFile("f.bin", bytes);
        Assert.Null(PayloadVerifier.Verify(p, Sha(bytes)));
    }

    [Fact]
    public void Bad_Hash_Fails_With_Code()
    {
        string p = WriteFile("f.bin", "payload"u8.ToArray());
        var f = PayloadVerifier.Verify(p, new string('0', 64));
        Assert.NotNull(f);
        Assert.Equal("verify.hash-mismatch", f!.Code);
        Assert.False(f.IsTransient); // bad hash must NEVER be retried
    }

    [Fact]
    public void Missing_Hash_Is_Rejected_FailClosed()
    {
        string p = WriteFile("f.bin", "payload"u8.ToArray());
        var f = PayloadVerifier.Verify(p, null);
        Assert.NotNull(f);
        Assert.Equal("verify.no-hash", f!.Code);
    }

    [Fact]
    public void Oversize_Fails()
    {
        string p = WriteFile("f.bin", new byte[2048]);
        var f = PayloadVerifier.Verify(p, null, maxBytes: 1024);
        // Note: no-hash check runs first — give a hash so the size check is what fires.
        f = PayloadVerifier.Verify(p, Sha(new byte[2048]), maxBytes: 1024);
        Assert.NotNull(f);
        Assert.Equal("verify.too-large", f!.Code);
    }

    [Fact]
    public void Missing_File_Fails()
    {
        var f = PayloadVerifier.Verify(Path.Combine(_tmp, "ghost.bin"), "abcd");
        Assert.NotNull(f);
        Assert.Equal("verify.unreadable", f!.Code);
    }
}
