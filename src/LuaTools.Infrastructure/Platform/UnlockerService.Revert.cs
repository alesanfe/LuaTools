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
    /// 1. Stop Steam (restarted afterwards ONLY if it was running).
    /// 2. If a backup exists: restore entries, each sha256-verified before landing (a corrupted copy
    ///    is deleted rather than propagated).
    /// 3. Remove mode payload files NOT covered by the backup — with no backup entry they were placed
    ///    by the mode, so deleting them IS the revert (the no-backup path for pre-feature installs:
    ///    with the proxies absent, steam.exe loads the real system DLLs from System32 again).
    /// 4. Optional opt-in cleanups: config/stplug-in/*.lua and config/depotcache/*.manifest.
    /// 5. Clear the selected mode — after a revert no mode is active.
    /// </summary>
    public RevertToVanillaResult RevertToVanilla(bool cleanLuas, bool cleanManifests)
    {
        string? root = steam.EffectivePath;
        if (root is null || !steam.IsValid)
            return RevertToVanillaResult.Fail();

        bool wasRunning = IsSteamRunningHook();
        if (wasRunning) StopSteamHook();

        var restored = new List<string>();
        var removed = new List<string>();
        var failed = new List<string>();
        var hashMismatch = new List<string>();

        // 1+2. Restore what the backup covers.
        var covered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (Backup.HasBackup)
        {
            var outcome = Backup.RestoreEntries(root);
            restored.AddRange(outcome.Restored);
            failed.AddRange(outcome.Failed);
            hashMismatch.AddRange(outcome.HashMismatch);
            foreach (string f in outcome.Restored) covered.Add(f);
        }

        // 3. Remove mode payloads the backup does not cover.
        foreach (string file in VanillaBackupService.ModePayloadFiles)
        {
            if (covered.Contains(file)) continue;
            string path = Path.Combine(root, file);
            try
            {
                if (!_fs.FileExists(path)) continue;
                _fs.DeleteFile(path);
                removed.Add(file);
            }
            catch
            {
                failed.Add(file); // locked or read-only — reported, doesn't abort the rest
            }
        }

        // 4. Opt-in cleanups.
        int luas = cleanLuas ? CleanFolder(root, Path.Combine("config", "stplug-in"), "*.lua", failed) : 0;
        int manifests = cleanManifests ? CleanFolder(root, Path.Combine("config", "depotcache"), "*.manifest", failed) : 0;

        // 5. No mode is active after a revert.
        settings.SelectedMode = null;

        bool restarted = false;
        if (wasRunning) restarted = StartSteamHook(steam);

        bool success = failed.Count == 0 && hashMismatch.Count == 0;
        return new RevertToVanillaResult(success, restored, removed, failed, hashMismatch,
            luas, manifests, restarted);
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
