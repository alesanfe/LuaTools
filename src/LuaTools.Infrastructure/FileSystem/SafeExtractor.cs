using System.Diagnostics;
using System.Globalization;
using LuaTools.Domain;

namespace LuaTools.Infrastructure.FileSystem;

/// <summary>
/// The single safe door for archive extraction. All formats (.zip, .7z) flow through
/// <see cref="ArchiveReader"/> into one validation → write pipeline, so zip and 7z get
/// identical containment, limits and cleanup guarantees.
/// </summary>
/// <remarks>
/// Never hand a user-supplied archive to <c>ZipFile.ExtractToDirectory</c> or a raw archive
/// API — unbounded entry counts, sizes, ratios and zip-slip are exactly what a malicious
/// uploader would weaponize. Everything goes through <see cref="ExtractionPolicy"/> and
/// per-entry path resolution.
/// </remarks>
public static class SafeExtractor
{
    private static readonly HashSet<string> NestedArchiveExts =
        new(StringComparer.OrdinalIgnoreCase) { ".zip", ".7z", ".rar", ".tar", ".gz" };

    private static readonly HashSet<string> ReservedNames =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "CON", "PRN", "AUX", "NUL",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
        };

    // One in-flight staged commit per destination — parallel installs of the SAME tool must
    // serialize, different destinations proceed concurrently.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim>
        DestLocks = new(StringComparer.OrdinalIgnoreCase);

    private static readonly bool CaseInsensitiveFs = OperatingSystem.IsWindows();
    private static StringComparison PathComparison =>
        CaseInsensitiveFs ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    private static StringComparer PathComparer =>
        CaseInsensitiveFs ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    // ── Path validation ──────────────────────────────────────────────────────

    /// <summary>Outcome of validating one archive member path.</summary>
    /// <param name="FullPath">Resolved absolute path when <paramref name="ErrorCode"/> is null.</param>
    /// <param name="ErrorCode">Stable <c>extract.*</c> code on rejection.</param>
    /// <param name="Detail">Human-readable detail for logs (never shown raw in UI).</param>
    public readonly record struct EntryPathResolution(string? FullPath, string? ErrorCode, string? Detail)
    {
        public bool Ok => FullPath is not null;
        public static EntryPathResolution Success(string path) => new(path, null, null);
        public static EntryPathResolution Reject(string code, string detail) => new(null, code, detail);
    }

    /// <summary>
    /// Validate <paramref name="entryName"/> and resolve it under <paramref name="destDir"/>.
    /// Rejects traversal, absolute/drive/UNC paths, alternate streams, device names,
    /// control characters, trailing dots/spaces and over-long paths — everything Windows
    /// would reinterpret or that could escape the root.
    /// </summary>
    public static EntryPathResolution ValidateEntryPath(
        string destDir, string entryName, ExtractionPolicy? policy = null)
    {
        policy ??= ExtractionPolicy.Default;
        if (string.IsNullOrEmpty(entryName))
            return EntryPathResolution.Reject("extract.unsafe-path", "empty entry path");

        // Control characters have no legitimate place in an archive member name.
        if (entryName.FirstOrDefault(char.IsControl) is { } bad && bad != '\0')
            return EntryPathResolution.Reject("extract.bad-chars",
                $"entry path contains control character U+{(int)bad:X4}");

        string normalized = entryName.Replace('\\', '/');
        if (normalized.StartsWith('/'))
            return EntryPathResolution.Reject("extract.absolute-path", $"absolute path '{entryName}'");
        if (normalized.Contains(':', StringComparison.Ordinal))
            // Covers drive letters (C:) AND NTFS alternate data streams (file.txt:stream).
            return EntryPathResolution.Reject("extract.drive-or-ads", $"drive/ADS path '{entryName}'");

        var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
            return EntryPathResolution.Reject("extract.unsafe-path", "path has no segments");
        if (segments.Length > policy.MaxPathDepth)
            return EntryPathResolution.Reject("extract.path-too-deep",
                $"{segments.Length} segments exceed depth {policy.MaxPathDepth}");
        if (segments.Any(s => s is "." or ".."))
            return EntryPathResolution.Reject("extract.unsafe-path", $"traversal segment in '{entryName}'");

        foreach (var seg in segments)
        {
            if (seg.Length > policy.MaxFileNameLength)
                return EntryPathResolution.Reject("extract.name-too-long",
                    $"segment '{seg[..Math.Min(40, seg.Length)]}…' exceeds {policy.MaxFileNameLength} chars");
            // Windows silently strips trailing dots/spaces → "file." == "file", "CON .txt" == CON.
            if (seg.EndsWith('.') || seg.EndsWith(' '))
                return EntryPathResolution.Reject("extract.trailing-dot-space",
                    $"segment '{seg}' ends with '.' or ' ' (Windows strips them → collision)");
            // Device names are illegal even with an extension and in ANY segment (a directory
            // named CON can't be created either). Stem = up to first '.', minus trailing junk.
            string stem = seg.Split('.')[0].TrimEnd(' ', '.');
            if (ReservedNames.Contains(stem))
                return EntryPathResolution.Reject("extract.reserved-name",
                    $"'{seg}' is a Windows device name");
        }

        if (normalized.Length > policy.MaxPathLength)
            return EntryPathResolution.Reject("extract.path-too-long",
                $"{normalized.Length} chars exceed {policy.MaxPathLength}");

        try
        {
            string rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destDir));
            string full = Path.GetFullPath(Path.Combine(rootFull, normalized));
            return full.StartsWith(rootFull + Path.DirectorySeparatorChar, PathComparison)
                ? EntryPathResolution.Success(full)
                : EntryPathResolution.Reject("extract.unsafe-path", $"'{entryName}' escapes destination");
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return EntryPathResolution.Reject("extract.unsafe-path", $"unusable path '{entryName}': {ex.Message}");
        }
    }

    /// <summary>
    /// Resolve <paramref name="entryName"/> under <paramref name="destDir"/>, or null when it
    /// would escape (zip-slip), is absolute, a device name, or violates path policy.
    /// Compat wrapper over <see cref="ValidateEntryPath"/> for callers that only need
    /// path-or-null.
    /// </summary>
    public static string? ResolveEntryPath(string destDir, string entryName, ExtractionPolicy? policy = null) =>
        ValidateEntryPath(destDir, entryName, policy) is { Ok: true, FullPath: { } p } ? p : null;

    // ── Extraction ───────────────────────────────────────────────────────────

    /// <summary>
    /// Extract a .zip or .7z into <paramref name="destDir"/> under <paramref name="policy"/>.
    /// Format is verified by content, not extension. Two phases: validate the whole entry
    /// list first (paths, limits, collisions), then write with live byte accounting — a
    /// declared-size lie or a mid-stream cap breach fails before/while writing, and partial
    /// output is removed on any failure.
    /// </summary>
    public static async Task<ExtractionResult> ExtractArchiveAsync(
        string archivePath, string destDir, ExtractionPolicy? policy = null, CancellationToken ct = default)
    {
        policy ??= ExtractionPolicy.Default;
        policy.Validate();
        var sw = Stopwatch.StartNew();
        Directory.CreateDirectory(destDir);

        using var reader = ArchiveReader.Open(archivePath);
        if (reader.IsEncrypted && !policy.AllowEncryptedEntries)
            throw ExtractionException.Fail("extract.encrypted", "Archive-level encryption is not supported");

        // Archive-level ratio — the only ratio check that works for .7z (per-entry compressed
        // sizes are pack-level there and report 0).
        if (reader.TotalDeclaredUncompressed is { } declaredTotal
            && reader.ArchiveBytes > 0
            && declaredTotal / (double)reader.ArchiveBytes > policy.MaxCompressionRatio)
            throw ExtractionException.Fail("extract.expansion-ratio",
                $"Archive expands {declaredTotal / (double)reader.ArchiveBytes:F0}:1 " +
                $"(cap {policy.MaxCompressionRatio}:1)");

        // Free-space preflight when the format declares a total — fail before writing a
        // single byte rather than mid-extraction on a nearly-full volume.
        CheckFreeSpace(destDir, reader.TotalDeclaredUncompressed);

        // ── Phase A: validate everything, build the write plan. No bytes touch disk yet. ──
        var plan = BuildWritePlan(reader, destDir, policy, ct);

        // ── Phase B: write with live accounting against declared sizes and budgets. ──
        var written = new List<string>(plan.Count);
        long actualTotal = 0;
        try
        {
            foreach (var item in plan)
            {
                ct.ThrowIfCancellationRequested();
                EnsureNoReparsePoint(destDir, item.Dest);
                Directory.CreateDirectory(Path.GetDirectoryName(item.Dest)!);
                using var src = item.Entry.OpenStream();
                actualTotal += await CopyBoundedAsync(
                    src, item.Dest, item.Entry.DeclaredUncompressedSize,
                    policy.MaxSingleEntryBytes, policy.MaxTotalUncompressedBytes - actualTotal,
                    ct).ConfigureAwait(false);
                written.Add(item.Dest);
            }
        }
        catch
        {
            DeleteWritten(written);
            throw;
        }

        var rel = written
            .Select(p => Path.GetRelativePath(destDir, p).Replace('\\', '/'))
            .ToList();
        return new ExtractionResult(destDir, written.Count, actualTotal, rel,
            Format: reader.Format, EntryCount: reader.Entries.Count,
            DeclaredTotalBytes: plan.Sum(i => i.Entry.DeclaredUncompressedSize ?? 0),
            ArchiveBytes: reader.ArchiveBytes, Duration: sw.Elapsed);
    }

    /// <summary>Entry + resolved destination, produced by the validation phase.</summary>
    private sealed record WriteItem(ArchiveEntryDescriptor Entry, string Dest, string RelKey);

    private static List<WriteItem> BuildWritePlan(
        ArchiveReader reader, string destDir, ExtractionPolicy policy, CancellationToken ct)
    {
        var plan = new List<WriteItem>(reader.Entries.Count);
        var seen = new HashSet<string>(PathComparer);
        string rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destDir));
        int entryCount = 0, nested = 0;
        long declaredRunning = 0;

        foreach (var entry in reader.Entries)
        {
            ct.ThrowIfCancellationRequested();
            if (++entryCount > policy.MaxEntries)
                throw ExtractionException.Fail("extract.too-many-entries",
                    $"{entryCount} entries exceed the {policy.MaxEntries} limit");
            if (entry.IsDirectory) continue; // counted above; directories aren't materialized

            if (entry.IsEncrypted && !policy.AllowEncryptedEntries)
                throw ExtractionException.Fail("extract.encrypted", $"'{entry.Path}' is encrypted");
            if (entry.LinkTarget is not null && !policy.AllowSymbolicLinks)
                throw ExtractionException.Fail("extract.link-not-allowed",
                    $"'{entry.Path}' is a link (target: {entry.LinkTarget})");

            if (NestedArchiveExts.Contains(Path.GetExtension(entry.Path)) && ++nested > policy.MaxNestedArchives)
                throw ExtractionException.Fail("extract.nested-archive",
                    $"Nested archive count exceeds the {policy.MaxNestedArchives} limit");

            // Declared-size pre-checks — cheap rejection before any stream opens.
            if (entry.DeclaredUncompressedSize is { } ds)
            {
                if (ds > policy.MaxSingleEntryBytes)
                    throw ExtractionException.Fail("extract.entry-too-large",
                        $"'{entry.Path}' declares {ds} bytes > single-entry cap {policy.MaxSingleEntryBytes}");
                // Guarded subtraction — declaredRunning stays < cap so no overflow.
                if (ds > policy.MaxTotalUncompressedBytes - declaredRunning)
                    throw ExtractionException.Fail("extract.too-large",
                        $"Declared total would exceed the {policy.MaxTotalUncompressedBytes}-byte cap");
                declaredRunning += ds;
            }
            if (entry.DeclaredUncompressedSize is { } us && entry.DeclaredCompressedSize is { } cs
                && cs > 0 && us / (double)cs > policy.MaxCompressionRatio)
                throw ExtractionException.Fail("extract.expansion-ratio",
                    $"'{entry.Path}' declares {us / (double)cs:F0}:1 expansion");

            var resolved = ValidateEntryPath(destDir, entry.Path, policy);
            if (!resolved.Ok)
                throw ExtractionException.Fail(resolved.ErrorCode!,
                    $"'{entry.Path}': {resolved.Detail}");

            // Collision key = canonical relative path — "a//b.txt", "a/./b.txt"-style variants
            // and case variants (FILE.TXT vs file.txt on Windows) all land here.
            string relKey = Path.GetRelativePath(rootFull, resolved.FullPath!).Replace('\\', '/');
            if (!seen.Add(relKey))
                throw ExtractionException.Fail("extract.duplicate-entry",
                    $"'{entry.Path}' collides with an earlier entry at '{relKey}'");

            plan.Add(new WriteItem(entry, resolved.FullPath!, relKey));
        }
        return plan;
    }

    /// <summary>
    /// Copy <paramref name="src"/> to <paramref name="dest"/> counting ACTUAL bytes — archive
    /// metadata is a claim, the stream is the truth. Enforces, mid-write: per-entry cap,
    /// remaining total budget, and declared-size agreement (a stream yielding more than
    /// declared aborts immediately; yielding less fails at end-of-stream).
    /// </summary>
    private static async Task<long> CopyBoundedAsync(
        Stream src, string dest, long? declaredSize,
        long maxSingleEntry, long remainingTotalBudget, CancellationToken ct)
    {
        var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(81920);
        long written = 0;
        try
        {
            using var dst = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None);
            int n;
            while ((n = await src.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false)) > 0)
            {
                written += n;
                if (written > maxSingleEntry)
                    throw ExtractionException.Fail("extract.entry-too-large",
                        $"Entry exceeded the {maxSingleEntry}-byte single-entry cap while streaming");
                if (written > remainingTotalBudget)
                    throw ExtractionException.Fail("extract.too-large",
                        $"Extraction exceeded the total byte budget while streaming");
                if (declaredSize is { } ds && written > ds)
                    throw ExtractionException.Fail("extract.size-mismatch",
                        $"Entry produced {written} bytes but declared {ds} — archive metadata is false");
                await dst.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
            }
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(buffer); }

        if (declaredSize is { } declared && written != declared)
            throw ExtractionException.Fail("extract.size-mismatch",
                $"Entry produced {written} bytes but declared {declared}");
        return written;
    }

    /// <summary>
    /// Walk the destination path's existing components and refuse to write through a
    /// reparse point (junction/symlink) — a hostile or stale link inside the target tree
    /// would otherwise redirect writes outside it. Best-effort TOCTOU mitigation: the
    /// check runs immediately before each create; a link swapped in after the check is a
    /// residual race documented in CONTEXT.md.
    /// </summary>
    private static void EnsureNoReparsePoint(string rootDir, string destPath)
    {
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootDir));
        if (!destPath.StartsWith(root + Path.DirectorySeparatorChar, PathComparison)) return;

        var rel = destPath[(root.Length + 1)..];
        var parts = rel.Split(Path.DirectorySeparatorChar);
        string current = root;
        foreach (var part in parts)
        {
            current = Path.Combine(current, part);
            if (!File.Exists(current) && !Directory.Exists(current)) return; // rest don't exist yet
            if (File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
                throw ExtractionException.Fail("extract.unsafe-path",
                    $"Destination path crosses a reparse point: '{current}'");
        }
    }

    private static void CheckFreeSpace(string destDir, long? neededBytes)
    {
        if (neededBytes is not { } needed || needed <= 0) return;
        try
        {
            string? root = Path.GetPathRoot(Path.GetFullPath(destDir));
            if (root is null) return;
            var drive = new DriveInfo(root);
            // 5% headroom on top of the declared total.
            long required = needed + needed / 20;
            if (drive.AvailableFreeSpace < required)
                throw ExtractionException.Fail("extract.insufficient-space",
                    $"Need ~{required / (1024 * 1024)} MB free, only {drive.AvailableFreeSpace / (1024 * 1024)} MB available");
        }
        catch (ExtractionException) { throw; }
        catch { /* DriveInfo can fail on odd volumes — extraction limits still apply */ }
    }

    private static void DeleteWritten(List<string> written)
    {
        foreach (string f in written)
        {
            try { if (File.Exists(f)) File.Delete(f); } catch { /* best effort */ }
        }
    }

    // ── Staged extract + atomic-ish commit ───────────────────────────────────

    /// <summary>
    /// SUP-003 "extract then promote" for any supported archive: extract into a fresh
    /// sibling staging directory (all safety checks apply), then COMMIT by moving files —
    /// existing destination files are first moved to a sibling backup dir, promoted files
    /// land via same-volume rename, and any failure rolls the destination back to its
    /// pre-commit state. A failed extraction or commit never leaves a half-installed tree.
    /// </summary>
    public static Task<ExtractionResult> ExtractArchiveStagedAsync(
        string archivePath, string destDir, ExtractionPolicy? policy = null, CancellationToken ct = default)
        => ExtractStagedAsync(archivePath, destDir, policy, ct, ExtractArchiveAsync);

    /// <summary>Compat wrapper — same staged pipeline; the .zip name is cosmetic since
    /// format is verified by content anyway.</summary>
    public static Task<ExtractionResult> ExtractZipStagedAsync(
        string zipPath, string destDir, ExtractionPolicy? policy = null, CancellationToken ct = default)
        => ExtractStagedAsync(zipPath, destDir, policy, ct, ExtractArchiveAsync);

    /// <summary>Compat wrapper — in-place extraction; prefer the staged variant for installs.</summary>
    public static Task<ExtractionResult> ExtractZipAsync(
        string zipPath, string destDir, ExtractionPolicy? policy = null, CancellationToken ct = default)
        => ExtractArchiveAsync(zipPath, destDir, policy, ct);

    private static async Task<ExtractionResult> ExtractStagedAsync(
        string archivePath, string destDir, ExtractionPolicy? policy, CancellationToken ct,
        Func<string, string, ExtractionPolicy?, CancellationToken, Task<ExtractionResult>> extract)
    {
        policy ??= ExtractionPolicy.Default;
        policy.Validate();

        string destFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destDir));
        string staging = destFull + ".staging-" + Guid.NewGuid().ToString("N")[..8];
        string backup = destFull + ".backup-" + Guid.NewGuid().ToString("N")[..8];

        // Serialize commits to the same destination; independent destinations run parallel.
        var gate = DestLocks.GetOrAdd(destFull, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            SweepOrphanedStaging(Path.GetDirectoryName(destFull)!);

            // Ownership marker for the orphan sweeper: pid + start ticks. Written before
            // extraction so a crash at any point leaves an identifiable staging dir.
            Directory.CreateDirectory(staging);
            await File.WriteAllTextAsync(Path.Combine(staging, ".luatools-op"),
                $"{Environment.ProcessId}|{DateTime.UtcNow.Ticks}", ct).ConfigureAwait(false);

            var result = await extract(archivePath, staging, policy, ct).ConfigureAwait(false);
            CommitStaged(staging, destFull, backup, result.RelativePaths, ct);
            return result with { Directory = destFull };
        }
        finally
        {
            gate.Release();
            TryDeleteTree(staging);
            // A leftover backup dir means a crashed/interrupted commit — it holds the only
            // copy of overwritten files, so it is NEVER auto-deleted. It stays for manual
            // recovery and is documented in CONTEXT.md §staging.
        }
    }

    /// <summary>
    /// Promote staged files into the destination: existing files move to the backup dir
    /// first, then each staged file moves into place (same-volume rename = atomic per
    /// file). Any failure triggers a best-effort rollback restoring every backup and
    /// removing every promoted file, so the destination ends up exactly as before.
    /// </summary>
    private static void CommitStaged(
        string staging, string destDir, string backup, IReadOnlyList<string> relPaths, CancellationToken ct)
    {
        // (dest path, backup path or null when the file didn't exist before)
        var promoted = new List<(string Dest, string? Backup)>(relPaths.Count);
        var createdDirs = new List<string>();
        try
        {
            Directory.CreateDirectory(destDir);
            foreach (string rel in relPaths)
            {
                ct.ThrowIfCancellationRequested();
                string src = Path.Combine(staging, rel.Replace('/', Path.DirectorySeparatorChar));
                string dst = Path.Combine(destDir, rel.Replace('/', Path.DirectorySeparatorChar));

                EnsureNoReparsePoint(destDir, dst);

                string? dir = Path.GetDirectoryName(dst);
                if (dir is not null && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                    createdDirs.Add(dir);
                }

                string? bak = null;
                if (File.Exists(dst))
                {
                    bak = Path.Combine(backup, rel.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(bak)!);
                    File.Move(dst, bak); // same volume → atomic rename, original preserved
                }
                promoted.Add((dst, bak));

                File.Move(src, dst); // same volume → atomic rename; dst is now free
            }

            // Success — the backup tree is pure redundancy now.
            TryDeleteTree(backup);
        }
        catch (Exception ex)
        {
            RollbackCommit(promoted, createdDirs, backup);
            throw ExtractionException.Fail("extract.commit-failed",
                $"Promoting extracted files failed: {ex.Message}", ex);
        }
    }

    /// <summary>Undo a partial commit: remove promoted files, restore backups, drop empty dirs.</summary>
    private static void RollbackCommit(
        List<(string Dest, string? Backup)> promoted, List<string> createdDirs, string backup)
    {
        bool rollbackOk = true;
        for (int i = promoted.Count - 1; i >= 0; i--)
        {
            var (dest, bak) = promoted[i];
            try
            {
                if (bak is not null)
                {
                    if (File.Exists(dest)) File.Delete(dest);
                    File.Move(bak, dest); // restore the pre-commit file
                }
                else if (File.Exists(dest))
                {
                    File.Delete(dest); // file didn't exist before → remove the promoted copy
                }
            }
            catch { rollbackOk = false; }
        }
        foreach (string dir in createdDirs.OrderByDescending(d => d.Length))
        {
            try { if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir); }
            catch { /* best effort */ }
        }
        TryDeleteTree(backup);
        if (!rollbackOk)
            throw ExtractionException.Fail("extract.rollback-failed",
                "Commit failed AND rollback could not fully restore the previous install");
    }

    /// <summary>
    /// Remove orphaned <c>*.staging-*</c> dirs left by a killed process. A staging dir is
    /// marked with a <c>.luatools-op</c> file (pid + timestamp); dirs without a marker are
    /// only removed when older than a day (can't prove they're ours). Backup dirs are never
    /// touched — they may hold the only copy of overwritten files.
    /// </summary>
    private static void SweepOrphanedStaging(string parentDir)
    {
        try
        {
            if (!Directory.Exists(parentDir)) return;
            foreach (string dir in Directory.EnumerateDirectories(parentDir, "*.staging-*"))
            {
                try
                {
                    string marker = Path.Combine(dir, ".luatools-op");
                    if (File.Exists(marker))
                    {
                        var parts = File.ReadAllText(marker).Split('|');
                        if (parts.Length == 2
                            && int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int pid)
                            && IsProcessAlive(pid))
                            continue; // another live operation owns it
                        Directory.Delete(dir, recursive: true);
                    }
                    else if (Directory.GetCreationTimeUtc(dir) < DateTime.UtcNow.AddDays(-1))
                    {
                        Directory.Delete(dir, recursive: true); // unmarked + old = orphan
                    }
                }
                catch { /* per-dir best effort */ }
            }
        }
        catch { /* sweep is hygiene, never fail an install over it */ }
    }

    private static bool IsProcessAlive(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return !p.HasExited; }
        catch { return false; }
    }

    private static void TryDeleteTree(string path)
    {
        // NTFS unlink is lazy and AV/indexer re-open files transiently after they are moved
        // or written, so a recursive delete issued right after a commit can fail with
        // "directory not empty" even though every handle we own is closed. A few short
        // retries absorb that window; anything still locked after ~300 ms stays behind for
        // the orphan sweeper, exactly as before — this stays best effort, just less naive.
        for (int attempt = 1; attempt <= 5; attempt++)
        {
            try
            {
                if (!Directory.Exists(path)) return;
                Directory.Delete(path, recursive: true);
                return;
            }
            catch (IOException) when (attempt < 5)
            {
                Thread.Sleep(25 * attempt);
            }
            catch (UnauthorizedAccessException) when (attempt < 5)
            {
                Thread.Sleep(25 * attempt);
            }
            catch { return; /* best effort */ }
        }
    }
}
