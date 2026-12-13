using System.IO;
using LuaTools.Application.Sources;
using LuaTools.Domain;
using Microsoft.Extensions.Logging;

using System.Globalization;
namespace LuaTools.Infrastructure.Downloads;

public partial class ManifestJobFactory
{
    // ── Fix revert ──────────────────────────────────────────────────

    public const string FixRecordDir = FixRecordStore.DirName;

    /// <summary>The revert record's on-disk form. Indented because users do open these by hand.</summary>
    private static string SerializeRecord(DenuvoFixRecord record) =>
        System.Text.Json.JsonSerializer.Serialize(
            record, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });

    /// <summary>
    /// A fix id can carry `/`, `:`, and other characters that are illegal in a Windows path segment
    /// (e.g. "online-fix:5e01e852-..."). Sanitise it for use as a folder/file name while keeping the
    /// raw id in the record itself.
    /// </summary>
    public static string SafeFixKey(string fixId) => FixRecordStore.SafeFixKey(fixId);

    private Operations.OperationJournal? BeginFixJournal(string kind, long appId, string fixId,
        string gameName, IReadOnlyList<string> steps, string? recoveryOf, string action)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["app-id"] = appId.ToString(CultureInfo.InvariantCulture),
            ["fix-id"] = fixId,
            ["game-name"] = gameName,
            ["recovery-action"] = action,
        };
        if (recoveryOf is not null) options["recovery-of"] = recoveryOf;
        return _journal?.Begin(kind, SafeFixKey(fixId), steps, _clock, options);
    }

    private void MarkFixRecoveryStarted(string? recoveryOf, string action, Operations.OperationJournal? journal)
    {
        if (recoveryOf is null || journal is null || _journal is null) return;
        try { _journal.TryMarkRecoveryStarted(recoveryOf, action, journal.Id, _clock); }
        catch { /* lineage is best-effort; losing it must never make the file mutation less safe */ }
    }

    /// <summary>Resolve the revert-record path for a given fix inside a game's install folder.</summary>
    public static string GetFixRecordPath(string installDir, string fixId) =>
        FixRecordStore.GetRecordPath(installDir, fixId);

    /// <summary>
    /// Resolve a relative path against the game folder, or null when it would escape it.
    /// </summary>
    /// <remarks>
    /// Both callers take the relative part from data we do not control: zip entry names on apply, and the
    /// revert record on revert. `Path.Combine(installDir, "../../../Windows/System32/x.dll")` happily
    /// resolves outside the game — the classic zip-slip shape — and the revert path DELETES what it
    /// resolves. The record also lives in a user-writable folder, and a fix archive can plant one for a
    /// different fix key that we would not overwrite. So neither side is trusted; both go through here.
    /// Same containment check as <c>DepotDownloaderService.TryDeleteCreatedFiles</c>.
    /// </remarks>
    private static string? ResolveInside(string root, string relative)
    {
        try
        {
            string rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            string full = Path.GetFullPath(Path.Combine(rootFull, relative));
            return full.StartsWith(rootFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                ? full
                : null;
        }
        catch { return null; } // malformed path (illegal chars, too long): treat as out of bounds
    }

    /// <summary>Read a fix's revert record from disk, or null if it doesn't exist.</summary>
    public static DenuvoFixRecord? ReadFixRecord(string recordPath) =>
        FixRecordStore.TryRead(recordPath);

    /// <summary>
    /// Revert a previously applied Denuvo fix: restore .bak files for modified entries, delete added
    /// files, then clean up the backup directory and the revert record.
    /// </summary>
    /// <remarks>
    /// This method is the SOLE emitter of revert feedback — done, partial, conflict, game-not-found,
    /// no-record and the catch-all — matching the apply path. Callers must not add a toast of their own:
    /// the view model used to show one on any failure, so every partial revert (the common case, from a
    /// locked file while the game is running) fired two toasts for a single action.
    /// </remarks>
    public JobResult RevertDenuvoFix(long appId, string fixId, string gameName,
        string? recoveryOf = null, string? recoveryAction = null)
    {
        Operations.OperationJournal? journal = null;
        try
        {
            var (installDir, recordPath, record, validationError) = ResolveRevertContext(appId, fixId, gameName);
            if (validationError is not null) return validationError;

            string action = string.IsNullOrWhiteSpace(recoveryAction) ? "revert" : recoveryAction;
            journal = BeginFixJournal("revert-fix", appId, fixId, gameName,
                ["load-record", "revert-files", "cleanup-record", "update-index"], recoveryOf, action);
            MarkFixRecoveryStarted(recoveryOf, action, journal);
            journal?.StepDone("load-record");

            var (restored, deleted, errors, conflicts, conflictFile) =
                RevertDenuvoEntries(record!, installDir!);

            // Reported before plain errors because it is the only outcome the user can act on, and the
            // action is specific: revert the fix that was applied later, then come back to this one.
            if (conflicts > 0)
            {
                journal?.StepFailed("revert-files");
                string conflictErr = string.Format(CultureInfo.CurrentCulture,
                    _strings.Get(StringKey.Fixes_Revert_Conflict_Body), conflictFile, conflicts);
                journal?.Fail(conflictErr);
                toast.ShowError(_strings.Get(StringKey.Fixes_Revert_Conflict), conflictErr);
                return new JobResult(false, conflictErr);
            }

            if (errors > 0)
            {
                journal?.StepFailed("revert-files");
                // Backups and record stay put ON PURPOSE. The usual reason a revert fails is a locked
                // file because the game is running, and deleting the .bak files here would leave the user
                // half-reverted with no way to ever finish. Keeping them means the revert is simply
                // retryable once the game is closed. Same principle the apply path already follows: it
                // writes the record even on partial failure so the backups stay recoverable.
                string err = _strings.Format(StringKey.Fixes_Revert_Partial_Body, errors);
                journal?.Fail(err);
                toast.ShowError(_strings.Get(StringKey.Fixes_Revert_Partial), err);
                return new JobResult(false, err);
            }

            journal?.StepDone("revert-files");
            return FinishRevert(appId, fixId, installDir!, recordPath!, restored, deleted, journal);
        }
        catch (Exception ex)
        {
            journal?.Fail(ex.Message);
            // "Couldn't revert", not "Couldn't apply" — this is the revert path, and the old title said
            // the opposite of what had just happened.
            toast.ShowError(_strings.Get(StringKey.Fixes_Revert_Failed), ex.Message, ex.ToString());
            return new JobResult(false, ex.Message);
        }
    }

    // ── Helpers ──────────────────────────────────────────────────────

    private (string? InstallDir, string? RecordPath, DenuvoFixRecord? Record, JobResult? Error)
        ResolveRevertContext(long appId, string fixId, string gameName)
    {
        string? installDir = library.GetInstallDir(appId);
        if (installDir is null)
        {
            string err = _strings.Format(StringKey.Fixes_Toast_GameNotFound_Body, gameName);
            toast.ShowError(_strings.Get(StringKey.Fixes_Toast_GameNotFound), err);
            return (null, null, null, new JobResult(false, err));
        }

        string recordPath = GetFixRecordPath(installDir, fixId);
        var record = ReadFixRecord(recordPath);
        if (record is null)
        {
            string err = _strings.Get(StringKey.Fixes_Revert_NoRecord);
            toast.ShowError(_strings.Get(StringKey.Fixes_Revert_Failed), err);
            return (null, null, null, new JobResult(false, err));
        }
        return (installDir, recordPath, record, null);
    }

    private enum RevertOutcome { Restored, Deleted, Conflict, Error, Skipped }

    // Fully reverted, so the backups have served their purpose and the record is what makes the
    // Revert button appear — both go, and the fix reads as un-applied again.
    private JobResult FinishRevert(long appId, string fixId, string installDir, string recordPath,
        int restored, int deleted, Operations.OperationJournal? journal = null)
    {
        string backupDir = Path.Combine(installDir, FixRecordDir, SafeFixKey(fixId));
        try { if (_fs.DirectoryExists(backupDir)) _fs.DeleteDirectory(backupDir, recursive: true); }
        catch (Exception ex) { PluginLog.Log($"Fix revert: backup dir '{backupDir}' not removed: {ex.Message}"); }
        try { if (_fs.FileExists(recordPath)) _fs.DeleteFile(recordPath); }
        catch (Exception ex)
        {
            // Leftover record keeps the Revert button visible for a fix that IS reverted —
            // confusing state, so it needs a trace.
            PluginLog.Log($"Fix revert: record '{recordPath}' not removed: {ex.Message}");
        }
        journal?.StepDone("cleanup-record"); // best-effort cleanup is deliberately non-blocking

        // Drop it from the index last, so the index is never emptier than the truth. If this fails the
        // stale entry is pruned on the next read anyway, since its record file is now gone.
        fixIndex.Remove(appId, fixId);
        journal?.StepDone("update-index");
        journal?.Complete();

        string message = _strings.Format(StringKey.Fixes_Revert_Done_Body, restored, deleted);
        toast.Show(_strings.Get(StringKey.Fixes_Revert_Done), message);
        return new JobResult(true, message, installDir);
    }

    private (int Restored, int Deleted, int Errors, int Conflicts, string? ConflictFile)
        RevertDenuvoEntries(DenuvoFixRecord record, string installDir)
    {
        int restored = 0, deleted = 0, errors = 0, conflicts = 0;
        string? conflictFile = null;
        foreach (var entry in record.Files)
        {
            switch (RevertDenuvoEntry(entry, installDir))
            {
                case RevertOutcome.Restored: restored++; break;
                case RevertOutcome.Deleted: deleted++; break;
                case RevertOutcome.Error: errors++; break;
                case RevertOutcome.Conflict:
                    conflicts++;
                    conflictFile ??= entry.RelativePath;
                    break;
                case RevertOutcome.Skipped: break;
            }
        }
        return (restored, deleted, errors, conflicts, conflictFile);
    }

    private RevertOutcome RevertDenuvoEntry(DenuvoFixRecordEntry entry, string installDir)
    {
        // The record sits in a user-writable folder and a fix archive can plant one, so its
        // paths get the same containment check the extract does. This branch DELETES.
        if (ResolveInside(installDir, entry.RelativePath) is not { } dest)
            return RevertOutcome.Error;

        try
        {
            if (string.Equals(entry.Action, "modified") && entry.BackupPath is { } bakRel)
            {
                if (ResolveInside(Path.Combine(installDir, FixRecordDir), bakRel) is not { } bakAbs)
                    return RevertOutcome.Error;
                if (!_fs.FileExists(bakAbs))
                {
                    // The record says this file was modified, so a backup MUST exist. Missing
                    // means it was never written or something removed it, and the original is
                    // gone for good — the one case where the fixed file silently stays in place.
                    // Counting it as an error is the only honest outcome: reporting success here
                    // would tell the user their game is clean when it is still patched.
                    return RevertOutcome.Error;
                }

                // Only put the original back if the file on disk is still the one THIS fix wrote.
                // Two hashes count as ours: HashAfter (untouched since we applied) and HashBefore
                // (an earlier attempt already restored it, so a retry must not treat it as
                // foreign). Anything else means something replaced the file after us — most
                // likely a second fix layered on top, whose own backup holds our version — and
                // restoring would throw that away. Both hashes null is an old record, and
                // FileHash.Matches reads null as "nothing to check", so those revert as before.
                if (_fs.FileExists(dest)
                    && !FileHash.Matches(dest, entry.HashAfter)
                    && !FileHash.Matches(dest, entry.HashBefore))
                    return RevertOutcome.Conflict;

                // The .bak is NOT deleted here, deliberately. Backups are removed as a group once
                // the whole revert succeeds (see below). Deleting per-file would make a retry
                // after a partial failure impossible to tell apart from a lost backup: every
                // already-restored entry would come back as a missing .bak and fail forever.
                // Leaving them means a retry just re-copies, which is idempotent.
                _fs.CopyFile(bakAbs, dest, overwrite: true);
                return RevertOutcome.Restored;
            }

            if (string.Equals(entry.Action, "added") && _fs.FileExists(dest))
            {
                // This fix created the file, so deleting it is normally right — but not if
                // someone has since replaced it. Then the file is theirs, not ours.
                if (!FileHash.Matches(dest, entry.HashAfter))
                    return RevertOutcome.Conflict;
                _fs.DeleteFile(dest);
                return RevertOutcome.Deleted;
            }

            return RevertOutcome.Skipped;
        }
        catch { return RevertOutcome.Error; }
    }

    /// <summary>
    /// True if the file begins with the ZIP local-file-header magic (PK\x03\x04). A bare .lua (or any
    /// non-zip a source returned under a .zip name) returns false, so it installs as a loose lua.
    /// </summary>
    public static bool IsZip(string path)
    {
        try
        {
            using var stream = StaticFs.OpenRead(path);
            Span<byte> sig = stackalloc byte[4];
            return stream.Read(sig) == 4 && sig[0] == 0x50 && sig[1] == 0x4B && sig[2] == 0x03 && sig[3] == 0x04;
        }
        catch { return false; }
    }

    /// <summary>
    /// True if the file starts with Steam's depot-manifest magic (0x71F617D0, little-endian on disk).
    /// A cheap guard against storing something that merely arrived under a .manifest name.
    /// </summary>
    public static bool IsSteamManifest(string path)
    {
        try
        {
            using var stream = StaticFs.OpenRead(path);
            Span<byte> sig = stackalloc byte[4];
            return stream.Read(sig) == 4 &&
                   sig[0] == 0xD0 && sig[1] == 0x17 && sig[2] == 0xF6 && sig[3] == 0x71;
        }
        catch { return false; }
    }

    /// <summary>Best-effort delete of a staged download once it has been consumed.</summary>
    public static void DeleteStaged(string path)
    {
        try { if (StaticFs.FileExists(path)) StaticFs.DeleteFile(path); } catch { /* best effort */ }
    }
}
