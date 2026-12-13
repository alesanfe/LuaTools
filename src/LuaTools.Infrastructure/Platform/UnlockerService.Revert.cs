using System.IO;

namespace LuaTools.Infrastructure.Platform;

public partial class UnlockerService
{
    // Process-control seams — internal static so tests (InternalsVisibleTo) can verify the revert's
    // file logic without ever touching a real steam.exe. Production values are the real thing.
    internal static Func<bool> IsSteamRunningHook { get; set; } = SteamService.IsSteamRunning;
    internal static Action StopSteamHook { get; set; } = SteamService.StopSteam;
    internal static Func<SteamService, bool> StartSteamHook { get; set; } = s => s.StartSteam();

    private VanillaBackupService? _backupService;

    /// <summary>The one-time pre-install backup service, sharing this service's fs/clock seams.</summary>
    public VanillaBackupService Backup =>
        _backupService ??= new VanillaBackupService(steam, _paths, _fs, _clock);

    /// <summary>
    /// Revert to vanilla Steam (port of upstream PR49+#48 into the layered services).
    ///
    /// Order of operations — each step is best-effort per file so one locked file can't abort the rest:
    /// 1. Stop Steam (restarted afterwards ONLY if it was running, or if the interrupted operation
    ///    being recovered had already been started while Steam was running).
    /// 2. If a backup exists: restore entries, each sha256-verified before landing (a corrupted copy
    ///    is deleted rather than propagated).
    /// 3. Remove mode payload files NOT covered by the backup — with no backup entry they were placed
    ///    by the mode, so deleting them IS the revert (the no-backup path for pre-feature installs:
    ///    with the proxies absent, steam.exe loads the real system DLLs from System32 again).
    /// 4. Optional opt-in cleanups: config/stplug-in/*.lua and config/depotcache/*.manifest.
    /// 5. Clear the selected mode — after a revert no mode is active.
    /// </summary>
    public RevertToVanillaResult RevertToVanilla(bool cleanLuas, bool cleanManifests,
        string? recoveryOf = null, string? recoveryAction = null, bool restartWhenDone = false)
    {
        string? root = steam.EffectivePath;
        if (root is null || !steam.IsValid)
            return RevertToVanillaResult.Fail();

        bool steamRunning = IsSteamRunningHook();
        bool shouldRestart = steamRunning || restartWhenDone;
        string action = string.IsNullOrWhiteSpace(recoveryAction) ? "revert" : recoveryAction;
        Operations.OperationJournal? journal = BeginRevertJournal(cleanLuas, cleanManifests,
            steamRunning, shouldRestart, recoveryOf, action);
        MarkRecoveryStarted(recoveryOf, action, journal);

        try
        {
            return RunRevertSteps(root, steamRunning, shouldRestart,
                cleanLuas, cleanManifests, journal);
        }
        catch (Exception ex)
        {
            journal?.Fail(ex.Message);
            throw;
        }
    }

    private Operations.OperationJournal? BeginRevertJournal(bool cleanLuas, bool cleanManifests,
        bool steamRunning, bool shouldRestart, string? recoveryOf, string action)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["clean-luas"] = cleanLuas ? "true" : "false",
            ["clean-manifests"] = cleanManifests ? "true" : "false",
            ["steam-was-running"] = steamRunning ? "true" : "false",
            ["restart-when-done"] = shouldRestart ? "true" : "false",
            ["recovery-action"] = action,
        };
        if (recoveryOf is not null) options["recovery-of"] = recoveryOf;

        return JournalStore?.Begin("revert-vanilla", "steam",
            ["stop-steam", "restore-backup", "remove-payloads", "cleanups", "clear-mode", "restart-steam"],
            _clock, options);
    }

    private RevertToVanillaResult RunRevertSteps(string root, bool steamRunning, bool shouldRestart,
        bool cleanLuas, bool cleanManifests, Operations.OperationJournal? journal)
    {
        if (steamRunning) StopSteamHook();
        journal?.StepDone("stop-steam");

        var progress = new RevertProgress();
        var covered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        RestoreBackupEntries(root, progress, covered, journal);
        RemoveUncoveredPayloads(root, progress, covered, journal);

        int failuresBeforeCleanup = progress.Failed.Count;
        int luas = cleanLuas ? CleanFolder(root, Path.Combine("config", "stplug-in"), "*.lua", progress.Failed) : 0;
        int manifests = cleanManifests ? CleanFolder(root, Path.Combine("config", "depotcache"), "*.manifest", progress.Failed) : 0;
        if (progress.Failed.Count == failuresBeforeCleanup) journal?.StepDone("cleanups"); else journal?.StepFailed("cleanups");

        settings.SelectedMode = null;
        journal?.StepDone("clear-mode");

        bool restarted = false;
        if (shouldRestart) restarted = StartSteamHook(steam);
        journal?.StepDone("restart-steam");

        bool success = !progress.HasFailures;
        if (success) journal?.Complete(); else journal?.Fail(progress.FailureSummary());
        return new RevertToVanillaResult(success, progress.Restored, progress.Removed, progress.Failed,
            progress.HashMismatch, luas, manifests, restarted);
    }

    private void RestoreBackupEntries(string root, RevertProgress progress,
        HashSet<string> covered, Operations.OperationJournal? journal)
    {
        if (!Backup.HasBackup)
        {
            journal?.StepDone("restore-backup"); // no backup is a completed no-op, not a failure
            return;
        }

        int failedBefore = progress.Failed.Count;
        int mismatchBefore = progress.HashMismatch.Count;
        var outcome = Backup.RestoreEntries(root);
        progress.Restored.AddRange(outcome.Restored);
        progress.Failed.AddRange(outcome.Failed);
        progress.HashMismatch.AddRange(outcome.HashMismatch);
        foreach (string f in outcome.Restored) covered.Add(f);

        if (progress.Failed.Count == failedBefore && progress.HashMismatch.Count == mismatchBefore)
            journal?.StepDone("restore-backup");
        else
            journal?.StepFailed("restore-backup");
    }

    private void RemoveUncoveredPayloads(string root, RevertProgress progress,
        HashSet<string> covered, Operations.OperationJournal? journal)
    {
        int failedBefore = progress.Failed.Count;
        foreach (string file in VanillaBackupService.ModePayloadFiles)
        {
            if (covered.Contains(file)) continue;
            string path = Path.Combine(root, file);
            try
            {
                if (!_fs.FileExists(path)) continue;
                _fs.DeleteFile(path);
                progress.Removed.Add(file);
            }
            catch
            {
                progress.Failed.Add(file); // locked or read-only — reported, doesn't abort the rest
            }
        }

        if (progress.Failed.Count == failedBefore) journal?.StepDone("remove-payloads"); else journal?.StepFailed("remove-payloads");
    }

    private sealed class RevertProgress
    {
        public List<string> Restored { get; } = [];
        public List<string> Removed { get; } = [];
        public List<string> Failed { get; } = [];
        public List<string> HashMismatch { get; } = [];
        public bool HasFailures => Failed.Count > 0 || HashMismatch.Count > 0;

        public string FailureSummary()
        {
            var bad = Failed.Concat(HashMismatch).ToList();
            return bad.Count == 0 ? "revert incomplete" : $"{bad.Count} file(s) failed: {string.Join(", ", bad)}";
        }
    }

    /// <summary>Delete matching files in a folder under the Steam root. Returns the count removed;
    /// per-file failures land in <paramref name="failed"/> (locked files don't abort the sweep).</summary>
    private int CleanFolder(string root, string relativeFolder, string pattern, List<string> failed)
    {
        string folder = Path.Combine(root, relativeFolder);
        int count = 0;
        try
        {
            if (!_fs.DirectoryExists(folder)) return 0;
            foreach (string file in _fs.EnumerateFiles(folder, pattern).ToList())
            {
                try
                {
                    _fs.DeleteFile(file);
                    count++;
                }
                catch
                {
                    failed.Add(Path.GetFileName(file));
                }
            }
        }
        catch { /* folder listing failure = nothing cleaned, not fatal */ }
        return count;
    }
}
