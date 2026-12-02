using System.IO;
using System.Security.Cryptography;
using LuaTools.Domain.AppInfo;
using LuaTools.Infrastructure.FileSystem;
using Microsoft.Extensions.Logging;

namespace LuaTools.Infrastructure.Platform;

/// <summary>
/// Transactional read-modify-write for <c>appmanifest_*.acf</c>. One call =
/// exclusive lock → parse → validate → clone + mutate → diff/preview → (dry-run stop)
/// → backup → concurrent-modification check → atomic replace → post-write re-validation.
/// Any post-backup failure restores the backup atomically: the file is always the old bytes,
/// the new bytes, or the restored old bytes — never a partial mix.
/// </summary>
/// <remarks>
/// The mutation itself is deliberately a caller-supplied <see cref="Action{SteamAppManifest}"/>:
/// this class owns <em>how</em> a change lands, callers own <em>what</em> changes. Unknown keys,
/// duplicate entries and foreign casing survive untouched because the model edits a live ordered
/// tree rather than a projected record.
/// </remarks>
public sealed class AppManifestStore(
    IAtomicFileWriter writer,
    ResourceLockService locks,
    ILogger<AppManifestStore>? log = null,
    IFileSystem? fs = null,
    IClock? clock = null)
{
    private const string BackupSuffix = ".bak";
    private static readonly TimeSpan DefaultLockTimeout = TimeSpan.FromSeconds(30);

    private readonly IFileSystem _fs = fs ?? PhysicalFileSystem.Instance;
    private readonly IClock _clock = clock ?? SystemClock.Instance;

    /// <summary>Parse a manifest file strictly. Throws <see cref="AcfFormatException"/> on
    /// truncated/unbalanced content — never returns a half-parsed model.</summary>
    public SteamAppManifest Load(string acfPath) =>
        SteamAppManifest.Parse(_fs.ReadAllText(acfPath));

    /// <summary>
    /// Apply <paramref name="mutate"/> to the manifest at <paramref name="acfPath"/>. With
    /// <see cref="AcfUpdateOptions.DryRun"/> the result carries the would-be change list and
    /// hashes without touching disk (no backup is made — nothing needs restoring).
    /// Idempotent: a mutation producing a semantically identical document returns
    /// <c>Applied=false</c> and writes nothing.
    /// </summary>
    public async Task<AcfUpdateResult> UpdateAsync(
        string acfPath, long expectedAppId, Action<SteamAppManifest> mutate,
        AcfUpdateOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(acfPath);
        ArgumentNullException.ThrowIfNull(mutate);
        options ??= new AcfUpdateOptions();
        string opId = Guid.NewGuid().ToString("N")[..8];

        var held = await locks.AcquireAsync(LockKey(acfPath), ResourceLockMode.Exclusive,
            options.LockTimeout ?? DefaultLockTimeout, cancellationToken).ConfigureAwait(false);
        await using var guard = held.ConfigureAwait(false);

        string textBefore = await _fs.ReadAllTextAsync(acfPath, cancellationToken).ConfigureAwait(false);
        var manifest = SteamAppManifest.Parse(textBefore);
        ThrowIfInvalid(manifest, expectedAppId, "pre-write");

        var beforeTree = manifest.Root.Clone();
        mutate(manifest);
        ThrowIfInvalid(manifest, expectedAppId, "post-mutation");

        string hashBefore = HashText(textBefore);
        string serialized = manifest.Serialize();
        if (manifest.Root.SemanticsEqual(beforeTree))
        {
            log?.LogDebug("[acf {Op}] no-op update on {Path}", opId, acfPath);
            return new AcfUpdateResult(false, [], null, hashBefore, hashBefore, opId);
        }

        var changes = TextVdf.Diff(beforeTree, manifest.Root);
        string hashAfter = HashText(serialized);
        if (options.DryRun)
        {
            log?.LogInformation("[acf {Op}] dry-run on {Path}: {Changes} change(s)", opId, acfPath, changes.Count);
            return new AcfUpdateResult(false, changes, null, hashBefore, hashAfter, opId);
        }

        string? backupPath = await ApplyWriteAsync(acfPath, expectedAppId, manifest, serialized,
            textBefore, options.KeepBackups, opId, cancellationToken).ConfigureAwait(false);
        log?.LogInformation("[acf {Op}] updated {Path} ({Changes} change(s), backup {Backup})",
            opId, acfPath, changes.Count, backupPath);
        return new AcfUpdateResult(true, changes, backupPath, hashBefore, hashAfter, opId);
    }

    /// <summary>Backup → TOCTOU hash check → atomic write → post-write re-parse. Every failure
    /// after the backup exists restores it; the throw then reports the original error.
    /// Returns the backup path on success.</summary>
    private async Task<string?> ApplyWriteAsync(string acfPath, long expectedAppId, SteamAppManifest intended,
        string serialized, string textBefore, int keepBackups, string opId, CancellationToken ct)
    {
        // TOCTOU guard for out-of-process writers (Steam): our lock only covers this process.
        string textNow = await _fs.ReadAllTextAsync(acfPath, ct).ConfigureAwait(false);
        if (!string.Equals(HashText(textNow), HashText(textBefore), StringComparison.Ordinal))
            throw new AcfConcurrencyException(acfPath);

        string? backupPath = CreateBackup(acfPath, keepBackups);
        try
        {
            await writer.WriteTextAsync(acfPath, serialized, ct).ConfigureAwait(false);
            var onDisk = SteamAppManifest.Parse(
                await _fs.ReadAllTextAsync(acfPath, ct).ConfigureAwait(false));
            ThrowIfInvalid(onDisk, expectedAppId, "post-write");
            if (!onDisk.Root.SemanticsEqual(intended.Root))
                throw new AcfFormatException("post-write content differs from the intended update");
        }
        catch
        {
            TryRestore(acfPath, backupPath, opId);
            throw;
        }
        return backupPath;
    }

    /// <summary>Restore a backup created by <see cref="UpdateAsync"/> on demand (user-initiated
    /// rollback). Validates the backup parses before it replaces anything.</summary>
    public async Task RollbackAsync(string acfPath, string backupPath, CancellationToken cancellationToken = default)
    {
        string backupText = await _fs.ReadAllTextAsync(backupPath, cancellationToken).ConfigureAwait(false);
        _ = SteamAppManifest.Parse(backupText); // never restore a backup we can't read ourselves
        var held = await locks.AcquireAsync(LockKey(acfPath), ResourceLockMode.Exclusive,
            DefaultLockTimeout, cancellationToken).ConfigureAwait(false);
        await using var guard = held.ConfigureAwait(false);
        await writer.WriteTextAsync(acfPath, backupText, cancellationToken).ConfigureAwait(false);
        log?.LogInformation("rolled back {Path} from {Backup}", acfPath, backupPath);
    }

    // ── Internals ────────────────────────────────────────────────────

    private static string LockKey(string acfPath) => "acf:" + Path.GetFullPath(acfPath);

    private static void ThrowIfInvalid(SteamAppManifest manifest, long expectedAppId, string phase)
    {
        var problems = manifest.Validate(expectedAppId);
        if (problems.Count > 0)
            throw new AcfFormatException($"{phase} validation failed: {string.Join("; ", problems)}");
    }

    /// <summary>Timestamped sibling backup, then prune to the newest <paramref name="keep"/>.
    /// A failed backup attempt fails the whole update — writing without a safety net is worse.</summary>
    private string? CreateBackup(string acfPath, int keep)
    {
        string backup = $"{acfPath}.{_clock.UtcNow:yyyyMMddHHmmssfff}{BackupSuffix}";
        _fs.CopyFile(acfPath, backup);
        if (keep > 0)
        {
            string dir = Path.GetDirectoryName(acfPath) ?? ".";
            string name = Path.GetFileName(acfPath);
            var old = _fs.EnumerateFiles(dir, name + ".*" + BackupSuffix)
                .OrderByDescending(Path.GetFileName, StringComparer.Ordinal)
                .Skip(keep);
            foreach (string path in old)
            {
                try { _fs.DeleteFile(path); } catch { /* best effort sweep */ }
            }
        }
        return backup;
    }

    private void TryRestore(string acfPath, string? backupPath, string opId)
    {
        if (backupPath is null || !_fs.FileExists(backupPath)) return;
        try
        {
            AtomicFileWriter.ReplaceFile(backupPath, acfPath);
            log?.LogWarning("[acf {Op}] restored {Path} from backup after a failed update", opId, acfPath);
        }
        catch (Exception ex)
        {
            log?.LogError(ex, "[acf {Op}] FAILED to restore {Path} — backup remains at {Backup}",
                opId, acfPath, backupPath);
        }
    }

    private static string HashText(string text) =>
        Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));
}
