using System.IO;
using System.IO.Compression;
using System.Text;
using LuaTools.Presentation.Services;
using LuaTools.Domain;
using LuaTools.Application.Abstractions;
using LuaTools.Domain.Downloads;
using SharpCompress.Writers.SevenZip;
using Xunit;

namespace LuaTools.Tests;

/// <summary>MOD-TEST-002 fixtures for <see cref="SafeExtractor"/>.</summary>
public class SafeExtractorTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), $"safex_{Guid.NewGuid():N}");

    public void Dispose()
    {
        try { if (Directory.Exists(_tmp)) Directory.Delete(_tmp, recursive: true); } catch { }
    }

    private string MakeZip(params (string name, string content)[] entries)
    {
        string zip = Path.Combine(_tmp, $"{Guid.NewGuid():N}.zip");
        Directory.CreateDirectory(_tmp);
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            foreach (var (name, content) in entries)
            {
                var e = archive.CreateEntry(name);
                using var w = new StreamWriter(e.Open());
                w.Write(content);
            }
        }
        return zip;
    }

    /// <summary>Binary-entry variant: incompressible bytes so a size check fires before the ratio one.</summary>
    private string MakeBinZip(string name, int bytes)
    {
        string zip = Path.Combine(_tmp, $"{Guid.NewGuid():N}.zip");
        Directory.CreateDirectory(_tmp);
        var data = new byte[bytes];
        new Random(42).NextBytes(data);
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            var e = archive.CreateEntry(name);
            using var s = e.Open();
            s.Write(data, 0, data.Length);
        }
        return zip;
    }

    private string Make7z(params (string name, string content)[] entries)
    {
        string path = Path.Combine(_tmp, $"{Guid.NewGuid():N}.7z");
        Directory.CreateDirectory(_tmp);
        using var fs = File.Create(path);
        using (var writer = new SevenZipWriter(fs, new SevenZipWriterOptions()))
        {
            foreach (var (name, content) in entries)
            {
                using var ms = new MemoryStream(Encoding.UTF8.GetBytes(content));
                writer.Write(name, ms, null);
            }
        }
        return path;
    }

    private string Dest() => Path.Combine(_tmp, "out", Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task Extracts_Legit_Zip()
    {
        string zip = MakeZip(("a/b.txt", "hello"), ("c.txt", "world"));
        var r = await SafeExtractor.ExtractZipAsync(zip, Dest());
        Assert.Equal(2, r.FileCount);
        Assert.True(File.Exists(Path.Combine(r.Directory, "a", "b.txt")));
        Assert.Equal(2, r.RelativePaths.Count);
    }

    [Theory]
    [InlineData("../evil.txt")]
    [InlineData("a/../../evil.txt")]
    [InlineData("..\\evil.txt")]
    [InlineData("/abs/path.txt")]
    [InlineData("C:/Windows/evil.txt")]
    public async Task Rejects_Traversal(string evil)
    {
        string zip = MakeZip((evil, "x"));
        await Assert.ThrowsAsync<ExtractionException>(() => SafeExtractor.ExtractZipAsync(zip, Dest()));
        Assert.False(File.Exists(Path.Combine(_tmp, "evil.txt")));
    }

    [Theory]
    [InlineData("CON")]
    [InlineData("con.txt")]   // stem CON is still a device name
    [InlineData("aux.txt")]
    [InlineData("NUL")]
    [InlineData("dir/com1.txt")]
    public async Task Rejects_Windows_Reserved_Names(string name)
    {
        string zip = MakeZip((name, "x"));
        var ex = await Assert.ThrowsAsync<ExtractionException>(() => SafeExtractor.ExtractZipAsync(zip, Dest()));
        Assert.Equal("extract.reserved-name", ex.Failure.Code);
    }

    [Fact]
    public async Task Rejects_Nested_Archive_Over_Limit()
    {
        // Nested archives are written as plain files (never opened) up to MaxNestedArchives;
        // exceeding the bound still fails closed.
        var limits = new ExtractionPolicy { MaxNestedArchives = 1 };
        string zip = MakeZip(("one.zip", "x"), ("two.zip", "y"));
        var ex = await Assert.ThrowsAsync<ExtractionException>(() => SafeExtractor.ExtractZipAsync(zip, Dest(), limits));
        Assert.Equal("extract.nested-archive", ex.Failure.Code);
    }

    [Fact]
    public async Task Rejects_Too_Many_Entries()
    {
        var entries = Enumerable.Range(0, 5).Select(i => ($"f{i}.txt", "x")).ToArray();
        string zip = MakeZip(entries);
        var ex = await Assert.ThrowsAsync<ExtractionException>(() =>
            SafeExtractor.ExtractZipAsync(zip, Dest(), new ExtractionPolicy { MaxEntries = 3 }));
        Assert.Equal("extract.too-many-entries", ex.Failure.Code);
    }

    [Fact]
    public async Task Rejects_Over_Size_Cap()
    {
        string zip = MakeBinZip("big.bin", 10_000);
        var ex = await Assert.ThrowsAsync<ExtractionException>(() =>
            SafeExtractor.ExtractZipAsync(zip, Dest(), new ExtractionPolicy { MaxTotalUncompressedBytes = 100 }));
        Assert.Equal("extract.too-large", ex.Failure.Code);
    }

    [Fact]
    public async Task Failed_Extraction_Cleans_Partial_Output()
    {
        string zip = MakeZip(("ok/first.txt", "fine"), ("../evil.txt", "x"));
        string dest = Dest();
        await Assert.ThrowsAsync<ExtractionException>(() => SafeExtractor.ExtractZipAsync(zip, dest));
        // The first file was written before the bad entry — must have been removed.
        Assert.False(File.Exists(Path.Combine(dest, "ok", "first.txt")));
    }

    // ── .7z support (SharpCompress) — same limits as the zip path ──

    [Fact]
    public async Task ExtractArchive_7z_Legit()
    {
        string seven = Make7z(("a/b.txt", "hello"), ("c.txt", "world"));
        var r = await SafeExtractor.ExtractArchiveAsync(seven, Dest());
        Assert.Equal(2, r.FileCount);
        Assert.Equal("hello", File.ReadAllText(Path.Combine(r.Directory, "a", "b.txt")));
        Assert.Equal("world", File.ReadAllText(Path.Combine(r.Directory, "c.txt")));
    }

    [Fact]
    public async Task ExtractArchive_Dispatches_Zip()
    {
        string zip = MakeZip(("a.txt", "zip-content"));
        var r = await SafeExtractor.ExtractArchiveAsync(zip, Dest());
        Assert.Equal("zip-content", File.ReadAllText(Path.Combine(r.Directory, "a.txt")));
    }

    [Fact]
    public async Task ExtractArchive_Rejects_Unsupported_Extension()
    {
        Directory.CreateDirectory(_tmp);
        string rar = Path.Combine(_tmp, $"{Guid.NewGuid():N}.rar");
        File.WriteAllText(rar, "not an archive");
        var ex = await Assert.ThrowsAsync<ExtractionException>(() => SafeExtractor.ExtractArchiveAsync(rar, Dest()));
        Assert.Equal("extract.unsupported-format", ex.Failure.Code);
    }

    [Theory]
    [InlineData("../evil.txt")]
    [InlineData("a/../../evil.txt")]
    // NB: "C:/Windows/evil.txt" can't be fixture'd — SharpCompress's writer strips the drive
    // prefix on write. ResolveEntryPath still rejects ':' keys from foreign 7z tools.
    public async Task SevenZip_Rejects_Traversal(string evil)
    {
        string seven = Make7z((evil, "x"));
        var ex = await Assert.ThrowsAsync<ExtractionException>(() => SafeExtractor.ExtractArchiveAsync(seven, Dest()));
        Assert.Equal("extract.unsafe-path", ex.Failure.Code);
        Assert.False(File.Exists(Path.Combine(_tmp, "evil.txt")));
    }

    [Fact]
    public async Task SevenZip_Rejects_Too_Many_Entries()
    {
        var entries = Enumerable.Range(0, 5).Select(i => ($"f{i}.txt", "x")).ToArray();
        string seven = Make7z(entries);
        var ex = await Assert.ThrowsAsync<ExtractionException>(() =>
            SafeExtractor.ExtractArchiveAsync(seven, Dest(), new ExtractionPolicy { MaxEntries = 3 }));
        Assert.Equal("extract.too-many-entries", ex.Failure.Code);
    }

    [Fact]
    public async Task SevenZip_Rejects_Over_Size_Cap()
    {
        // Incompressible payload keeps the archive ratio ~1:1 so the size cap — not the
        // expansion-ratio guard — is what fires.
        var rng = new Random(42);
        var data = new byte[50_000];
        rng.NextBytes(data);
        Directory.CreateDirectory(_tmp);
        string seven = Path.Combine(_tmp, $"{Guid.NewGuid():N}.7z");
        using (var fs = File.Create(seven))
        using (var writer = new SevenZipWriter(fs, new SevenZipWriterOptions()))
        {
            using var ms = new MemoryStream(data);
            writer.Write("big.bin", ms, null);
        }
        var ex = await Assert.ThrowsAsync<ExtractionException>(() =>
            SafeExtractor.ExtractArchiveAsync(seven, Dest(), new ExtractionPolicy { MaxTotalUncompressedBytes = 10_000 }));
        Assert.Equal("extract.too-large", ex.Failure.Code);
    }

    [Fact]
    public async Task SevenZip_Rejects_Expansion_Ratio()
    {
        // ~50 KB of one repeated char compresses to a few hundred bytes → ratio ≫ 100:1.
        string seven = Make7z(("bomb.txt", new string('A', 50_000)));
        var ex = await Assert.ThrowsAsync<ExtractionException>(() =>
            SafeExtractor.ExtractArchiveAsync(seven, Dest(), new ExtractionPolicy
            { MaxTotalUncompressedBytes = long.MaxValue, MaxCompressionRatio = 10 }));
        Assert.Equal("extract.expansion-ratio", ex.Failure.Code);
    }

    [Fact]
    public async Task SevenZip_Failed_Extraction_Cleans_Partial_Output()
    {
        string seven = Make7z(("ok/first.txt", "fine"), ("../evil.txt", "x"));
        string dest = Dest();
        await Assert.ThrowsAsync<ExtractionException>(() => SafeExtractor.ExtractArchiveAsync(seven, dest));
        Assert.False(File.Exists(Path.Combine(dest, "ok", "first.txt")));
    }

    [Fact]
    public async Task SevenZip_Staged_Extract_Works()
    {
        string dest = Path.Combine(_tmp, "tool7z");
        Directory.CreateDirectory(dest);
        File.WriteAllText(Path.Combine(dest, "old.txt"), "old");
        string seven = Make7z(("new.txt", "new-content"));

        var result = await SafeExtractor.ExtractArchiveStagedAsync(seven, dest);

        Assert.Equal("new-content", File.ReadAllText(Path.Combine(dest, "new.txt")));
        Assert.Equal("old", File.ReadAllText(Path.Combine(dest, "old.txt"))); // untouched files survive
        Assert.Empty(Directory.GetDirectories(_tmp, "*.staging-*"));
        Assert.Equal(1, result.FileCount);
    }

    [Fact]
    public void ResolveEntryPath_Allows_Normal()
    {
        var dest = SafeExtractor.ResolveEntryPath(Dest(), "a/b/c.txt");
        Assert.NotNull(dest);
    }

    [Fact]
    public void ResolveEntryPath_Rejects_DotDot()
    {
        Assert.Null(SafeExtractor.ResolveEntryPath(Dest(), "../x.txt"));
    }

    // ── MOD-SEC-002: executable inspection ──

    [Fact]
    public void Inspector_Flags_Scripts_And_Binaries_Only()
    {
        Directory.CreateDirectory(_tmp);
        File.WriteAllText(Path.Combine(_tmp, "setup.exe"), "MZ fake");
        File.WriteAllText(Path.Combine(_tmp, "run.bat"), "echo hi");
        File.WriteAllText(Path.Combine(_tmp, "readme.txt"), "harmless");

        var found = ExecutableInspector.Inspect(_tmp, ["setup.exe", "run.bat", "readme.txt"]);
        Assert.Equal(2, found.Count);
        Assert.Equal(ExecutableKind.Pe, found[0].Kind);
        Assert.Equal(ExecutableKind.Script, found[1].Kind);
        Assert.Equal(SignatureStatus.NotApplicable, found[1].Signature);
        Assert.NotEmpty(found[0].Sha256);
    }

    [Fact]
    public void Inspector_Clean_Tree_Returns_Nothing()
    {
        Directory.CreateDirectory(_tmp);
        File.WriteAllText(Path.Combine(_tmp, "a.txt"), "x");
        Assert.Empty(ExecutableInspector.Inspect(_tmp, ["a.txt"]));
    }
}

public class StagedExtractionTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), $"staged_{Guid.NewGuid():N}");

    public void Dispose()
    {
        try { if (Directory.Exists(_tmp)) Directory.Delete(_tmp, recursive: true); } catch { }
    }

    private string MakeZip(params (string name, string content)[] entries)
    {
        string zip = Path.Combine(_tmp, $"{Guid.NewGuid():N}.zip");
        Directory.CreateDirectory(_tmp);
        using var archive = ZipFile.Open(zip, ZipArchiveMode.Create);
        foreach (var (name, content) in entries)
        {
            var e = archive.CreateEntry(name);
            using var w = new StreamWriter(e.Open());
            w.Write(content);
        }
        return zip;
    }

    [Fact]
    public async Task Staged_Extract_Overwrites_Existing_Files()
    {
        string dest = Path.Combine(_tmp, "tool");
        Directory.CreateDirectory(dest);
        File.WriteAllText(Path.Combine(dest, "a.exe"), "old");
        string zip = MakeZip(("a.exe", "new"), ("lib/b.dll", "dll"));

        var result = await SafeExtractor.ExtractZipStagedAsync(zip, dest);

        Assert.Equal("new", File.ReadAllText(Path.Combine(dest, "a.exe")));
        Assert.Equal("dll", File.ReadAllText(Path.Combine(dest, "lib", "b.dll")));
        Assert.Equal(2, result.FileCount);
        // Staging dir is cleaned up.
        Assert.Empty(Directory.GetDirectories(_tmp, "*.staging-*"));
    }

    [Fact]
    public async Task Staged_Extract_Keeps_Old_Install_On_Safety_Violation()
    {
        string dest = Path.Combine(_tmp, "tool");
        Directory.CreateDirectory(dest);
        File.WriteAllText(Path.Combine(dest, "a.exe"), "old");
        string zip = MakeZip(("../escape.txt", "x"));

        await Assert.ThrowsAsync<ExtractionException>(
            () => SafeExtractor.ExtractZipStagedAsync(zip, dest));

        // The previous install is untouched — ExtractZipAsync's in-dir cleanup can't reach it.
        Assert.Equal("old", File.ReadAllText(Path.Combine(dest, "a.exe")));
        Assert.False(File.Exists(Path.Combine(_tmp, "escape.txt")));
    }

    [Fact]
    public async Task Staged_Extract_Allows_Bounded_Nested_Archives()
    {
        string dest = Path.Combine(_tmp, "tool");
        string zip = MakeZip(("payload.zip", "PK-bytes"), ("a.txt", "ok"));

        var result = await SafeExtractor.ExtractZipStagedAsync(zip, dest);

        Assert.Equal("PK-bytes", File.ReadAllText(Path.Combine(dest, "payload.zip")));
        Assert.Equal(2, result.FileCount);
    }

    [Fact]
    public async Task Nested_Archive_Over_Limit_Still_Rejected()
    {
        string dest = Path.Combine(_tmp, "tool");
        var limits = new ExtractionPolicy { MaxNestedArchives = 1 };
        string zip = MakeZip(("one.zip", "x"), ("two.7z", "y"));

        await Assert.ThrowsAsync<ExtractionException>(
            () => SafeExtractor.ExtractZipStagedAsync(zip, dest, limits));
    }

    [Fact]
    public void Provenance_Writes_And_Sanitizes_Record()
    {
        string dir = Path.Combine(_tmp, "tool");
        ToolProvenanceStore.Write(dir, new ToolProvenance(
            "My Tool!", "https://example.com/t.zip", "v1.2", "abc123",
            "Valid", new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)));

        string[] files = Directory.GetFiles(dir, "*.provenance.json");
        Assert.Single(files);
        string json = File.ReadAllText(files[0]);
        Assert.Contains("example.com/t.zip", json);
        Assert.Contains("abc123", json);
        Assert.Contains("Valid", json);
    }
}
