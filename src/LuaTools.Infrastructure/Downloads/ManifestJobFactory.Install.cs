using System.IO;
using LuaTools.Application.Sources;
using LuaTools.Domain;
using Microsoft.Extensions.Logging;

using System.Globalization;
namespace LuaTools.Infrastructure.Downloads;

public partial class ManifestJobFactory
{
    // ── Install phases ───────────────────────────────────────────────

    /// <summary>
    /// Install a downloaded manifest/lua into Steam and turn the result into a user-facing message.
    /// </summary>
    /// <remarks>
    /// The file is always staged as "&lt;appid&gt;.zip", but some sources return a BARE .lua with no zip
    /// wrapper. Unzipping that throws "End of Central Directory record could not be found", so the
    /// bytes are sniffed rather than the extension trusted.
    /// </remarks>
    private JobResult InstallManifest(DownloadedFile file, long appId, string gameName)
    {
        try
        {
            var result = IsZip(file.FilePath)
                ? installer.InstallArchive(file.FilePath, appId)
                : installer.InstallLua(file.FilePath, appId);

            if (result.Error is not null) return new JobResult(false, result.Error);
            if (result.AnyFailed)
                return new JobResult(false,
                    _strings.Format(StringKey.Add_Status_InstallFailed, result.Failed.Count));

            string message = result.ManifestCount > 0
                ? _strings.Format(StringKey.Add_Status_AddedManifests, gameName, result.ManifestCount)
                : _strings.Format(StringKey.Add_Status_AddedFetch, gameName);

            // Where it LANDED, not where it was staged: file.FilePath is deleted by the finally below,
            // so returning it handed callers a path guaranteed not to exist.
            return new JobResult(true, message, installer.ReadInstalledLua(appId));
        }
        finally
        {
            DeleteStaged(file.FilePath); // consumed by the install
        }
    }

    /// <summary>
    /// Denuvo manifest slot: force-locked install (version-pinned so an auto-update can't break the fix).
    /// </summary>
    /// <remarks>
    /// This used to call <c>SteamService.RestartSteam()</c> unconditionally and without asking, which
    /// killed Steam and every running game on each fix install. OpenSteamTools/BetterSteamTools watch
    /// the lua directories listed in <c>opensteamtool.toml</c>'s <c>[lua] paths</c> — which includes the
    /// <c>config/stplug-in</c> we just wrote to — so the write itself applies the change live.
    /// </remarks>
    private JobResult InstallDenuvoManifest(DownloadedFile file, long appId, string gameName)
    {
        try
        {
            bool isZip = file.FileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
            var result = isZip
                ? installer.InstallArchive(file.FilePath, appId, forceLocked: true)
                : installer.InstallLuaFile(file.FilePath, appId, forceLocked: true);

            if (result.AnyFailed)
            {
                string err = result.Error ?? _strings.Get(StringKey.Fixes_Toast_InstallFailed_Body);
                toast.ShowError(_strings.Get(StringKey.Fixes_Toast_InstallFailed), err);
                return new JobResult(false, err);
            }

            string message = _strings.Format(StringKey.Fixes_Toast_FixInstalled_Body, gameName);
            toast.Show(_strings.Get(StringKey.Fixes_Toast_FixInstalled), message);
            return new JobResult(true, message, installer.ReadInstalledLua(appId)); // see InstallManifest
        }
        finally
        {
            DeleteStaged(file.FilePath);
        }
    }

    /// <summary>Denuvo fix slot: extract into the game folder. Only possible if the game is installed.
    /// Existing files are backed up as .bak inside .luatools-fix/ so the fix can be reverted.</summary>
    /// <remarks>
    /// Runs in four phases, because the revert record is the ONLY thing that makes a fix undoable and
    /// <c>FixesViewModel</c> keys the Revert button off that file existing:
    ///
    /// <list type="number">
    /// <item><b>Plan</b> — decide modified-vs-added from <c>File.Exists</c> alone. Nothing is written.</item>
    /// <item><b>Commit</b> — write a provisional record listing every planned entry. If this fails the
    /// apply stops here, untouched. Previously the record was written LAST inside an empty
    /// <c>catch {}</c>, so a locked or unwritable path silently "succeeded" and left .bak files with
    /// nothing indexing them and no Revert button that would ever appear.</item>
    /// <item><b>Apply</b> — back up, extract, and build the real entry list with hashes.</item>
    /// <item><b>Settle</b> — rewrite the record with what actually happened.</item>
    /// </list>
    ///
    /// Phase 4 is not tidiness. The provisional record describes INTENT, and an entry whose backup threw
    /// would claim a <c>.bak</c> that was never written — which the revert now (correctly) treats as a
    /// hard error, making a partial apply permanently un-revertable. It is also the only place
    /// <c>HashAfter</c> can come from, since that is unknowable until the file has been extracted.
    /// So the record starts as a promise and ends as a fact, and a crash in between still leaves
    /// something the user can revert.
    /// </remarks>
    private JobResult ApplyDenuvoFix(DownloadedFile file, long appId, string fixId, string gameName)
    {
        Operations.OperationJournal? journal = null;
        try
        {
            string? installDir = library.GetInstallDir(appId);
            if (installDir is null)
            {
                string err = _strings.Format(StringKey.Fixes_Toast_GameNotFound_Body, gameName);
                toast.ShowError(_strings.Get(StringKey.Fixes_Toast_GameNotFound), err);
                return new JobResult(false, err);
            }

            string fixKey = SafeFixKey(fixId);
            string fixDir = Path.Combine(installDir, FixRecordDir);
            string recordPath = Path.Combine(fixDir, $"{fixKey}.json");

            var record = new DenuvoFixRecord
            {
                AppId = appId,
                FixId = fixId,
                AppliedAt = _clock.UtcNow.ToString("o"),
            };

            // ── Phase 1: plan. File.Exists only; nothing on disk changes yet. ──────────────────────
            using var reader = ArchiveReader.Open(file.FilePath);
            var (plan, failed) = PlanDenuvoFixEntries(reader, installDir, fixKey);

            // ── Phase 2: commit. Nothing has been touched yet, so failing here costs nothing. ──────
            if (TryCommitFixRecord(plan, fixDir, recordPath, record) is { } commitErr)
                return new JobResult(false, commitErr);

            // DEBT-004: the journal begins once the revert record exists but BEFORE the first game
            // file is moved. A kill earlier costs nothing; a kill later is always revertable.
            journal = BeginApplyFixJournal(appId, fixId, gameName);

            var applyFailed = ApplyAndSettleDenuvoPlan(plan, fixDir, recordPath, record, journal);
            failed += applyFailed;

            // Index it even on partial failure, for the same reason the record is written: files were
            // backed up, so the fix IS applied and must be listable and revertable. The index is only a
            // hint, so a failure to update it is not a failure to apply.
            fixIndex.Add(appId, fixId, gameName, installDir, record.AppliedAt, record.Files.Count);
            journal?.StepDone("index");

            var outcome = ReportApplyOutcome(failed, gameName, installDir);
            if (outcome.Ok) journal?.Complete(); else journal?.Fail(outcome.Message ?? "apply-fix failed");
            return outcome;
        }
        catch (Exception ex)
        {
            journal?.Fail(ex.Message);
            toast.ShowError(_strings.Get(StringKey.Fixes_Toast_CouldntApply), ex.Message, ex.ToString());
            return new JobResult(false, ex.Message);
        }
        finally
        {
            DeleteStaged(file.FilePath);
        }
    }

    private Operations.OperationJournal? BeginApplyFixJournal(long appId, string fixId, string gameName)
    {
        var journal = BeginFixJournal("apply-fix", appId, fixId, gameName,
            ["plan", "commit-record", "apply-files", "settle-record", "index"],
            recoveryOf: null, action: "apply");
        journal?.StepDone("plan");
        journal?.StepDone("commit-record");
        return journal;
    }

    // Phases 3+4: apply each entry, then replace the provisional promise with the factual record.
    private int ApplyAndSettleDenuvoPlan(
        List<(string RelPath, string Dest, string? BakRel, ArchiveEntryDescriptor Entry)> plan,
        string fixDir, string recordPath, DenuvoFixRecord record, Operations.OperationJournal? journal)
    {
        var (applied, failed) = ApplyDenuvoPlan(plan, fixDir);
        if (failed == 0) journal?.StepDone("apply-files"); else journal?.StepFailed("apply-files");

        record.Files = applied;
        try { _fs.WriteAllText(recordPath, SerializeRecord(record)); }
        catch { /* the provisional record from phase 2 stands: over-broad, but still revertable */ }
        journal?.StepDone("settle-record"); // either form is a valid revert record — see phase 4 above
        return failed;
    }

    // Phase 2: write the provisional record before any file moves. Returns the error message on
    // failure (caller returns it as a JobResult), null on success.
    private string? TryCommitFixRecord(
        List<(string RelPath, string Dest, string? BakRel, ArchiveEntryDescriptor Entry)> plan,
        string fixDir, string recordPath, DenuvoFixRecord record)
    {
        foreach (var (relPath, _, bakRel, _) in plan)
            record.Files.Add(new DenuvoFixRecordEntry
            {
                RelativePath = relPath,
                Action = bakRel is null ? "added" : "modified",
                BackupPath = bakRel,
            });

        try
        {
            _fs.CreateDirectory(fixDir);
            _fs.WriteAllText(recordPath, SerializeRecord(record));
            return null;
        }
        catch (Exception ex)
        {
            toast.ShowError(_strings.Get(StringKey.Fixes_Toast_CouldntApply), ex.Message, ex.ToString());
            return ex.Message;
        }
    }

    private JobResult ReportApplyOutcome(int failed, string gameName, string installDir)
    {
        if (failed > 0)
        {
            string err = _strings.Format(StringKey.Fixes_Toast_PartiallyApplied_Body, failed);
            toast.ShowError(_strings.Get(StringKey.Fixes_Toast_PartiallyApplied), err);
            return new JobResult(false, err);
        }

        string message = _strings.Format(StringKey.Fixes_Toast_FixApplied_Body, gameName);
        toast.Show(_strings.Get(StringKey.Fixes_Toast_FixApplied), message);
        return new JobResult(true, message, installDir);
    }

    // Phase 1 output: every archive entry mapped to its in-game destination (or counted as failed
    // when it would escape). Backups are keyed by the FULL relative path, not just the file name:
    // fix archives routinely ship the same name in several folders (steam_api64.dll, config.ini),
    // and keying by name alone collapsed them onto one .bak.
    private (List<(string RelPath, string Dest, string? BakRel, ArchiveEntryDescriptor Entry)> Plan, int Failed)
        PlanDenuvoFixEntries(ArchiveReader reader, string installDir, string fixKey)
    {
        var plan = new List<(string RelPath, string Dest, string? BakRel, ArchiveEntryDescriptor Entry)>();
        int failed = 0;
        foreach (var entry in reader.Entries)
        {
            if (entry.IsDirectory) continue;
            // Links and pathless members can't be installed as files — count them, don't write them.
            if (entry.LinkTarget is not null || string.IsNullOrEmpty(entry.Path)) { failed++; continue; }
            string relPath = entry.Path; // already '/'-normalized by the reader

            // A fix archive naming its way out of the game folder is never legitimate; skip it
            // and count it, rather than writing wherever it points. Same hardened validator
            // SafeExtractor uses (device names, ADS, trailing dots — not just '..').
            if (SafeExtractor.ResolveEntryPath(installDir, entry.Path) is not { } dest) { failed++; continue; }

            plan.Add((relPath, dest, _fs.FileExists(dest) ? $"{fixKey}/{relPath}.bak" : null, entry));
        }
        return (plan, failed);
    }

    // Phase 3: apply each planned entry, recording what really happened rather than what was planned.
    private (List<DenuvoFixRecordEntry> Applied, int Failed)
        ApplyDenuvoPlan(List<(string RelPath, string Dest, string? BakRel, ArchiveEntryDescriptor Entry)> plan, string fixDir)
    {
        var applied = new List<DenuvoFixRecordEntry>(plan.Count);
        int failed = 0;
        foreach (var (relPath, dest, bakRel, entry) in plan)
        {
            try
            {
                applied.Add(ApplyDenuvoEntry(relPath, dest, bakRel, entry, fixDir));
            }
            catch { failed++; } // entry stays OUT of `applied`, so the settled record won't claim it
        }
        return (applied, failed);
    }

    private DenuvoFixRecordEntry ApplyDenuvoEntry(
        string relPath, string dest, string? bakRel, ArchiveEntryDescriptor entry, string fixDir)
    {
        DenuvoFixRecordEntry recordEntry;
        if (bakRel is not null)
        {
            string bakAbs = Path.Combine(fixDir, bakRel);
            if (!_fs.FileExists(bakAbs)) // never clobber a known-good .bak
            {
                _fs.CreateDirectory(Path.GetDirectoryName(bakAbs)!);
                _fs.CopyFile(dest, bakAbs, overwrite: false);
            }
            // Hash the ORIGINAL before it is overwritten; there is no second chance.
            recordEntry = new DenuvoFixRecordEntry
            {
                RelativePath = relPath,
                Action = "modified",
                BackupPath = bakRel,
                HashBefore = FileHash.Sha256(dest),
            };
        }
        else
        {
            recordEntry = new DenuvoFixRecordEntry { RelativePath = relPath, Action = "added" };
        }

        _fs.CreateDirectory(Path.GetDirectoryName(dest)!);
        try
        {
            using var dst = _fs.CreateFile(dest);
            ArchiveEntryIO.CopyBounded(entry, dst);
        }
        catch
        {
            // A truncated DLL is worse than a missing one — remove the partial write.
            try { _fs.DeleteFile(dest); } catch { /* best effort */ }
            throw;
        }

        // Hash what we just wrote. This is what a later revert checks the file against to
        // prove nothing has replaced it since — another fix layered on top, a game update, a
        // hand-edit. Set after the extract so it describes the file as it really landed.
        recordEntry.HashAfter = FileHash.Sha256(dest);
        return recordEntry;
    }
}
