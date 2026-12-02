using System.IO;
using LuaTools.Presentation.Services;
using LuaTools.Domain;
using LuaTools.Application.Abstractions;
using LuaTools.Domain.Downloads;
using Microsoft.Extensions.Logging;
using Xunit;

namespace LuaTools.Tests;

public class AtomicFileWriterTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), $"atw_{Guid.NewGuid():N}");
    private readonly AtomicFileWriter _writer = new();

    public void Dispose()
    {
        try { if (Directory.Exists(_tmp)) Directory.Delete(_tmp, recursive: true); } catch { }
    }

    [Fact]
    public async Task Writes_New_File()
    {
        string dest = Path.Combine(_tmp, "a.txt");
        await _writer.WriteTextAsync(dest, "hello");
        Assert.Equal("hello", File.ReadAllText(dest));
    }

    [Fact]
    public async Task Overwrites_Atomically()
    {
        string dest = Path.Combine(_tmp, "a.txt");
        await _writer.WriteTextAsync(dest, "v1");
        await _writer.WriteTextAsync(dest, "v2");
        Assert.Equal("v2", File.ReadAllText(dest));
        // No temp leftovers in the destination dir.
        Assert.Empty(Directory.GetFiles(_tmp, AtomicFileWriter.TempPrefix + "*"));
    }

    [Fact]
    public async Task Failed_Write_Leaves_No_Temp()
    {
        string dest = Path.Combine(_tmp, "a.txt");
        await _writer.WriteTextAsync(dest, "keep");
        var bad = new ThrowingStream();
        await Assert.ThrowsAsync<InvalidOperationException>(() => _writer.WriteAsync(dest, bad));
        Assert.Equal("keep", File.ReadAllText(dest));          // original intact
        Assert.Empty(Directory.GetFiles(_tmp, AtomicFileWriter.TempPrefix + "*"));
    }

    [Fact]
    public void SweepTemps_Removes_Stale_Temps()
    {
        Directory.CreateDirectory(_tmp);
        string temp = Path.Combine(_tmp, AtomicFileWriter.TempPrefix + "old.tmp");
        File.WriteAllText(temp, "x");
        File.SetLastWriteTimeUtc(temp, DateTime.UtcNow.AddDays(-2));
        AtomicFileWriter.SweepTemps(_tmp);
        Assert.False(File.Exists(temp));
    }

    private sealed class ThrowingStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => 0;
        public override long Position { get; set; }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) =>
            throw new InvalidOperationException("boom");
        public override long Seek(long offset, SeekOrigin origin) => 0;
        public override void SetLength(long value) { }
        public override void Write(byte[] buffer, int offset, int count) { }
    }
}

/// <summary>MOD-NX-001: DPAPI-backed credential store.</summary>
public class SecureCredentialStoreTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), $"creds_{Guid.NewGuid():N}");
    private readonly SecureCredentialStore _store;

    public SecureCredentialStoreTests() => _store = new SecureCredentialStore(_tmp);

    public void Dispose()
    {
        try { if (Directory.Exists(_tmp)) Directory.Delete(_tmp, recursive: true); } catch { }
    }

    [Fact]
    public void RoundTrips_A_Secret()
    {
        _store.Set("steamgriddb", "smm_test-key-123");
        Assert.Equal("smm_test-key-123", _store.Get("steamgriddb"));
        Assert.True(_store.IsConfigured("steamgriddb"));
    }

    [Fact]
    public void Missing_Key_Returns_Null()
    {
        Assert.Null(_store.Get("ghost"));
        Assert.False(_store.IsConfigured("ghost"));
    }

    [Fact]
    public void Delete_Removes_The_Key()
    {
        _store.Set("steamgriddb", "x");
        Assert.True(_store.Delete("steamgriddb"));
        Assert.Null(_store.Get("steamgriddb"));
        Assert.False(_store.Delete("steamgriddb"));
    }

    [Fact]
    public void Stored_Bytes_Are_Not_Plaintext()
    {
        _store.Set("steamgriddb", "smm_secret-value");
        string file = Directory.GetFiles(_tmp, "*.key").Single();
        Assert.DoesNotContain("smm_secret-value", File.ReadAllText(file));
    }

    [Fact]
    public void Corrupt_Blob_Reads_As_NotSet_Not_Crash()
    {
        Directory.CreateDirectory(_tmp);
        File.WriteAllBytes(Path.Combine(_tmp, "steamgriddb.key"), [1, 2, 3, 4]);
        Assert.Null(_store.Get("steamgriddb"));
    }

    [Fact]
    public void ConfiguredSlots_Lists_KeyFiles_Without_Decrypting()
    {
        Assert.Empty(_store.ConfiguredSlots());

        _store.Set("ryuu", "r1");
        _store.Set("hubcap", "h1");
        Directory.CreateDirectory(_tmp);
        File.WriteAllBytes(Path.Combine(_tmp, "steam-webapi.key.tmp"), [0]); // crash residue — not a slot
        File.WriteAllBytes(Path.Combine(_tmp, "broken.key"), [1, 2, 3]);        // undecryptable still lists

        Assert.Equal(["broken", "hubcap", "ryuu"], _store.ConfiguredSlots());

        _store.Delete("ryuu");
        Assert.Equal(["broken", "hubcap"], _store.ConfiguredSlots());
    }
}

/// <summary>OBS-001: structured logging — redaction + file output.</summary>
public class AppLogTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), $"applog_{Guid.NewGuid():N}");

    public void Dispose()
    {
        try { if (Directory.Exists(_tmp)) Directory.Delete(_tmp, recursive: true); } catch { }
    }

    [Theory]
    [InlineData("apikey=abc123", "apikey=<redacted>")]
    [InlineData("token: xyz789", "token: <redacted>")]
    [InlineData("Bearer headertoken123", "Bearer <redacted>")]
    [InlineData("key smm_abcdef123456== done", "key smm_<redacted> done")]
    // LT-KEYS-003: depot/decryption keys must never reach the log file even when a future
    // code path logs the keys-file line format ("depotid;key") or a config.vdf kvp.
    [InlineData("depotkey: AB12CD34EF56", "depotkey: <redacted>")]
    [InlineData("DecryptionKey = \"00112233AABB\"", "DecryptionKey = <redacted>\"")]
    [InlineData("depot_key=a1b2c3d4", "depot_key=<redacted>")]
    public void Redactor_Strips_Secrets(string input, string expected)
    {
        Assert.Equal(expected, LogRedactor.Scrub(input));
    }

    [Fact]
    public void Redactor_Leaves_Normal_Text()
    {
        Assert.Equal("download finished ok", LogRedactor.Scrub("download finished ok"));
    }

    [Fact]
    public void Correlation_Produces_Id_And_Nests()
    {
        var provider = new FileLoggerProvider(_tmp);
        var logger = provider.CreateLogger("test");
        Assert.Null(Correlation.CurrentId);

        using (Correlation.Scope(logger, "outer", ("AppId", 730)))
        {
            string outer = Correlation.CurrentId!;
            Assert.False(string.IsNullOrEmpty(outer));
            using (Correlation.Scope(logger, "inner"))
                Assert.NotEqual(outer, Correlation.CurrentId);
            Assert.Equal(outer, Correlation.CurrentId); // restored on dispose
        }
        Assert.Null(Correlation.CurrentId);
        provider.Dispose();
    }

    [Fact]
    public void FileLogger_Writes_Json_Lines_With_Scope_Fields()
    {
        var provider = new FileLoggerProvider(_tmp);
        provider.SetLevel(Microsoft.Extensions.Logging.LogLevel.Debug);
        var logger = provider.CreateLogger("cat.test");

        using (Correlation.Scope(logger, "download", ("DedupeKey", "manifest:730")))
            logger.LogInformation("hello {Name}", "world");
        provider.Dispose();

        string file = Directory.GetFiles(_tmp, "luatools-*.log").Single();
        string line = File.ReadAllText(file).Trim();
        Assert.Contains("\"CorrelationId\"", line);
        Assert.Contains("download", line);
        Assert.Contains("manifest:730", line);
        Assert.Contains("hello world", line);
    }

    [Fact]
    public void FileLogger_Redacts_Scope_Fields_Too()
    {
        var provider = new FileLoggerProvider(_tmp);
        var logger = provider.CreateLogger("cat.test");
        using (Correlation.Scope(logger, "op", ("apikey", "smm_supersecret123")))
            logger.LogInformation("done");
        provider.Dispose();

        string line = File.ReadAllText(Directory.GetFiles(_tmp, "luatools-*.log").Single());
        Assert.DoesNotContain("smm_supersecret123", line);
        Assert.Contains("redacted", line); // < > are escaped as \u003C \u003E in JSON output
    }
}
