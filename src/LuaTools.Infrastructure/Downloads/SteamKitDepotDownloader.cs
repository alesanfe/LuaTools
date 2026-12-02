using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.ExceptionServices;
using LuaTools.Application.Abstractions;
using LuaTools.Domain.Depots;
using LuaTools.Infrastructure.FileSystem;
using Microsoft.Extensions.Logging;
using SteamKit2;
using SteamKit2.CDN;

namespace LuaTools.Infrastructure.Downloads;

/// <summary>
/// Native depot downloader: pulls depot content straight from Steam's CDN over the shared
/// <see cref="Network.SteamKitSession"/> CM connection — no DepotDownloaderMod process, no 37 MB
/// tool fetch, no per-depot anonymous logins to collide with each other.
/// </summary>
/// <remarks>
/// <para><b>Contract.</b> <see cref="TryRunAsync"/> returns null when the engine can't even start
/// (no CM session, no CDN servers, manifest unobtainable) — the caller then falls back to the
/// external tool, which is the pre-existing path. Once file assembly begins, the result is final:
/// chunk failures are real errors, not fallback triggers, because the CDN would fail the external
/// tool the same way.</para>
///
/// <para><b>Resume.</b> Mirrors DepotDownloaderMod's -validate semantics: the cached
/// <c>{depot}_{gid}.manifest</c> is the SAME manifest being downloaded, so an existing file whose
/// size matches and whose manifest entry hash-matches is trusted unless <c>validate</c> (or an
/// unloadable old manifest) forces an Adler-32 re-check per chunk — mismatched chunks are the only
/// ones fetched, which is what makes a killed multi-GB download resume near-instantly.</para>
///
/// <para><b>Integrity.</b> Every chunk is AES-CBC decrypted and Zstd/LZMA/PKzip-decompressed by
/// SteamKit's <see cref="DepotChunk.Process"/>, which throws on Adler-32 checksum mismatch — a
/// corrupt CDN response can never land silently.</para>
/// </remarks>
internal sealed class SteamKitDepotDownloader(
    ISteamKitGateway gateway,
    IFileSystem? fs = null,
    ILogger<SteamKitDepotDownloader>? log = null)
{
    private readonly IFileSystem _fs = fs ?? PhysicalFileSystem.Instance;

    /// <summary>Chunks in flight at once. SteamKit decompresses in managed code, so this trades
    /// bandwidth for CPU — 16 keeps a fast link busy without starving the process.</summary>
    private const int ChunkParallelism = 16;

    /// <summary>CDN servers tried per manifest/chunk before giving up on that item.</summary>
    private const int ServerAttempts = 4;

    /// <summary>Manifest candidates are tried a little wider — it's one small request.</summary>
    private const int ManifestAttempts = 6;

    /// <summary>Marker dir DepotDownloaderMod creates; <see cref="DepotDownloaderService.HasDownloadedContent"/>
    /// keys off it to offer "delete downloaded folder", so the native engine must produce it too.</summary>
    private const string MarkerDir = ".DepotDownloader";

    // ── Public entry ─────────────────────────────────────────────────

    /// <summary>Download one depot natively. Null = native path can't deliver (caller falls back
    /// to the external tool) — covers stage-1 setup failures AND stage-2 assembly failures, in
    /// which case every file the run touched is deleted first so the tool resumes into a clean
    /// dir. Only a completed assembly returns a result.</summary>
    public async Task<DepotRunResult?> TryRunAsync(
        long appId, DepotSelection sel, string keysFile, string outDir, bool validate,
        IProgress<double>? depotFraction, IProgress<DepotPhase>? phase,
        IProgress<string>? createdFile, CancellationToken ct)
    {
        if (sel.ManifestId is null || !ulong.TryParse(sel.ManifestId, NumberStyles.Integer,
                CultureInfo.InvariantCulture, out ulong manifestId))
            return null; // pre-flight guarantees a gid; without one the external path reports it properly

        uint depotId = checked((uint)sel.DepotId);
        uint ownerAppId = checked((uint)(sel.FromAppId ?? appId));

        // ── Stage 1: session + manifest. EVERY failure here means "native can't start" → null.
        DepotManifest manifest;
        byte[] depotKey;
        IReadOnlyList<Server> servers;
        try
        {
            await gateway.EnsureSessionAsync(ct).ConfigureAwait(false);
            servers = FilterServers(await gateway.GetCdnServersAsync(ct).ConfigureAwait(false), ownerAppId);
            if (servers.Count == 0) return null;
            if (!TryDepotKey(keysFile, sel.DepotId, out depotKey)) return null; // external reports "no key" canonically

            ulong requestCode = await gateway.GetManifestRequestCodeAsync(depotId, ownerAppId, manifestId, ct)
                .ConfigureAwait(false);

            phase?.Report(DepotPhase.Manifest);
            manifest = await DownloadManifestWithFailoverAsync(
                depotId, manifestId, requestCode, ownerAppId, depotKey, servers, ct).ConfigureAwait(false);

            if (manifest.FilenamesEncrypted) manifest.DecryptFilenames(depotKey);
        }
        // Only OUR token means user-cancel — SteamKit's internal CDN timeouts throw
        // OperationCanceledException on their own CTS and must fall through to failover.
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            log?.LogDebug(ex, "Native depot engine unavailable for depot {Depot}: {Message}", sel.DepotId, ex.Message);
            return null;
        }

        // ── Stage 2: file assembly. A failure here also falls back — after deleting every file
        // the run touched, so the external tool never trusts half-written content.
        var chunkTokens = new TokenCache(gateway, ownerAppId, depotId);
        var touched = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
        try
        {
            return await AssembleDepotAsync(
                manifest, sel.ManifestPath, outDir, validate, depotFraction, phase, createdFile,
                (chunk, token) => FetchChunkWithFailoverAsync(
                    chunk, depotId, depotKey, servers, chunkTokens, token),
                ct, touched).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            log?.LogDebug(ex, "Native depot assembly failed for depot {Depot}: {Message} — falling back to external tool",
                sel.DepotId, ex.Message);
            DepotDownloaderService.TryDeleteCreatedFiles(outDir, touched.Keys);
            return null;
        }
    }

    // ── Manifest + chunk fetch with server failover ──────────────────

    private async Task<DepotManifest> DownloadManifestWithFailoverAsync(
        uint depotId, ulong manifestId, ulong requestCode, uint ownerAppId,
        byte[] depotKey, IReadOnlyList<Server> servers, CancellationToken ct)
    {
        var tokens = new TokenCache(gateway, ownerAppId, depotId);
        int attempts = Math.Min(ManifestAttempts, servers.Count);
        Exception? last = null;
        for (int i = 0; i < attempts; i++)
        {
            var server = servers[i % servers.Count];
            try
            {
                string? token = await tokens.ForAsync(server.Host!, ct).ConfigureAwait(false);
                return await gateway.DownloadManifestAsync(
                    depotId, manifestId, requestCode, server, depotKey, token, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { last = ex; tokens.Evict(server.Host!); }
        }
        throw last ?? new IOException("no CDN server answered the manifest request");
    }

    private async Task<byte[]> FetchChunkWithFailoverAsync(
        DepotManifest.ChunkData chunk, uint depotId, byte[] depotKey,
        IReadOnlyList<Server> servers, TokenCache tokens, CancellationToken ct)
    {
        int attempts = Math.Min(ServerAttempts, servers.Count);
        int start = chunk.ChunkID is { Length: > 0 } id ? id[0] : 0;
        Exception? last = null;
        for (int i = 0; i < attempts; i++)
        {
            var server = servers[(start + i) % servers.Count];
            try
            {
                string? token = await tokens.ForAsync(server.Host!, ct).ConfigureAwait(false);
                return await gateway.DownloadChunkAsync(depotId, chunk, server, depotKey, token, ct)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { last = ex; tokens.Evict(server.Host!); }
        }
        throw last ?? new IOException("no CDN server answered the chunk request");
    }

    /// <summary>Per-(depot,host) CDN auth token cache shared by one depot run's manifest and
    /// chunk fetches. A failed fetch evicts the entry so the next attempt re-mints the token.</summary>
    private sealed class TokenCache(ISteamKitGateway gateway, uint appId, uint depotId)
    {
        private readonly ConcurrentDictionary<string, string?> _tokens = new(StringComparer.OrdinalIgnoreCase);

        public async Task<string?> ForAsync(string host, CancellationToken ct)
        {
            if (_tokens.TryGetValue(host, out var cached)) return cached;
            string? value = await gateway.GetCdnAuthTokenAsync(appId, depotId, host, ct).ConfigureAwait(false);
            _tokens[host] = value;
            return value;
        }

        public void Evict(string host) => _tokens.TryRemove(host, out _);
    }

    /// <summary>CDN candidates for this app: drop proxy-only/lancache endpoints (they transform
    /// request paths and need the proxyServer slot this engine doesn't use), China-only nodes,
    /// and servers whose allow-list excludes the app; keep the least-loaded first.</summary>
    internal static IReadOnlyList<Server> FilterServers(IReadOnlyList<Server> servers, uint appId)
    {
        return [.. servers
            .Where(s => s.Host is not null && !s.UseAsProxy && !s.SteamChinaOnly
                && (s.AllowedAppIds.Length == 0 || s.AllowedAppIds.Contains(appId)))
            .OrderBy(s => s.WeightedLoad != 0 ? s.WeightedLoad : s.Load)
            .Take(16)];
    }

    // ── File assembly ────────────────────────────────────────────────

    private sealed class FilePlan
    {
        public required string AbsPath;
        public required DepotManifest.FileData File;
        public required List<DepotManifest.ChunkData> Needed;
        public required bool IsNew;
        public required IProgress<string>? CreatedSink;
        public int Remaining;
        public readonly object Gate = new();
        public FileStream? Stream;
    }

    /// <summary>
    /// The file-work core, isolated from SteamKit acquisition so tests drive it with a fake chunk
    /// fetcher and real temp dirs. <paramref name="fetchChunk"/> returns uncompressed chunk bytes
    /// (already decrypted+decompressed by the gateway).
    /// </summary>
    internal async Task<DepotRunResult> AssembleDepotAsync(
        DepotManifest manifest, string? oldManifestPath, string outDir, bool validate,
        IProgress<double>? depotFraction, IProgress<DepotPhase>? phase, IProgress<string>? createdFile,
        Func<DepotManifest.ChunkData, CancellationToken, Task<byte[]>> fetchChunk,
        CancellationToken ct, ConcurrentDictionary<string, byte>? touchedPaths = null)
    {
        touchedPaths ??= new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
        _fs.CreateDirectory(outDir);
        _fs.CreateDirectory(Path.Combine(outDir, MarkerDir));

        DepotManifest? old = TryLoadOldManifest(oldManifestPath);
        phase?.Report(DepotPhase.Validating);

        string outFull = Path.GetFullPath(outDir)
            .TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

        var (plans, links, paths, untouched, emptied) =
            BuildPlans(manifest, outFull, old, validate, createdFile, ct, touchedPaths);

        // Flatten to (plan, chunk) work items; Remaining counts down to stream disposal.
        var work = new List<(FilePlan Plan, DepotManifest.ChunkData Chunk)>();
        foreach (var p in plans)
        {
            p.Remaining = p.Needed.Count;
            foreach (var c in p.Needed) work.Add((p, c));
        }

        long totalNeeded = plans.Sum(p => p.Needed.Sum(c => (long)c.UncompressedLength));
        phase?.Report(DepotPhase.Downloading);
        if (totalNeeded > 0)
            await DownloadChunksAsync(work, plans, totalNeeded, depotFraction, fetchChunk, ct, touchedPaths)
                .ConfigureAwait(false);

        depotFraction?.Report(1d);
        LogSkips(links, paths, untouched, emptied);
        return new DepotRunResult(true, null);
    }

    /// <summary>Classify every manifest entry into skip/create/verify/download buckets. Returns the
    /// plans that still need chunks plus counters for the debug summary.</summary>
    private (List<FilePlan> Plans, int Links, int Paths, int Untouched, int Emptied) BuildPlans(
        DepotManifest manifest, string outFull, DepotManifest? old, bool validate,
        IProgress<string>? createdFile, CancellationToken ct,
        ConcurrentDictionary<string, byte> touchedPaths)
    {
        var plans = new List<FilePlan>();
        int links = 0, paths = 0, untouched = 0, emptied = 0;

        foreach (var file in manifest.Files ?? [])
        {
            ct.ThrowIfCancellationRequested();
            var flags = file.Flags;

            if (flags.HasFlag(EDepotFileFlag.Directory))
            {
                if (SafeChild(outFull, file.FileName) is { } dir) _fs.CreateDirectory(dir);
                continue;
            }
            // Symlinks/hardlinks need privileges Windows doesn't grant reliably; count for the log.
            if (flags.HasFlag(EDepotFileFlag.Symlink) || !string.IsNullOrEmpty(file.LinkTarget))
            { links++; continue; }

            if (SafeChild(outFull, file.FileName) is not { } abs) { paths++; continue; }

            if (file.Chunks.Count == 0)
            {
                // Chunkless entry: the file should exist empty (or at its declared size).
                EnsureEmptyFile(abs, file.TotalSize, createdFile, ref emptied, touchedPaths);
                continue;
            }

            var needed = NeededChunks(file, abs, old, validate, out bool isNew);
            if (needed.Count == 0) { untouched++; continue; }

            plans.Add(new FilePlan
            {
                AbsPath = abs,
                File = file,
                Needed = needed,
                IsNew = isNew,
                CreatedSink = createdFile,
            });
        }
        return (plans, links, paths, untouched, emptied);
    }

    /// <summary>Parallel chunk pipeline: fetch → size-check → positioned write → progress.
    /// The first failure cancels the linked CTS so in-flight fetches abort promptly.</summary>
    private async Task DownloadChunksAsync(
        List<(FilePlan Plan, DepotManifest.ChunkData Chunk)> work, List<FilePlan> plans,
        long totalNeeded, IProgress<double>? depotFraction,
        Func<DepotManifest.ChunkData, CancellationToken, Task<byte[]>> fetchChunk,
        CancellationToken ct, ConcurrentDictionary<string, byte> touchedPaths)
    {
        long doneBytes = 0;
        var firstError = new Exception?[1]; // array element: ref-able inside the lambda
        using var failCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var options = new ParallelOptions
        {
            MaxDegreeOfParallelism = ChunkParallelism,
            CancellationToken = failCts.Token,
        };

        try
        {
            await Parallel.ForEachAsync(work, options, async (item, token) =>
            {
                var (plan, chunk) = item;
                try
                {
                    byte[] data = await fetchChunk(chunk, token).ConfigureAwait(false);

                    if (data.Length != (long)chunk.UncompressedLength)
                        throw new InvalidDataException(
                            $"chunk decoded to {data.Length} bytes, expected {chunk.UncompressedLength}");

                    WriteChunk(plan, chunk, data, touchedPaths);

                    long done = Interlocked.Add(ref doneBytes, (long)chunk.UncompressedLength);
                    depotFraction?.Report(Math.Clamp((double)done / totalNeeded, 0d, 1d));

                    if (Interlocked.Decrement(ref plan.Remaining) == 0) CloseStream(plan);
                }
                catch (Exception ex)
                {
                    if (ex is not OperationCanceledException || !token.IsCancellationRequested)
                        Interlocked.CompareExchange(ref firstError[0], ex, null);
                    if (!token.IsCancellationRequested)
                        await failCts.CancelAsync().ConfigureAwait(false); // real failure: stop scheduling
                    throw;
                }
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // failCts cancel raced ahead of the real failure — surface the root cause, not "task canceled".
            if (firstError[0] is { } err) ExceptionDispatchInfo.Capture(err).Throw();
            throw;
        }
        finally
        {
            foreach (var p in plans) CloseStream(p);
        }
    }

    private void LogSkips(int links, int paths, int untouched, int emptied)
    {
        if (links + paths + emptied > 0)
            log?.LogDebug("Native depot download: {Untouched} file(s) already complete, " +
                "{Emptied} empty entr(ies) created, {Links} link(s) and {Paths} unsafe path(s) skipped",
                untouched, emptied, links, paths);
    }

    /// <summary>Chunkless manifest entry → file must exist at its declared size. Only reports
    /// <c>createdFile</c> when the file didn't exist before (cancel-cleanup contract).</summary>
    private void EnsureEmptyFile(string abs, ulong totalSize, IProgress<string>? createdFile,
        ref int emptied, ConcurrentDictionary<string, byte> touchedPaths)
    {
        emptied++;
        bool exists = _fs.FileExists(abs);
        if (exists && _fs.GetFileLength(abs) == (long)totalSize) { emptied--; return; }
        var parent = Path.GetDirectoryName(abs);
        if (!string.IsNullOrEmpty(parent)) _fs.CreateDirectory(parent);
        touchedPaths[abs] = 0;
        using var s = (FileStream)_fs.OpenFile(abs, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        if (s.Length != (long)totalSize) s.SetLength((long)totalSize);
        if (!exists) createdFile?.Report(abs);
    }

    /// <summary>Chunks of <paramref name="file"/> that still need downloading. Existing files are
    /// trusted by manifest-hash match unless <paramref name="validate"/> (or a missing/unreadable
    /// old manifest) forces a per-chunk Adler-32 re-check of what's already on disk.</summary>
    private List<DepotManifest.ChunkData> NeededChunks(
        DepotManifest.FileData file, string absPath, DepotManifest? old, bool validate, out bool isNew)
    {
        bool exists = _fs.FileExists(absPath);
        isNew = !exists;

        if (!exists || _fs.GetFileLength(absPath) != (long)file.TotalSize)
            return [.. file.Chunks]; // missing or wrong size → full (re)download

        // Same size on disk. Trust it when the old manifest proves this exact content was laid
        // down before — unless validate asks for proof, or there IS no old manifest to trust.
        bool mustVerify = validate || old is null;
        var oldFile = old?.Files?.FirstOrDefault(f =>
            string.Equals(f.FileName, file.FileName, StringComparison.Ordinal)
            && f.FileHash is { Length: > 0 } && file.FileHash is { Length: > 0 }
            && f.FileHash.AsSpan().SequenceEqual(file.FileHash)
            && f.TotalSize == file.TotalSize);

        if (!mustVerify && oldFile is not null) return [];

        // Verify each chunk region against its Adler-32 checksum; only failures are fetched.
        using var disk = (FileStream)_fs.OpenFile(absPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return file.Chunks.Where(c => !VerifyChunk(disk, c)).ToList();
    }

    /// <summary>Adler-32 of the chunk's uncompressed bytes already on disk == its manifest
    /// checksum? A short read (file truncated mid-chunk) counts as mismatch → re-download.</summary>
    private static bool VerifyChunk(FileStream fs, DepotManifest.ChunkData chunk)
    {
        if (chunk.UncompressedLength > int.MaxValue) return false;
        var data = new byte[chunk.UncompressedLength];
        fs.Seek((long)chunk.Offset, SeekOrigin.Begin);
        int read = 0;
        while (read < data.Length)
        {
            int n = fs.Read(data, read, data.Length - read);
            if (n <= 0) return false;
            read += n;
        }
        return Adler32.Hash(data) == chunk.Checksum;
    }

    /// <summary>Positioned write of one decoded chunk. RandomAccess keeps concurrent chunk writes
    /// to the same file thread-safe without a shared seek pointer.</summary>
    private void WriteChunk(FilePlan plan, DepotManifest.ChunkData chunk, byte[] data,
        ConcurrentDictionary<string, byte> touchedPaths)
    {
        FileStream stream;
        lock (plan.Gate)
        {
            stream = plan.Stream ??= OpenPlanStream(plan, touchedPaths);
        }
        RandomAccess.Write(stream.SafeFileHandle, data, (long)chunk.Offset);
    }

    /// <summary>Open (creating on first use) the file's write stream. New files are truncated,
    /// pre-sized and reported via <c>createdFile</c> (the cancel-cleanup contract); pre-existing
    /// ones open without Create so a cancel can't delete data the downloader didn't author.</summary>
    private FileStream OpenPlanStream(FilePlan plan, ConcurrentDictionary<string, byte> touchedPaths)
    {
        FileStream s;
        // Manifests routinely omit directory entries — create parents on demand.
        var parent = Path.GetDirectoryName(plan.AbsPath);
        if (!string.IsNullOrEmpty(parent)) _fs.CreateDirectory(parent);
        touchedPaths[plan.AbsPath] = 0;
        if (plan.IsNew)
        {
            s = (FileStream)_fs.OpenFile(plan.AbsPath, FileMode.Create, FileAccess.Write, FileShare.None);
            plan.CreatedSink?.Report(plan.AbsPath);
        }
        else
        {
            s = (FileStream)_fs.OpenFile(plan.AbsPath, FileMode.Open, FileAccess.Write, FileShare.None);
        }
        if (s.Length != (long)plan.File.TotalSize) s.SetLength((long)plan.File.TotalSize);
        return s;
    }

    private static void CloseStream(FilePlan plan)
    {
        lock (plan.Gate)
        {
#pragma warning disable IDISP007 // stream was created by OpenPlanStream via _fs.OpenFile — ours to dispose
            plan.Stream?.Dispose();
#pragma warning restore IDISP007
            plan.Stream = null;
        }
    }

    /// <summary>Manifest file → parsed DepotManifest, or null. The cached file is the raw CDN
    /// protobuf; when its filenames are encrypted we decrypt with the same depot key so file
    /// matching works. Any parse failure just means "no old manifest" → verify-everything path.</summary>
    private DepotManifest? TryLoadOldManifest(string? path)
    {
        if (path is null || !_fs.FileExists(path)) return null;
        try { return DepotManifest.LoadFromFile(path); }
        catch { return null; }
    }

    /// <summary>Map a manifest-relative filename into the output dir, rejecting anything that
    /// would escape it (absolute paths, .. segments). Returns the absolute path or null.</summary>
    private static string? SafeChild(string outFull, string? rel)
    {
        if (string.IsNullOrWhiteSpace(rel) || Path.IsPathRooted(rel)) return null;
        string full = Path.GetFullPath(Path.Combine(outFull, rel.Replace('/', Path.DirectorySeparatorChar)));
        return full.StartsWith(outFull, StringComparison.OrdinalIgnoreCase) ? full : null;
    }

    /// <summary>The depot's AES key from the -depotkeys file ("depotId;hexkey" lines, the format
    /// <see cref="DepotDownloaderService.WriteKeysFile"/> emits). 64 hex chars = 32 bytes.</summary>
    internal bool TryDepotKey(string keysFilePath, long depotId, out byte[] key)
    {
        key = [];
        try
        {
            foreach (string line in _fs.ReadAllLines(keysFilePath))
            {
                int sep = line.IndexOf(';');
                if (sep <= 0) continue;
                if (!long.TryParse(line[..sep].Trim(), NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out long id) || id != depotId) continue;
                string hex = line[(sep + 1)..].Trim();
                if (hex.Length != 64) return false;
                key = Convert.FromHexString(hex);
                return key.Length == 32;
            }
        }
        catch { /* missing/unreadable keys file → caller falls back */ }
        return false;
    }

    /// <summary>Adler-32 variant Steam puts on each uncompressed depot chunk — same modulus
    /// as zlib but seeded with a=b=0 (SteamKit's <c>DepotChunk.AdlerHash</c> uses
    /// <c>Adler32.Calculate(0, …)</c>; zlib's seed-1 value differs and would fail every
    /// chunk verify). Verified live against depot 440: Process() accepts these checksums.</summary>
    internal static class Adler32
    {
        public static uint Hash(ReadOnlySpan<byte> data)
        {
            uint a = 0, b = 0;
            foreach (byte x in data)
            {
                a = (a + x) % 65521;
                b = (b + a) % 65521;
            }
            return (b << 16) | a;
        }
    }
}
