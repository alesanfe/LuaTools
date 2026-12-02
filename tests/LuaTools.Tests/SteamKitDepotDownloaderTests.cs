using System.IO;
using System.Net;
using LuaTools.Infrastructure.Downloads;
using SteamKit2;
using SteamKit2.CDN;
using Xunit;

namespace LuaTools.Tests;

/// <summary>
/// The native depot engine splits into a testable assembly core (<see cref="SteamKitDepotDownloader.AssembleDepotAsync"/>,
/// driven by a fake chunk fetcher and real temp dirs) and a gateway seam (<see cref="ISteamKitGateway"/>,
/// faked for the session/manifest stage). These cover resume semantics, flags, progress and the
/// unavailable→null contract that makes the external-tool fallback transparent.
/// </summary>
public sealed class SteamKitDepotDownloaderTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"lt-sk-{Guid.NewGuid():N}");
    private readonly string _out;
    private readonly FakeGateway _gw = new();
    private readonly SteamKitDepotDownloader _dl;

    public SteamKitDepotDownloaderTests()
    {
        _out = Path.Combine(_root, "out");
        _dl = new SteamKitDepotDownloader(_gw);
    }

    public void Dispose() { try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ } }

    // ── Builders ─────────────────────────────────────────────────────

    private static byte[] Fill(int len, byte b) => Enumerable.Repeat(b, len).ToArray();

    private static DepotManifest.ChunkData Chunk(byte id, byte[] data, ulong offset) => new()
    {
        ChunkID = Enumerable.Repeat(id, 20).ToArray(), // real chunk ids are SHA-1 (20 bytes)
        Checksum = SteamKitDepotDownloader.Adler32.Hash(data),
        Offset = offset,
        CompressedLength = (uint)data.Length,
        UncompressedLength = (uint)data.Length,
    };

    private static readonly byte[] Sha1 = Enumerable.Range(0, 20).Select(i => (byte)i).ToArray();

    private static DepotManifest.FileData FileEntry(string name, ulong total, params DepotManifest.ChunkData[] chunks) => new()
    {
        FileName = name,
        FileNameHash = Sha1,
        TotalSize = total,
        Chunks = [.. chunks],
        FileHash = Sha1,
    };

    private static DepotManifest Manifest(params DepotManifest.FileData[] files)
    {
        var m = new DepotManifest { Files = [.. files], CreationTime = DateTime.UtcNow };
        return m;
    }

    private static ProgressList<T> Progress<T>() => new();

    private sealed class ProgressList<T> : List<T>, IProgress<T>
    {
        public void Report(T value) => Add(value);
    }

    private sealed class FakeGateway : ISteamKitGateway
    {
        public bool SessionFails;
        public uint? FailOnChecksum;
        public DepotManifest? ManifestToReturn;
        public readonly List<DepotManifest.ChunkData> FetchedChunks = [];
        public int ManifestCalls;

        public Task EnsureSessionAsync(CancellationToken ct) =>
            SessionFails ? Task.FromException(new InvalidOperationException("no cm")) : Task.CompletedTask;

        public Task<IReadOnlyList<Server>> GetCdnServersAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<Server>>([new DnsEndPoint("cdn.test", 443)]);

        public Task<ulong> GetManifestRequestCodeAsync(uint d, uint a, ulong m, CancellationToken ct) =>
            Task.FromResult(42ul);

        public Task<string?> GetCdnAuthTokenAsync(uint a, uint d, string h, CancellationToken ct) =>
            Task.FromResult<string?>(null);

        public Task<DepotManifest> DownloadManifestAsync(
            uint d, ulong m, ulong r, Server s, byte[] k, string? t, CancellationToken ct)
        {
            ManifestCalls++;
            return Task.FromResult(ManifestToReturn ?? new DepotManifest { Files = [] });
        }

        public Task<byte[]> DownloadChunkAsync(
            uint d, DepotManifest.ChunkData c, Server s, byte[] k, string? t, CancellationToken ct)
        {
            FetchedChunks.Add(c);
            return FailOnChecksum is { } fc && c.Checksum == fc
                ? Task.FromException<byte[]>(new IOException("cdn dead"))
                : Task.FromResult(new byte[c.UncompressedLength]);
        }

        public Task<string?> TryGetDepotKeyHexAsync(uint a, uint d, CancellationToken ct) =>
            Task.FromResult<string?>(null);

        public Task<SteamKit2.KeyValue?> GetAppInfoAsync(uint appId, CancellationToken ct) =>
            Task.FromResult<SteamKit2.KeyValue?>(null);
    }

    // ── Assembly core ────────────────────────────────────────────────

    [Fact]
    public async Task Assemble_WritesChunks_AtOffsets_AndReports()
    {
        var c1 = Chunk(1, Fill(100, 0xAA), 0);
        var c2 = Chunk(2, Fill(50, 0xBB), 100);
        var manifest = Manifest(FileEntry("a.bin", 150, c1, c2));

        var fetches = 0;
        var fractions = Progress<double>();
        var created = Progress<string>();
        var phases = Progress<DepotPhase>();

        var res = await _dl.AssembleDepotAsync(manifest, null, _out, validate: false,
            fractions, phases, created,
            (chunk, ct) =>
            {
                fetches++;
                return Task.FromResult(chunk.Checksum == c1.Checksum ? Fill(100, 0xAA) : Fill(50, 0xBB));
            }, CancellationToken.None);

        Assert.True(res.Ok);
        Assert.Equal(2, fetches);
        Assert.Equal(Fill(100, 0xAA).Concat(Fill(50, 0xBB)).ToArray(),
            File.ReadAllBytes(Path.Combine(_out, "a.bin")));
        Assert.True(Directory.Exists(Path.Combine(_out, ".DepotDownloader")));
        Assert.Single(created);
        Assert.Equal(1d, fractions[^1]);
        Assert.Contains(DepotPhase.Validating, phases);
        Assert.Contains(DepotPhase.Downloading, phases);
    }

    [Fact]
    public async Task Assemble_OldManifestMatch_SkipsFetch()
    {
        var c1 = Chunk(1, Fill(64, 0x11), 0);
        var file = FileEntry("keep.bin", 64, c1);
        var manifest = Manifest(file);

        // The file exists at the right size; the OLD manifest (same gid cache) proves this exact
        // content was laid down before → zero fetches, file untouched.
        string target = Path.Combine(_out, "keep.bin");
        Directory.CreateDirectory(_out);
        File.WriteAllBytes(target, Fill(64, 0x99)); // content irrelevant on the trust path

        string oldPath = Path.Combine(_root, "old.manifest");
        Manifest(file).SaveToFile(oldPath);

        int fetches = 0;
        var res = await _dl.AssembleDepotAsync(manifest, oldPath, _out, validate: false,
            null, null, null,
            (_, _) => { fetches++; return Task.FromResult(Array.Empty<byte>()); },
            CancellationToken.None);

        Assert.True(res.Ok);
        Assert.Equal(0, fetches);
        Assert.Equal(Fill(64, 0x99), File.ReadAllBytes(target)); // never rewritten
    }

    [Fact]
    public async Task Assemble_Validate_RefetchesOnlyCorruptChunks()
    {
        var good = Chunk(1, Fill(32, 0xAA), 0);
        var bad = Chunk(2, Fill(32, 0xBB), 32);
        var manifest = Manifest(FileEntry("f.bin", 64, good, bad));

        // Both chunks' bytes on disk, but chunk 2's region is corrupted → adler fails → refetch.
        string target = Path.Combine(_out, "f.bin");
        Directory.CreateDirectory(_out);
        File.WriteAllBytes(target, Fill(32, 0xAA).Concat(Fill(32, 0x00)).ToArray());

        var fetched = new List<DepotManifest.ChunkData>();
        var res = await _dl.AssembleDepotAsync(manifest, null, _out, validate: true,
            null, null, null,
            (chunk, _) =>
            {
                fetched.Add(chunk);
                return Task.FromResult(chunk.Checksum == good.Checksum ? Fill(32, 0xAA) : Fill(32, 0xBB));
            }, CancellationToken.None);

        Assert.True(res.Ok);
        Assert.Single(fetched);
        Assert.Equal(bad.Checksum, fetched[0].Checksum);
        Assert.Equal(Fill(32, 0xAA).Concat(Fill(32, 0xBB)).ToArray(), File.ReadAllBytes(target));
    }

    [Fact]
    public async Task Assemble_NoOldManifest_VerifyEverything_KeepsGoodChunks()
    {
        var c1 = Chunk(1, Fill(32, 0xAA), 0);
        var manifest = Manifest(FileEntry("f.bin", 32, c1));

        string target = Path.Combine(_out, "f.bin");
        Directory.CreateDirectory(_out);
        File.WriteAllBytes(target, Fill(32, 0xAA)); // already correct on disk

        int fetches = 0;
        var res = await _dl.AssembleDepotAsync(manifest, null, _out, validate: false,
            null, null, null,
            (_, _) => { fetches++; return Task.FromResult(Array.Empty<byte>()); },
            CancellationToken.None);

        Assert.True(res.Ok);
        Assert.Equal(0, fetches); // adler-verified against the manifest checksum
    }

    [Fact]
    public async Task Assemble_SkipsLinksUnsafePaths_AndMakesDirectories()
    {
        var dir = FileEntry("subdir", 0); dir.Flags = EDepotFileFlag.Directory;
        var link = FileEntry("link.bin", 4, Chunk(1, Fill(4, 1), 0));
        link.Flags = EDepotFileFlag.Symlink;
        var escape = FileEntry("../evil.txt", 4, Chunk(2, Fill(4, 2), 0));
        var abs = FileEntry("C:/abs.txt", 4, Chunk(3, Fill(4, 3), 0));
        var ok = FileEntry("ok.txt", 4, Chunk(4, Fill(4, 4), 0));

        var manifest = Manifest(dir, link, escape, abs, ok);
        var res = await _dl.AssembleDepotAsync(manifest, null, _out, false,
            null, null, null,
            (chunk, _) => Task.FromResult(Fill(4, 4)), CancellationToken.None);

        Assert.True(res.Ok);
        Assert.True(Directory.Exists(Path.Combine(_out, "subdir")));
        Assert.False(File.Exists(Path.Combine(_out, "link.bin")));
        Assert.False(File.Exists(Path.Combine(_root, "evil.txt")));   // escaped the out dir
        Assert.False(File.Exists("C:/abs.txt"));                       // rooted path rejected
        Assert.Equal(Fill(4, 4), File.ReadAllBytes(Path.Combine(_out, "ok.txt")));
    }

    [Fact]
    public async Task Assemble_ChunklessFile_CreatesEmpty_AndReports()
    {
        var empty = FileEntry("empty.txt", 0); // no chunks
        var manifest = Manifest(empty);
        var created = Progress<string>();

        var res = await _dl.AssembleDepotAsync(manifest, null, _out, false,
            null, null, created, (_, _) => Task.FromResult(Array.Empty<byte>()), CancellationToken.None);

        Assert.True(res.Ok);
        Assert.True(File.Exists(Path.Combine(_out, "empty.txt")));
        Assert.Empty(File.ReadAllBytes(Path.Combine(_out, "empty.txt")));
        Assert.Single(created);
    }

    [Fact]
    public async Task Assemble_Cancel_Propagates()
    {
        var c1 = Chunk(1, Fill(16, 0xAA), 0);
        var manifest = Manifest(FileEntry("f.bin", 16, c1));
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            _dl.AssembleDepotAsync(manifest, null, _out, false,
                null, null, null, (_, _) => Task.FromResult(Fill(16, 0xAA)), cts.Token));
    }

    // ── Keys file + checksums ────────────────────────────────────────

    [Fact]
    public void TryDepotKey_ParsesMatchingDepot_RejectsOthers()
    {
        string hex = new string('a', 64);
        string path = Path.Combine(_root, "keys.txt");
        Directory.CreateDirectory(_root);
        File.WriteAllText(path, $"1234;{hex}\n5678;{new string('b', 64)}\n");

        Assert.True(_dl.TryDepotKey(path, 1234, out var key));
        Assert.Equal(32, key.Length);
        Assert.False(_dl.TryDepotKey(path, 9999, out _));
        Assert.False(_dl.TryDepotKey(Path.Combine(_root, "nope.txt"), 1234, out _));
    }

    [Fact]
    public void Adler32_MatchesSteamSeed()
    {
        // Steam chunk checksums use seed a=b=0 (NOT zlib's a=1): zlib.adler32("Wikipedia", 0)
        // = 0x11DD0397. Seed-1 would give 0x11E60398 and fail every real chunk verify.
        Assert.Equal(0x11DD0397u, SteamKitDepotDownloader.Adler32.Hash("Wikipedia"u8));
    }

    // ── Gateway stage ────────────────────────────────────────────────

    [Fact]
    public async Task TryRunAsync_NoSession_ReturnsNull_ForFallback()
    {
        _gw.SessionFails = true;
        var sel = new DepotSelection(1, "123", null, 0);
        var res = await _dl.TryRunAsync(730, sel, "keys.txt", _out, false, null, null, null, CancellationToken.None);
        Assert.Null(res);
    }

    [Fact]
    public async Task TryRunAsync_NoManifestId_ReturnsNull()
    {
        var sel = new DepotSelection(1, null, null, 0);
        var res = await _dl.TryRunAsync(730, sel, "keys.txt", _out, false, null, null, null, CancellationToken.None);
        Assert.Null(res);
    }

    [Fact]
    public async Task TryRunAsync_EndToEnd_AssemblesDepot()
    {
        var c1 = Chunk(7, Fill(48, 0xCC), 0);
        _gw.ManifestToReturn = Manifest(FileEntry("game.bin", 48, c1));
        _gw.ManifestToReturn.DepotID = 1;

        // keys file the downloader parses for the depot AES key
        string keysFile = Path.Combine(_root, "keys.txt");
        Directory.CreateDirectory(_root);
        File.WriteAllText(keysFile, $"1;{new string('a', 64)}\n");

        var sel = new DepotSelection(1, "999", null, 0);
        var created = Progress<string>();
        var res = await _dl.TryRunAsync(730, sel, keysFile, _out, false,
            null, null, created, CancellationToken.None);

        Assert.NotNull(res);
        Assert.True(res.Ok);
        Assert.Equal(1, _gw.ManifestCalls);
        Assert.Single(_gw.FetchedChunks);
        // The fake gateway returns zeroed chunk bytes of the right length.
        Assert.Equal(Fill(48, 0), File.ReadAllBytes(Path.Combine(_out, "game.bin")));
        Assert.Single(created);
    }

    [Fact]
    public async Task TryRunAsync_ChunkFailure_ReturnsNull_AndDeletesTouchedFiles()
    {
        // Stage-2 failure must fall back to the external tool — but only after removing
        // everything the run touched, so the tool never trusts half-written content.
        // Two chunks: the good one may complete (file created+touched) before the bad one
        // fails — either way the touched file must be gone afterwards.
        var good = Chunk(7, Fill(24, 0xCC), 0);
        var bad = Chunk(8, Fill(24, 0xDD), 24);
        _gw.ManifestToReturn = Manifest(FileEntry("game.bin", 48, good, bad));
        _gw.ManifestToReturn.DepotID = 1;
        _gw.FailOnChecksum = bad.Checksum;

        string keysFile = Path.Combine(_root, "keys.txt");
        Directory.CreateDirectory(_root);
        File.WriteAllText(keysFile, $"1;{new string('a', 64)}\n");

        var sel = new DepotSelection(1, "999", null, 0);
        var res = await _dl.TryRunAsync(730, sel, keysFile, _out, false,
            null, null, null, CancellationToken.None);

        Assert.Null(res); // null → ManifestJobFactory falls back to DepotDownloaderMod
        Assert.False(File.Exists(Path.Combine(_out, "game.bin")));       // touched file deleted
        Assert.False(Directory.Exists(Path.Combine(_out, ".DepotDownloader"))); // marker gone
    }
}
