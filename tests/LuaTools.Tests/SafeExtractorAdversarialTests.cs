using System.IO;
using System.IO.Compression;
using System.Text;
using SharpCompress.Writers.SevenZip;
using Xunit;

namespace LuaTools.Tests;

/// <summary>
/// Adversarial matrix for the unified archive pipeline (epic: safe-extraction contract).
/// Covers what the happy-path suite can't: format/content mismatch, corrupt containers,
/// Windows path tricks (ADS, trailing dots, device names, UNC), collision normalization,
/// staged-commit rollback, cancellation, per-destination serialization and the orphan
/// staging sweeper.
/// </summary>
public class SafeExtractorAdversarialTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), $"safexadv_{Guid.NewGuid():N}");

    public void Dispose()
    {
        try { if (Directory.Exists(_tmp)) Directory.Delete(_tmp, recursive: true); } catch { }
    }

    // ── Fixtures ─────────────────────────────────────────────────────────────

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

    private string MakeBinZip(string name, int bytes)
    {
        string zip = Path.Combine(_tmp, $"{Guid.NewGuid():N}.zip");
        Directory.CreateDirectory(_tmp);
        var data = new byte[bytes];
        new Random(42).NextBytes(data);
        using var archive = ZipFile.Open(zip, ZipArchiveMode.Create);
        var e = archive.CreateEntry(name);
        using var s = e.Open();
        s.Write(data, 0, data.Length);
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

    private static string CodeOf(ExtractionException ex) => ex.Failure.Code;

    // ── Format detection: content wins, extension must agree ─────────────────

    [Fact]
    public async Task Zip_Content_With_7z_Extension_Is_Rejected()
    {
        string zip = MakeZip(("a.txt", "x"));
        string renamed = Path.Combine(_tmp, $"{Guid.NewGuid():N}.7z");
        File.Move(zip, renamed);

        var ex = await Assert.ThrowsAsync<ExtractionException>(
            () => SafeExtractor.ExtractArchiveAsync(renamed, Dest()));
        Assert.Equal("extract.format-mismatch", CodeOf(ex));
    }

    [Fact]
    public async Task SevenZip_Content_With_Zip_Extension_Is_Rejected()
    {
        string seven = Make7z(("a.txt", "x"));
        string renamed = Path.Combine(_tmp, $"{Guid.NewGuid():N}.zip");
        File.Move(seven, renamed);

        var ex = await Assert.ThrowsAsync<ExtractionException>(
            () => SafeExtractor.ExtractArchiveAsync(renamed, Dest()));
        Assert.Equal("extract.format-mismatch", CodeOf(ex));
    }

    [Theory]
    [InlineData("zip")]
    [InlineData("7z")]
    public async Task Supported_Extension_With_Text_Content_Is_Corrupt(string ext)
    {
        Directory.CreateDirectory(_tmp);
        string fake = Path.Combine(_tmp, $"{Guid.NewGuid():N}.{ext}");
        File.WriteAllText(fake, "this is plainly not an archive");

        var ex = await Assert.ThrowsAsync<ExtractionException>(
            () => SafeExtractor.ExtractArchiveAsync(fake, Dest()));
        Assert.Equal("extract.corrupt", CodeOf(ex));
    }

    [Fact]
    public async Task Empty_File_With_Zip_Extension_Is_Corrupt()
    {
        Directory.CreateDirectory(_tmp);
        string empty = Path.Combine(_tmp, $"{Guid.NewGuid():N}.zip");
        File.WriteAllBytes(empty, []);

        var ex = await Assert.ThrowsAsync<ExtractionException>(
            () => SafeExtractor.ExtractArchiveAsync(empty, Dest()));
        Assert.Equal("extract.corrupt", CodeOf(ex));
    }

    [Fact]
    public async Task Bare_Signature_Without_Central_Directory_Is_Corrupt()
    {
        // Starts with PK\x03\x04 (passes magic-byte detection) but has no real structure.
        Directory.CreateDirectory(_tmp);
        string fake = Path.Combine(_tmp, $"{Guid.NewGuid():N}.zip");
        File.WriteAllBytes(fake, [0x50, 0x4B, 0x03, 0x04, 0x14, 0x00]);

        var ex = await Assert.ThrowsAsync<ExtractionException>(
            () => SafeExtractor.ExtractArchiveAsync(fake, Dest()));
        Assert.Equal("extract.corrupt", CodeOf(ex));
    }

    [Fact]
    public async Task Archive_Content_With_NonArchive_Extension_Is_Unsupported()
    {
        string zip = MakeZip(("a.txt", "x"));
        string txt = Path.Combine(_tmp, $"{Guid.NewGuid():N}.txt");
        File.Move(zip, txt);

        var ex = await Assert.ThrowsAsync<ExtractionException>(
            () => SafeExtractor.ExtractArchiveAsync(txt, Dest()));
        Assert.Equal("extract.unsupported-format", CodeOf(ex));
    }

    [Fact]
    public async Task Missing_Archive_Is_IO_Failure()
    {
        var ex = await Assert.ThrowsAsync<ExtractionException>(
            () => SafeExtractor.ExtractArchiveAsync(Path.Combine(_tmp, "nope.zip"), Dest()));
        Assert.Equal("extract.io-failure", CodeOf(ex));
    }

    [Fact]
    public void ArchiveReader_Open_Stream_Detects_Format_By_Content()
    {
        string zip = MakeZip(("a.txt", "zip"));
        using (var fs = File.OpenRead(zip))
        using (var reader = ArchiveReader.Open(fs))
        {
            Assert.Equal(ArchiveFormat.Zip, reader.Format);
            Assert.Single(reader.Entries);
        }

        string seven = Make7z(("a.txt", "7z"));
        using (var fs = File.OpenRead(seven))
        using (var reader = ArchiveReader.Open(fs))
        {
            Assert.Equal(ArchiveFormat.SevenZip, reader.Format);
        }
    }

    [Fact]
    public void ArchiveReader_Open_Stream_Enforces_Expected_Format()
    {
        string zip = MakeZip(("a.txt", "x"));
        using var fs = File.OpenRead(zip);
        var ex = Assert.Throws<ExtractionException>(
            () => ArchiveReader.Open(fs, ArchiveFormat.SevenZip));
        Assert.Equal("extract.format-mismatch", CodeOf(ex));
    }

    // ── Path validation matrix (direct, no archive fixture needed) ───────────

    [Theory]
    // traversal
    [InlineData("../x.txt", "extract.unsafe-path")]
    [InlineData("a/../../x.txt", "extract.unsafe-path")]
    [InlineData("./x.txt/../y.txt", "extract.unsafe-path")]
    [InlineData("..", "extract.unsafe-path")]
    [InlineData(".", "extract.unsafe-path")]
    // absolute / UNC / drive / ADS — ':' covers both drive letters and NTFS streams
    [InlineData("/abs/x.txt", "extract.absolute-path")]
    [InlineData("//server/share/x.txt", "extract.absolute-path")]
    [InlineData("\\\\server\\share\\x.txt", "extract.absolute-path")]
    [InlineData("C:/Windows/x.txt", "extract.drive-or-ads")]
    [InlineData("file.txt:stream", "extract.drive-or-ads")]
    [InlineData("dir/file.txt:$DATA", "extract.drive-or-ads")]
    // Windows device names — stem match, any segment
    [InlineData("CON", "extract.reserved-name")]
    [InlineData("con.txt", "extract.reserved-name")]
    [InlineData("AUX.txt", "extract.reserved-name")]
    [InlineData("dir/NUL/x.txt", "extract.reserved-name")]
    [InlineData("lpt3.dat", "extract.reserved-name")]
    // trailing dots/spaces — Windows strips them → silent collision
    [InlineData("file.", "extract.trailing-dot-space")]
    [InlineData("dir ./x.txt", "extract.trailing-dot-space")]
    [InlineData("...", "extract.trailing-dot-space")]
    // control characters
    [InlineData("a\u0001b.txt", "extract.bad-chars")]
    [InlineData("tab\tname.txt", "extract.bad-chars")]
    public void ValidateEntryPath_Rejects_With_Stable_Code(string entry, string expectedCode)
    {
        var r = SafeExtractor.ValidateEntryPath(Dest(), entry);
        Assert.False(r.Ok);
        Assert.Equal(expectedCode, r.ErrorCode);
    }

    [Fact]
    public void ValidateEntryPath_Rejects_Overlong_Segment_And_Path()
    {
        string longName = new('x', 300);
        Assert.Equal("extract.name-too-long",
            SafeExtractor.ValidateEntryPath(Dest(), longName).ErrorCode);

        // 30 segments × ~40 chars: depth is fine (30 < 32) but the path exceeds 1024 chars.
        string deep = string.Join('/', Enumerable.Repeat(new string('d', 39), 30));
        Assert.True(deep.Length > 1024);
        Assert.Equal("extract.path-too-long",
            SafeExtractor.ValidateEntryPath(Dest(), deep).ErrorCode);
    }

    [Fact]
    public void ValidateEntryPath_Enforces_Path_Depth()
    {
        var tight = new ExtractionPolicy { MaxPathDepth = 3 };
        var r = SafeExtractor.ValidateEntryPath(Dest(), "a/b/c/d.txt", tight);
        Assert.Equal("extract.path-too-deep", r.ErrorCode);
        Assert.True(SafeExtractor.ValidateEntryPath(Dest(), "a/b/c.txt", tight).Ok);
    }

    [Theory]
    [InlineData("a/b/c.txt")]
    [InlineData("plain.txt")]
    [InlineData("dir.with.dots/file-name_v2 (final).lua")]
    [InlineData("file .txt")]   // space before the extension is legal on Windows
    [InlineData("ünïcode/.txt")]
    public void ValidateEntryPath_Allows_Normal_Paths(string entry)
    {
        Assert.True(SafeExtractor.ValidateEntryPath(Dest(), entry).Ok);
    }

    // ── End-to-end: hostile entries actually stop the pipeline ───────────────

    [Theory]
    [InlineData("file.txt:stream")]
    [InlineData("file.")]
    [InlineData("CON.txt")]
    [InlineData("/abs/x.txt")]
    public async Task Zip_Pipeline_Rejects_Hostile_Paths(string evil)
    {
        string zip = MakeZip(("ok.txt", "fine"), (evil, "x"));
        string dest = Dest();
        var ex = await Assert.ThrowsAsync<ExtractionException>(
            () => SafeExtractor.ExtractZipAsync(zip, dest));
        Assert.StartsWith("extract.", ex.Failure.Code);
        // Phase A validates everything before a single byte lands — nothing may exist.
        Assert.False(Directory.Exists(dest) && Directory.EnumerateFileSystemEntries(dest).Any());
    }

    [Fact]
    public async Task Zip_Duplicate_Entries_Are_Rejected()
    {
        string zip = MakeZip(("a.txt", "one"), ("a.txt", "two"));
        var ex = await Assert.ThrowsAsync<ExtractionException>(
            () => SafeExtractor.ExtractZipAsync(zip, Dest()));
        Assert.Equal("extract.duplicate-entry", CodeOf(ex));
    }

    [Fact]
    public async Task Zip_Case_Collision_Is_Rejected_On_Windows()
    {
        if (!OperatingSystem.IsWindows()) return;
        string zip = MakeZip(("FILE.TXT", "one"), ("file.txt", "two"));
        var ex = await Assert.ThrowsAsync<ExtractionException>(
            () => SafeExtractor.ExtractZipAsync(zip, Dest()));
        Assert.Equal("extract.duplicate-entry", CodeOf(ex));
    }

    [Fact]
    public async Task Zip_Normalized_Collision_Is_Rejected()
    {
        // "a//b.txt" and "a/b.txt" normalize to the same destination.
        string zip = MakeZip(("a//b.txt", "one"), ("a/b.txt", "two"));
        var ex = await Assert.ThrowsAsync<ExtractionException>(
            () => SafeExtractor.ExtractZipAsync(zip, Dest()));
        Assert.Equal("extract.duplicate-entry", CodeOf(ex));
    }

    [Fact]
    public async Task SevenZip_Duplicate_Entries_Are_Rejected()
    {
        string seven = Make7z(("a.txt", "one"), ("a.txt", "two"));
        var ex = await Assert.ThrowsAsync<ExtractionException>(
            () => SafeExtractor.ExtractArchiveAsync(seven, Dest()));
        Assert.Equal("extract.duplicate-entry", CodeOf(ex));
    }

    [Fact]
    public async Task SevenZip_Nested_Archive_Count_Shares_The_Cap()
    {
        string seven = Make7z(("one.zip", "x"), ("two.zip", "y"));
        var ex = await Assert.ThrowsAsync<ExtractionException>(
            () => SafeExtractor.ExtractArchiveAsync(seven, Dest(),
                new ExtractionPolicy { MaxNestedArchives = 1 }));
        Assert.Equal("extract.nested-archive", CodeOf(ex));
    }

    [Fact]
    public async Task Single_Entry_Cap_Fires_Before_Total_Cap()
    {
        string zip = MakeBinZip("big.bin", 10_000);
        var ex = await Assert.ThrowsAsync<ExtractionException>(
            () => SafeExtractor.ExtractZipAsync(zip, Dest(), new ExtractionPolicy
            {
                MaxSingleEntryBytes = 100,
                MaxTotalUncompressedBytes = long.MaxValue,
            }));
        Assert.Equal("extract.entry-too-large", CodeOf(ex));
    }

    // ── Staged commit: rollback on mid-commit failure ────────────────────────

    [Fact]
    public async Task Staged_Commit_Failure_Restores_Previous_Install()
    {
        string dest = Path.Combine(_tmp, "tool");
        Directory.CreateDirectory(dest);
        File.WriteAllText(Path.Combine(dest, "victim.txt"), "old-content");
        // "blocker" exists as a FILE — promoting "blocker/x.txt" must fail mid-commit.
        File.WriteAllText(Path.Combine(dest, "blocker"), "i-am-a-file");

        string zip = MakeZip(("victim.txt", "new-content"), ("blocker/x.txt", "x"));

        var ex = await Assert.ThrowsAsync<ExtractionException>(
            () => SafeExtractor.ExtractZipStagedAsync(zip, dest));
        Assert.Equal("extract.commit-failed", CodeOf(ex));

        // victim.txt was already promoted when the commit blew up — rollback must restore it.
        Assert.Equal("old-content", File.ReadAllText(Path.Combine(dest, "victim.txt")));
        Assert.Equal("i-am-a-file", File.ReadAllText(Path.Combine(dest, "blocker")));
        Assert.False(File.Exists(Path.Combine(dest, "blocker", "x.txt")));
        // No backup/staging litter.
        Assert.Empty(Directory.GetDirectories(_tmp, "*.backup-*"));
        Assert.Empty(Directory.GetDirectories(_tmp, "*.staging-*"));
    }

    [Fact]
    public async Task Staged_Commit_Cancellation_Rolls_Back()
    {
        string dest = Path.Combine(_tmp, "tool");
        Directory.CreateDirectory(dest);
        File.WriteAllText(Path.Combine(dest, "victim.txt"), "old-content");
        string zip = MakeZip(("victim.txt", "new"), ("b.txt", "b"), ("c.txt", "c"));

        using var cts = new CancellationTokenSource();
        cts.CancelAfter(1); // may fire during commit — either way, dest must stay consistent
        try
        {
            await SafeExtractor.ExtractZipStagedAsync(zip, dest, ct: cts.Token);
        }
        catch (OperationCanceledException) { }
        catch (ExtractionException) { }

        // Whatever happened, victim.txt must not be left half-promoted: either the old
        // content survived or the new content landed atomically (never a torn state).
        string content = File.ReadAllText(Path.Combine(dest, "victim.txt"));
        Assert.True(content is "old-content" or "new");
    }

    [Fact]
    public async Task Concurrent_Staged_Extracts_To_Same_Dest_Serialize()
    {
        string dest = Path.Combine(_tmp, "tool");
        Directory.CreateDirectory(dest);
        string zipA = MakeZip(("a.txt", "from-a"));
        string zipB = MakeZip(("b.txt", "from-b"));

        await Task.WhenAll(
            SafeExtractor.ExtractZipStagedAsync(zipA, dest),
            SafeExtractor.ExtractZipStagedAsync(zipB, dest));

        Assert.Equal("from-a", File.ReadAllText(Path.Combine(dest, "a.txt")));
        Assert.Equal("from-b", File.ReadAllText(Path.Combine(dest, "b.txt")));
        Assert.Empty(Directory.GetDirectories(_tmp, "*.staging-*"));
    }

    [Fact]
    public async Task Precancelled_Token_Throws_Without_Writing()
    {
        string zip = MakeZip(("a.txt", "x"));
        string dest = Dest();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => SafeExtractor.ExtractZipAsync(zip, dest, ct: cts.Token));
        Assert.False(File.Exists(Path.Combine(dest, "a.txt")));
    }

    // ── Orphan staging sweeper ───────────────────────────────────────────────

    [Fact]
    public async Task Orphaned_Staging_Dirs_Are_Swept_But_Live_Ops_Are_Kept()
    {
        // The sweeper scans the DESTINATION's parent — put the orphans where it looks.
        string parent = Path.Combine(_tmp, "sweep");
        string dest = Path.Combine(parent, "tool");
        Directory.CreateDirectory(parent);

        // Dead-pid marker → orphan → swept.
        string dead = Path.Combine(parent, "tool.staging-deadbeef");
        Directory.CreateDirectory(dead);
        File.WriteAllText(Path.Combine(dead, ".luatools-op"), "0|0");

        // Live-pid marker (us) → owned by a running op → kept.
        string live = Path.Combine(parent, "other.staging-cafebabe");
        Directory.CreateDirectory(live);
        File.WriteAllText(Path.Combine(live, ".luatools-op"), $"{Environment.ProcessId}|{DateTime.UtcNow.Ticks}");

        // Unmarked but fresh → can't prove it's ours → kept.
        string fresh = Path.Combine(parent, "third.staging-12345678");
        Directory.CreateDirectory(fresh);

        // Unmarked and old → orphan → swept.
        string old = Path.Combine(parent, "fourth.staging-87654321");
        Directory.CreateDirectory(old);
        Directory.SetCreationTimeUtc(old, DateTime.UtcNow.AddDays(-2));

        string zip = MakeZip(("a.txt", "x"));
        await SafeExtractor.ExtractZipStagedAsync(zip, dest);

        Assert.False(Directory.Exists(dead));
        Assert.True(Directory.Exists(live));
        Assert.True(Directory.Exists(fresh));
        Assert.False(Directory.Exists(old));
    }

    // ── Result contract ──────────────────────────────────────────────────────

    [Fact]
    public async Task Result_Carries_Format_Entry_And_Byte_Stats()
    {
        string zip = MakeZip(("a/b.txt", "hello"), ("c.txt", "world!"));
        var r = await SafeExtractor.ExtractZipAsync(zip, Dest());

        Assert.Equal(ArchiveFormat.Zip, r.Format);
        Assert.Equal(2, r.EntryCount);
        Assert.True(r.ArchiveBytes > 0);
        Assert.True(r.Duration > TimeSpan.Zero);
        Assert.Equal(r.RelativePaths.Count, r.FileCount);
        Assert.True(r.TotalBytes > 0);
        Assert.Equal(r.TotalBytes, new FileInfo(Path.Combine(r.Directory, "a", "b.txt")).Length
                                   + new FileInfo(Path.Combine(r.Directory, "c.txt")).Length);
    }

    [Fact]
    public async Task SevenZip_Result_Reports_SevenZip_Format()
    {
        string seven = Make7z(("a.txt", "x"));
        var r = await SafeExtractor.ExtractArchiveAsync(seven, Dest());
        Assert.Equal(ArchiveFormat.SevenZip, r.Format);
    }

    // ── Policy validation ────────────────────────────────────────────────────

    [Theory]
    [InlineData(0, 1L, 1L, 1.0)]
    [InlineData(-1, 1L, 1L, 1.0)]
    public void Policy_Rejects_Nonsense_Caps(int maxEntries, long total, long single, double ratio)
    {
        var bad = new ExtractionPolicy
        {
            MaxEntries = maxEntries,
            MaxTotalUncompressedBytes = total,
            MaxSingleEntryBytes = single,
            MaxCompressionRatio = ratio,
        };
        Assert.Throws<ArgumentOutOfRangeException>(() => bad.Validate());
    }

    [Fact]
    public void Policy_Rejects_Ratio_Below_One()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new ExtractionPolicy { MaxCompressionRatio = 0.5 }.Validate());
    }

    // ── Reparse point (junction) in destination ──────────────────────────────

    [Fact]
    public async Task Extraction_Through_Junction_In_Dest_Is_Rejected()
    {
        string outside = Path.Combine(_tmp, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "secret.txt"), "do-not-touch");

        string dest = Path.Combine(_tmp, "tool");
        Directory.CreateDirectory(dest);

        // Junction needs no admin on Windows; skip silently if the platform refuses.
        var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe",
            $"/c mklink /J \"{Path.Combine(dest, "link")}\" \"{outside}\"")
        { CreateNoWindow = true, UseShellExecute = false };
        try
        {
            using var p = System.Diagnostics.Process.Start(psi);
            p?.WaitForExit(5000);
        }
        catch { return; }
        if (!Directory.Exists(Path.Combine(dest, "link"))) return;

        string zip = MakeZip(("link/evil.txt", "x"), ("ok.txt", "fine"));
        var ex = await Assert.ThrowsAsync<ExtractionException>(
            () => SafeExtractor.ExtractZipAsync(zip, dest));
        Assert.Equal("extract.unsafe-path", CodeOf(ex));
        Assert.False(File.Exists(Path.Combine(outside, "evil.txt")));
        Assert.Equal("do-not-touch", File.ReadAllText(Path.Combine(outside, "secret.txt")));
    }
}
