using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Text;
using LuaTools.Presentation.Services;
using LuaTools.Domain;
using LuaTools.Application.Abstractions;
using LuaTools.Domain.Downloads;
using Xunit;

namespace LuaTools.Tests;

// TEST-002: adversarial inputs for the untrusted-content parsers. Both parsers
// are contractually fail-soft — malformed input must yield null/empty, never
// throw, and never partially trust corrupt bytes.
public class AdversarialParserTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "lt-adv-" + Guid.NewGuid().ToString("N"));

    public AdversarialParserTests() => Directory.CreateDirectory(_tmp);
    public void Dispose() { try { Directory.Delete(_tmp, true); } catch { } }

    private string Write(string name, string text)
    {
        var p = Path.Combine(_tmp, name);
        File.WriteAllText(p, text);
        return p;
    }

    private string WriteBytes(string name, byte[] data)
    {
        var p = Path.Combine(_tmp, name);
        File.WriteAllBytes(p, data);
        return p;
    }

    // ── LuaFileParser ────────────────────────────────────────────────────────

    [Fact]
    public void Lua_EmptyFile_YieldsEmptyContents()
    {
        var c = LuaFileParser.Parse(Write("e.lua", ""), 111);
        Assert.NotNull(c);
        Assert.Empty(c!.Entries);
        Assert.Equal(111, c.BaseAppId); // falls back to the filename appid
    }

    [Fact]
    public void Lua_InvalidUtf8_StillParses_KeepsValidLines()
    {
        var p = WriteBytes("bad.lua",
            Encoding.ASCII.GetBytes("addappid(123, 1, \"k\")\n\xFF\xFE\x00 garbage\naddappid(456)"));
        var c = LuaFileParser.Parse(p, 123);
        Assert.Equal(2, c!.Entries.Count); // replacement chars can't match the regex, but can't kill it either
    }

    [Fact]
    public void Lua_BomAndCrlf_ParseNormally()
    {
        var p = WriteBytes("bom.lua",
            Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes("addappid(123, 1, \"k\")\r\naddappid(456)\r\n")).ToArray());
        var c = LuaFileParser.Parse(p, 123);
        Assert.Equal(2, c!.Entries.Count);
        Assert.Equal("k", c.Entries[0].Key);
    }

    [Fact]
    public void Lua_MegaLongLine_DoesNotHangOrMatch()
    {
        // 2 MB of comment-ish text on one line; the single-line regex stays linear (no ReDoS).
        var c = LuaFileParser.Parse(Write("big.lua", "-- " + new string('x', 2_000_000)), 1);
        Assert.Empty(c!.Entries);
    }

    [Fact]
    public void Lua_MultiMbFile_Parses()
    {
        var sb = new StringBuilder(4_000_000);
        for (int i = 0; i < 20000; i++) sb.AppendLine($"-- filler {i} " + new string('y', 100));
        sb.AppendLine("addappid(777, 1, \"abc\")");
        var c = LuaFileParser.Parse(Write("huge.lua", sb.ToString()), 777);
        Assert.Single(c!.Entries);
    }

    [Fact]
    public void Lua_OverflowNumericId_SkippedNotThrown()
    {
        var c = LuaFileParser.Parse(Write("ovf.lua",
            "addappid(99999999999999999999999)\naddappid(42)"), 42);
        Assert.Single(c!.Entries);
        Assert.Equal(42, c.Entries[0].Id); // overflow line skipped, valid line kept
    }

    [Fact]
    public void Lua_DuplicateIds_KeyFromAnyOccurrenceWins()
    {
        var c = LuaFileParser.Parse(Write("dup.lua",
            "addappid(50)\naddappid(50, 1, \"realkey\")\naddappid(50)"), 50);
        var e = Assert.Single(c!.Entries);
        Assert.Equal("realkey", e.Key); // bare lines never overwrite a keyed one
    }

    [Fact]
    public void Lua_PartiallyValid_GarbageLinesIgnored()
    {
        var c = LuaFileParser.Parse(Write("mix.lua",
            "addappid(10)\nthis is not lua at all (((\naddappid(20)\n-- }} \x00 \u0001"), 10);
        Assert.Equal([10L, 20L], c!.Entries.Select(e => e.Id).ToList());
    }

    [Fact]
    public void Lua_UnknownFieldsAndCalls_Ignored()
    {
        var c = LuaFileParser.Parse(Write("unk.lua",
            "settoken(\"x\")\naddappid(10, 99, \"k\", \"extra\", 5)\nfoo(bar)\naddappid(11)"), 10);
        // the malformed addappid (extra args) is skipped; only the valid call survives
        Assert.Equal([11L], c!.Entries.Select(e => e.Id).ToList());
    }

    [Fact]
    public void Lua_CommentedAddAppId_IsDisabledNotActive()
    {
        var c = LuaFileParser.Parse(Write("com.lua",
            "-- addappid(30, 1, \"k\")\naddappid(31)"), 31);
        var e = Assert.Single(c!.Entries);
        Assert.Equal(31, e.Id);
        var d = Assert.Single(c.DisabledEntries);
        Assert.Equal(30, d.Id);
    }

    [Fact]
    public void Lua_SetManifestid_OverflowDepotId_Skipped()
    {
        var c = LuaFileParser.Parse(Write("pin.lua",
            "addappid(70)\nsetManifestid(99999999999999999999999, \"1\")\nsetManifestid(70, \"880\", 1024)"), 70);
        Assert.Equal("880", c!.ActivePins[70]);
        Assert.Equal(1024, c.Entries[0].SizeOnDisk);
    }

    [Fact]
    public void Lua_MissingFile_ReturnsNull()
        => Assert.Null(LuaFileParser.Parse(Path.Combine(_tmp, "nope.lua"), 1));

    // ── ManifestFile (binary, protobuf-ish) ──────────────────────────────────

    [Fact]
    public void Manifest_MissingFile_ReturnsNull()
        => Assert.Null(ManifestFile.TryRead(Path.Combine(_tmp, "nope.manifest")));

    [Fact]
    public void Manifest_Empty_ReturnsNull()
        => Assert.Null(ManifestFile.TryRead(WriteBytes("m0", [])));

    [Fact]
    public void Manifest_ThreeBytes_ReturnsNull()
        => Assert.Null(ManifestFile.TryRead(WriteBytes("m1", [0xD0, 0x17])));

    [Fact]
    public void Manifest_RandomBytes_ReturnsNull()
    {
        var rnd = new byte[65536];
        new Random(7).NextBytes(rnd);
        Assert.Null(ManifestFile.TryRead(WriteBytes("m2", rnd)));
    }

    [Fact]
    public void Manifest_PkSignatureWithCorruptZip_ReturnsNull()
        => Assert.Null(ManifestFile.TryRead(WriteBytes("m3", "PK\x03\x04"u8.ToArray().Concat(new byte[32]).ToArray())));

    [Fact]
    public void Manifest_SectionLengthBeyondEof_ReturnsNull()
    {
        var b = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(b, 0xDEADBEEF);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(4), uint.MaxValue); // claims 4 GB section
        Assert.Null(ManifestFile.TryRead(WriteBytes("m4", b)));
    }

    [Fact]
    public void Manifest_MetadataMagicButGarbageBody_ReturnsNull()
    {
        var b = new byte[8 + 4];
        BinaryPrimitives.WriteUInt32LittleEndian(b, 0x1F4812BE); // MetadataMagic
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(4), 4);
        b.AsSpan(8).Fill(0xFF); // invalid protobuf wire bytes
        Assert.Null(ManifestFile.TryRead(WriteBytes("m5", b)));
    }

    private static void Varint(List<byte> w, ulong v)
    {
        while (v >= 0x80) { w.Add((byte)(v | 0x80)); v >>= 7; }
        w.Add((byte)v);
    }

    private static byte[] ValidManifest(long depot, ulong gid, long size, bool encrypted)
    {
        var meta = new List<byte>();
        Varint(meta, (1 << 3) | 0); Varint(meta, (ulong)depot);        // field1 depot
        Varint(meta, (2 << 3) | 0); Varint(meta, gid);                 // field2 gid
        Varint(meta, (4 << 3) | 0); Varint(meta, encrypted ? 1u : 0u); // field4 encrypted
        Varint(meta, (5 << 3) | 0); Varint(meta, (ulong)size);         // field5 size
        var b = new byte[8 + meta.Count];
        BinaryPrimitives.WriteUInt32LittleEndian(b, 0x1F4812BE);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(4), (uint)meta.Count);
        meta.CopyTo(b.AsSpan(8));
        return b;
    }

    [Fact]
    public void Manifest_ValidMinimal_Parses()
    {
        var info = ManifestFile.TryRead(WriteBytes("ok", ValidManifest(1234, 0xABCDEF, 4096, true)));
        Assert.NotNull(info);
        Assert.Equal(1234, info!.Value.DepotId);
        Assert.Equal(0xABCDEFul, info.Value.GidManifest);
        Assert.Equal(4096, info.Value.SizeOnDisk);
        Assert.True(info.Value.FilenamesEncrypted);
    }

    [Fact]
    public void Manifest_TruncatedMetadata_ReturnsNull()
    {
        var full = ValidManifest(1, 2, 3, false);
        Assert.Null(ManifestFile.TryRead(WriteBytes("m6", full[..^3]))); // declared len > bytes present
    }

    [Fact]
    public void Manifest_ZipWrapped_Parses()
    {
        var inner = ValidManifest(55, 66, 77, false);
        var p = Path.Combine(_tmp, "m7.manifest");
        using (var zip = new ZipArchive(File.Create(p), ZipArchiveMode.Create))
        {
            var e = zip.CreateEntry("x");
            using var s = e.Open();
            s.Write(inner);
        }
        var info = ManifestFile.TryRead(p);
        Assert.Equal(55, info!.Value.DepotId);
    }

    [Fact]
    public void Manifest_VarintOverflow_Malformed_ReturnsNull()
    {
        var meta = new byte[16];
        Array.Fill(meta, (byte)0xFF); // an endless varint — must terminate as malformed
        var b = new byte[8 + meta.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(b, 0x1F4812BE);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(4), (uint)meta.Length);
        meta.CopyTo(b.AsSpan(8));
        Assert.Null(ManifestFile.TryRead(WriteBytes("m8", b)));
    }

    // ── BinaryVdf (existing parser, quick adversarial pass) ──────────────────

    [Fact]
    public void Vdf_EmptyStream_ReturnsEmptyTable()
    {
        using var ms = new MemoryStream();
        var t = LuaTools.Domain.AppInfo.BinaryVdf.Read(ms, [], indexedKeys: false);
        Assert.Empty(t.Items);
    }

    [Fact]
    public void Vdf_ExcessiveNesting_ThrowsNotStackOverflow()
    {
        // 200 nested Table markers, each a single byte + cstring name + deeper table.
        // Before the depth cap this recursed until the process died on StackOverflowException.
        var bytes = new List<byte>();
        for (int i = 0; i < 200; i++)
        {
            bytes.Add((byte)LuaTools.Domain.AppInfo.VdfType.Table);
            bytes.Add((byte)'a'); bytes.Add(0);
        }
        using var ms = new MemoryStream(bytes.ToArray());
        Assert.Throws<InvalidDataException>(() =>
            LuaTools.Domain.AppInfo.BinaryVdf.Read(ms, [], indexedKeys: false));
    }

    [Fact]
    public void Vdf_UnknownTypeMarker_ThrowsDataException()
    {
        using var ms = new MemoryStream([0x77, (byte)'x', 0, 0, 0, 0, 0]);
        Assert.Throws<InvalidDataException>(() =>
            LuaTools.Domain.AppInfo.BinaryVdf.Read(ms, [], indexedKeys: false));
    }
}
