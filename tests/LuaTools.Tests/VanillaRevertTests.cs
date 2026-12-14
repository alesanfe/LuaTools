using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LuaTools.Application.Abstractions;
using LuaTools.Infrastructure.Configuration;
using LuaTools.Infrastructure.Operations;
using LuaTools.Infrastructure.Platform;
using LuaTools.Presentation.ViewModels;
using Xunit;

namespace LuaTools.Tests;

/// <summary>
/// PR49+#48: one-time pre-install backup + revert-to-vanilla. The safety properties under test:
/// the backup is never overwritten, a corrupted backup copy is deleted rather than propagated,
/// the no-backup path deletes mode payloads, opt-in cleanups are honored, and Steam is only
/// restarted when it was running (via the process-control seams — never a real steam.exe here).
/// </summary>
public partial class VanillaRevertTests : IDisposable
{
    private readonly string _dir;
    private readonly string _steamRoot;
    private readonly string _dataDir;

    public VanillaRevertTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "luatools-revert-" + Guid.NewGuid().ToString("N"));
        _steamRoot = Path.Combine(_dir, "steam");
        _dataDir = Path.Combine(_dir, "data");
        Directory.CreateDirectory(_steamRoot);
        Directory.CreateDirectory(_dataDir);
        // steam.exe must exist for SteamService.IsValid; its content is irrelevant.
        File.WriteAllBytes(Path.Combine(_steamRoot, "steam.exe"), [1]);
    }

    public void Dispose()
    {
        // restore production process-control hooks even if a test failed midway
        UnlockerService.IsSteamRunningHook = SteamService.IsSteamRunning;
        UnlockerService.StopSteamHook = SteamService.StopSteam;
        UnlockerService.StartSteamHook = s => s.StartSteam();
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    private sealed class TestPaths(string dataDir) : LuaTools.Application.Abstractions.IPlatformPaths
    {
        public string DataDir => dataDir;
        public string CacheDir => dataDir;
        public string ConfigDir => dataDir;
        public string LogsDir => dataDir;
        public string SecretsDir => dataDir;
        public string VaultDir => dataDir;
        public string DepotCacheDir => dataDir;
        public string QueueFile => System.IO.Path.Combine(dataDir, "queue.json");
    }

    private (SteamService steam, SettingsService settings) Steam()
    {
        // Isolated settings: the default constructor would write this throwaway Steam path into the
        // developer's real %AppData% settings and race every parallel test that reads them.
        var settings = new SettingsService(Path.Combine(_dataDir, "settings.json"), secretsDir: _dataDir);
        settings.SteamPathOverride = _steamRoot;
        return (new SteamService(settings), settings);
    }

    private VanillaBackupService BackupService(SteamService steam) =>
        new(steam, new TestPaths(_dataDir));

    private void WriteRootFile(string name, string content) =>
        File.WriteAllText(Path.Combine(_steamRoot, name), content);

    private static string Sha256Of(string path) =>
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    private string JournalDir => Path.Combine(_dataDir, "journal");

    private List<OperationRecord> ReadJournals() =>
        Directory.Exists(JournalDir)
            ? Directory.EnumerateFiles(JournalDir, "op-*.json")
                .Select(f => JsonSerializer.Deserialize<OperationRecord>(File.ReadAllText(f))!)
                .ToList()
            : [];

    private OperationRecord ReadJournal(string id) =>
        JsonSerializer.Deserialize<OperationRecord>(File.ReadAllText(Path.Combine(JournalDir, id + ".json")))!;

    // ── backup ───────────────────────────────────────────────────────

    [Fact]
    public void Backup_CapturesExistingFilesOnce_AndNeverOverwrites()
    {
        var (steam, _) = Steam();
        WriteRootFile("dwmapi.dll", "original-dwmapi");
        WriteRootFile("opensteamtool.toml", "original-toml");
        var backup = BackupService(steam);

        Assert.True(backup.BackupIfNeeded());
        Assert.True(backup.HasBackup);

        // second call: root file changed meanwhile — backup must keep the ORIGINAL bytes
        WriteRootFile("dwmapi.dll", "overwritten-by-mode");
        Assert.True(backup.BackupIfNeeded());

        string backed = File.ReadAllText(Path.Combine(backup.Root, "dwmapi.dll"));
        Assert.Equal("original-dwmapi", backed);

        var info = backup.GetInfo();
        Assert.True(info.HasBackup);
        Assert.Equal(2, info.FileCount); // xinput absent -> not in manifest
    }

    [Fact]
    public void Backup_EmptyRoot_LeavesNoBackup()
    {
        var (steam, _) = Steam();
        var backup = BackupService(steam);
        Assert.False(backup.BackupIfNeeded());
        Assert.False(backup.HasBackup);
        Assert.False(Directory.Exists(backup.Root));
    }

    // ── restore ──────────────────────────────────────────────────────

    [Fact]
    public void Restore_VerifiedRoundTrip_LandsOriginalBytes()
    {
        var (steam, _) = Steam();
        WriteRootFile("dwmapi.dll", "vanilla-bytes");
        var backup = BackupService(steam);
        Assert.True(backup.BackupIfNeeded());

        WriteRootFile("dwmapi.dll", "mode-payload");
        var outcome = backup.RestoreEntries(_steamRoot);

        Assert.Single(outcome.Restored);
        Assert.Empty(outcome.Failed);
        Assert.Empty(outcome.HashMismatch);
        Assert.Equal("vanilla-bytes", File.ReadAllText(Path.Combine(_steamRoot, "dwmapi.dll")));
    }

    [Fact]
    public void Restore_CorruptedBackupCopy_IsDeletedNotPropagated()
    {
        var (steam, _) = Steam();
        WriteRootFile("dwmapi.dll", "vanilla-bytes");
        var backup = BackupService(steam);
        Assert.True(backup.BackupIfNeeded());

        // corrupt the backup copy after the manifest recorded its hash
        File.WriteAllText(Path.Combine(backup.Root, "dwmapi.dll"), "tampered");
        WriteRootFile("dwmapi.dll", "mode-payload");

        var outcome = backup.RestoreEntries(_steamRoot);

        Assert.Single(outcome.HashMismatch);
        Assert.Empty(outcome.Restored);
        // the corrupted copy is gone and the root was NOT overwritten with it
        Assert.False(File.Exists(Path.Combine(backup.Root, "dwmapi.dll")));
        Assert.Equal("mode-payload", File.ReadAllText(Path.Combine(_steamRoot, "dwmapi.dll")));
    }

    // ── revert orchestration ─────────────────────────────────────────

    private UnlockerService Reverter(SettingsService settings, SteamService steam)
    {
        var svc = new UnlockerService(steam, settings,
            new CacheService(), gh: null!,
            paths: new TestPaths(_dataDir));
        return svc;
    }

    private static void HookSteam(bool running, out int stops, out int starts)
    {
        int stopCount = 0, startCount = 0;
        UnlockerService.IsSteamRunningHook = () => running;
        UnlockerService.StopSteamHook = () => stopCount++;
        UnlockerService.StartSteamHook = _ => { startCount++; return true; };
        stops = stopCount; starts = startCount;
    }

    [Fact]
    public void Revert_NoBackup_DeletesModePayloadsAndClearsMode()
    {
        var (steam, settings) = Steam();
        foreach (string f in VanillaBackupService.ModePayloadFiles) WriteRootFile(f, "payload");
        settings.SelectedMode = "Bst";

        int stops = 0, starts = 0;
        UnlockerService.IsSteamRunningHook = () => false; // steam not running -> no restart
        UnlockerService.StopSteamHook = () => stops++;
        UnlockerService.StartSteamHook = _ => { starts++; return true; };

        var svc = Reverter(settings, steam);
        var result = svc.RevertToVanilla(cleanLuas: false, cleanManifests: false);

        Assert.True(result.Success);
        Assert.Equal(VanillaBackupService.ModePayloadFiles.Length, result.RemovedFiles.Count);
        foreach (string f in VanillaBackupService.ModePayloadFiles)
            Assert.False(File.Exists(Path.Combine(_steamRoot, f)), f);
        Assert.Null(settings.SelectedMode);
        Assert.Equal(0, starts); // was not running -> never restarted
    }

    [Fact]
    public void Revert_WithBackup_RestoresInsteadOfDeleting_AndRestartsOnlyWhenRunning()
    {
        var (steam, settings) = Steam();
        WriteRootFile("dwmapi.dll", "vanilla-original");
        WriteRootFile("opensteamtool.toml", "vanilla-toml");
        var backup = BackupService(steam);
        Assert.True(backup.BackupIfNeeded());

        // mode install overwrote them + added payload
        WriteRootFile("dwmapi.dll", "mode-dwmapi");
        WriteRootFile("opensteamtool.toml", "mode-toml");
        WriteRootFile("OpenSteamTool.dll", "payload");
        settings.SelectedMode = "Bst";

        int starts = 0;
        UnlockerService.IsSteamRunningHook = () => true; // running -> restart afterwards
        UnlockerService.StopSteamHook = () => { };
        UnlockerService.StartSteamHook = _ => { starts++; return true; };

        var svc = Reverter(settings, steam);
        var result = svc.RevertToVanilla(cleanLuas: false, cleanManifests: false);

        Assert.True(result.Success);
        Assert.Equal(2, result.RestoredFiles.Count);
        // backup-covered files were RESTORED, not deleted
        Assert.Equal("vanilla-original", File.ReadAllText(Path.Combine(_steamRoot, "dwmapi.dll")));
        Assert.Equal("vanilla-toml", File.ReadAllText(Path.Combine(_steamRoot, "opensteamtool.toml")));
        // uncovered payload was deleted
        Assert.False(File.Exists(Path.Combine(_steamRoot, "OpenSteamTool.dll")));
        Assert.Equal(1, starts);
        Assert.True(result.SteamRestarted);
    }

    [Fact]
    public void Revert_OptInCleanups_OnlyRunWhenSelected()
    {
        var (steam, settings) = Steam();
        WriteRootFile("OpenSteamTool.dll", "payload");
        string luaDir = Path.Combine(_steamRoot, "config", "stplug-in");
        string manifestDir = Path.Combine(_steamRoot, "config", "depotcache");
        Directory.CreateDirectory(luaDir);
        Directory.CreateDirectory(manifestDir);
        File.WriteAllText(Path.Combine(luaDir, "123.lua"), "addappid(123)");
        File.WriteAllText(Path.Combine(manifestDir, "456_789.manifest"), "x");
        settings.SelectedMode = "Bst";

        UnlockerService.IsSteamRunningHook = () => false;
        UnlockerService.StopSteamHook = () => { };
        UnlockerService.StartSteamHook = _ => true;

        var svc = Reverter(settings, steam);

        // opt-OUT: files survive
        var r1 = svc.RevertToVanilla(cleanLuas: false, cleanManifests: false);
        Assert.Equal(0, r1.CleanedLuas);
        Assert.True(File.Exists(Path.Combine(luaDir, "123.lua")));

        // opt-IN: files removed, counts reported
        settings.SelectedMode = "Bst";
        var r2 = svc.RevertToVanilla(cleanLuas: true, cleanManifests: true);
        Assert.Equal(1, r2.CleanedLuas);
        Assert.Equal(1, r2.CleanedManifests);
        Assert.False(File.Exists(Path.Combine(luaDir, "123.lua")));
        Assert.False(File.Exists(Path.Combine(manifestDir, "456_789.manifest")));
    }

    [Fact]
    public void Revert_LockedFile_ReportsFailureWithoutAbortingRest()
    {
        var (steam, settings) = Steam();
        WriteRootFile("OpenSteamTool.dll", "payload");
        WriteRootFile("cloud_redirect.dll", "payload");
        settings.SelectedMode = "Bst";

        UnlockerService.IsSteamRunningHook = () => false;
        UnlockerService.StopSteamHook = () => { };
        UnlockerService.StartSteamHook = _ => true;

        // hold cloud_redirect.dll open with no sharing -> its delete fails, the other file still goes
        using var lockStream = new FileStream(Path.Combine(_steamRoot, "cloud_redirect.dll"),
            FileMode.Open, FileAccess.Read, FileShare.None);
        var svc = Reverter(settings, steam);
        var result = svc.RevertToVanilla(cleanLuas: false, cleanManifests: false);

        Assert.False(result.Success);
        Assert.Contains("cloud_redirect.dll", result.FailedFiles);
        Assert.False(File.Exists(Path.Combine(_steamRoot, "OpenSteamTool.dll"))); // still processed
        Assert.Null(settings.SelectedMode); // mode cleared regardless

        var rec = Assert.Single(ReadJournals());
        Assert.Equal("failed", rec.State);
        Assert.Equal("failed", rec.Steps.First(s => s.Name == "remove-payloads").State);
        Assert.Equal("done", rec.Steps.First(s => s.Name == "clear-mode").State);
    }

    [Fact]
    public void Revert_Success_Completes_Journal_With_Truthful_Steps_And_Options()
    {
        var (steam, settings) = Steam();
        WriteRootFile("OpenSteamTool.dll", "payload");
        settings.SelectedMode = "Bst";

        UnlockerService.IsSteamRunningHook = () => false;
        UnlockerService.StopSteamHook = () => { };
        UnlockerService.StartSteamHook = _ => true;

        var svc = Reverter(settings, steam);
        var result = svc.RevertToVanilla(cleanLuas: true, cleanManifests: false);

        Assert.True(result.Success);
        var rec = Assert.Single(ReadJournals());
        Assert.Equal("revert-vanilla", rec.Kind);
        Assert.Equal("completed", rec.State);
        Assert.All(rec.Steps, step => Assert.Equal("done", step.State));
        Assert.Equal("true", rec.Options!["clean-luas"]);
        Assert.Equal("false", rec.Options["clean-manifests"]);
        Assert.Equal("false", rec.Options["steam-was-running"]);
        Assert.Equal("false", rec.Options["restart-when-done"]);
    }

    [Fact]
    public void Revert_Recovery_Supersedes_Interrupted_Operation_And_Links_Lineage()
    {
        var (steam, settings) = Steam();
        WriteRootFile("OpenSteamTool.dll", "payload");
        settings.SelectedMode = "Bst";

        var interrupted = new OperationJournalStore(JournalDir).Begin(
            "install-mode", "Bst", new[] { "stage", "copy-to-root" }, SystemClock.Instance);
        interrupted.StepDone("stage");
        // simulated kill: no terminal transition for the original operation

        UnlockerService.IsSteamRunningHook = () => false;
        UnlockerService.StopSteamHook = () => { };
        UnlockerService.StartSteamHook = _ => true;

        var svc = Reverter(settings, steam);
        var result = svc.RevertToVanilla(cleanLuas: false, cleanManifests: false,
            recoveryOf: interrupted.Id, recoveryAction: "resume");

        Assert.True(result.Success);
        Assert.Equal(2, ReadJournals().Count);
        var original = ReadJournal(interrupted.Id);
        Assert.Equal("superseded", original.State);
        Assert.Equal("resume", original.RecoveryAction);
        Assert.Equal("pending", original.Steps.First(s => s.Name == "copy-to-root").State);

        var recovery = ReadJournals().Single(j => j.Id != interrupted.Id);
        Assert.Equal("completed", recovery.State);
        Assert.Equal(original.RecoveryOperationId, recovery.Id);
        Assert.Equal(interrupted.Id, recovery.Options!["recovery-of"]);
        Assert.Equal("resume", recovery.Options["recovery-action"]);
    }

    [Fact]
    public void Revert_Recovery_Restarts_When_The_Original_Intent_Required_It()
    {
        var (steam, settings) = Steam();
        WriteRootFile("OpenSteamTool.dll", "payload");
        settings.SelectedMode = "Bst";

        int starts = 0;
        UnlockerService.IsSteamRunningHook = () => false; // the interrupted attempt already stopped Steam
        UnlockerService.StopSteamHook = () => { };
        UnlockerService.StartSteamHook = _ => { starts++; return true; };

        var svc = Reverter(settings, steam);
        var result = svc.RevertToVanilla(cleanLuas: false, cleanManifests: false, restartWhenDone: true);

        Assert.True(result.Success);
        Assert.True(result.SteamRestarted);
        Assert.Equal(1, starts);
        var rec = Assert.Single(ReadJournals());
        Assert.Equal("false", rec.Options!["steam-was-running"]);
        Assert.Equal("true", rec.Options["restart-when-done"]);
    }

    [Fact]
    public async Task Guided_Resume_Of_Interrupted_Revert_Replays_Options_And_Closes_Lineage()
    {
        var (steam, settings) = Steam();
        WriteRootFile("OpenSteamTool.dll", "payload");
        settings.SelectedMode = "Bst";
        string luaDir = Path.Combine(_steamRoot, "config", "stplug-in");
        string manifestDir = Path.Combine(_steamRoot, "config", "depotcache");
        Directory.CreateDirectory(luaDir);
        Directory.CreateDirectory(manifestDir);
        string lua = Path.Combine(luaDir, "123.lua");
        string manifest = Path.Combine(manifestDir, "456_789.manifest");
        File.WriteAllText(lua, "addappid(123)");
        File.WriteAllText(manifest, "x");

        // A different store instance models the crashed process: its operation is not live here,
        // while its frozen options carry the user's original cleanup/restart intent.
        var interrupted = new OperationJournalStore(JournalDir).Begin(
            "revert-vanilla", "steam",
            ["stop-steam", "restore-backup", "remove-payloads", "cleanups", "clear-mode", "restart-steam"],
            SystemClock.Instance,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["clean-luas"] = "true",
                ["clean-manifests"] = "true",
                ["steam-was-running"] = "true",
                ["restart-when-done"] = "true",
            });
        interrupted.StepDone("stop-steam");
        // simulated kill: no terminal transition for the original operation

        int starts = 0;
        UnlockerService.IsSteamRunningHook = () => false; // the interrupted attempt already stopped Steam
        UnlockerService.StopSteamHook = () => { };
        UnlockerService.StartSteamHook = _ => { starts++; return true; };

        var svc = Reverter(settings, steam);
        var vm = new ModeViewModel(svc, new LuaTools.Presentation.Services.ToastService(new InlineUiMarshaller()), steam,
            null!, null!, null!); // LuaCloud/manage dependencies are not touched by recovery or LoadAsync
        vm.RefreshInterruptedOperations();

        Assert.True(vm.HasInterruptedOperations);
        Assert.True(vm.CanResumeInterruptedOperation);
        Assert.False(vm.CanRevertInterruptedOperation); // already a revert — there is no further exit ramp
        await vm.ResumeRecoveryCommand.ExecuteAsync(null);

        Assert.False(File.Exists(Path.Combine(_steamRoot, "OpenSteamTool.dll")));
        Assert.False(File.Exists(lua));       // original opt-in cleanup intent replayed
        Assert.False(File.Exists(manifest));
        Assert.Equal(1, starts);              // original "Steam was running" intent replayed
        Assert.Empty(svc.ScanInterruptedOperations());

        var original = ReadJournal(interrupted.Id);
        Assert.Equal("superseded", original.State);
        Assert.Equal("resume", original.RecoveryAction);
        var recovery = ReadJournals().Single(j => j.Id != interrupted.Id);
        Assert.Equal("completed", recovery.State);
        Assert.Equal(original.RecoveryOperationId, recovery.Id);
        Assert.Equal(interrupted.Id, recovery.Options!["recovery-of"]);
        Assert.Equal("true", recovery.Options["clean-luas"]);
        Assert.Equal("true", recovery.Options["clean-manifests"]);
    }

    [Fact]
    public void Recovery_Target_And_Option_Parsing_Are_Conservative()
    {
        static OperationRecord Rec(string kind, string target, IReadOnlyDictionary<string, string>? options = null) =>
            new("op-20261213-120000-1-deadbeef", kind, target,
                "2026-12-13T12:00:00.0000000+00:00", "in-progress", null,
                [new OperationStep("stage", "pending")], options);

        Assert.True(ModeViewModel.TryGetInstallTarget(Rec("install-mode", "Bst"), out var mode));
        Assert.Equal(UnlockerMode.Bst, mode);
        Assert.False(ModeViewModel.TryGetInstallTarget(Rec("install-mode", "bst"), out _));
        Assert.False(ModeViewModel.TryGetInstallTarget(Rec("install-mode", "../Bst"), out _));
        Assert.False(ModeViewModel.TryGetInstallTarget(Rec("revert-vanilla", "Bst"), out _));

        var opts = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["clean-luas"] = "true",
            ["clean-manifests"] = "false",
            ["steam-was-running"] = "true",
        };
        Assert.Equal((true, false, true), ModeViewModel.GetRevertOptions(Rec("revert-vanilla", "steam", opts)));
        Assert.Equal((false, false, false), ModeViewModel.GetRevertOptions(Rec("revert-vanilla", "steam")));
    }

    [Fact]
    public void Revert_InvalidSteamPath_FailsClosed()
    {
        var settings = new SettingsService { SteamPathOverride = Path.Combine(_dir, "nonexistent") };
        var steam = new SteamService(settings);
        var svc = Reverter(settings, steam);
        var result = svc.RevertToVanilla(cleanLuas: true, cleanManifests: true);
        Assert.False(result.Success);
        Assert.Empty(result.RemovedFiles);
    }
}
