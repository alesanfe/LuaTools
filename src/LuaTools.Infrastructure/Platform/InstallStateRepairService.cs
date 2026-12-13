using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace LuaTools.Infrastructure.Platform;

/// <summary>
/// Writes the appmanifest Steam needs for a game whose files are already on disk.
/// </summary>
/// <remarks>
/// Steam derives "installed" from <c>steamapps\appmanifest_&lt;appid&gt;.acf</c> alone. A missing
/// manifest, or one blanked into an update state with no depots, makes Steam stage a full download
/// over files that are already complete. The folder is located through appinfo plus a conservative
/// executable check, never guessed; depot gids and sizes come only from the pinned lua.
/// </remarks>
public sealed partial class InstallStateRepairService(
    SteamService steam,
    SteamLibraryService library,
    AppManifestStore acfStore,
    IAtomicFileWriter atomic,
    ILogger<InstallStateRepairService>? log = null,
    IFileSystem? fs = null,
    IClock? clock = null,
    Operations.OperationJournalStore? journalStore = null)
{
    private const long FullyInstalledFlag = 4;

    private readonly IFileSystem _fs = fs ?? PhysicalFileSystem.Instance;
    private readonly IClock _clock = clock ?? SystemClock.Instance;
    private readonly Operations.OperationJournalStore? _journal = journalStore;

    /// <summary>Depot ids Steam never installs directly, mapped to the app that owns them.</summary>
    [GeneratedRegex(@"[Ss]hared from [Aa]pp (?<owner>\d+)", RegexOptions.None, 500)]
    private static partial Regex SharedOwnerRegex();

    /// <summary>Build number in the lua header (<c>-- Build: 24816905</c>), when written.</summary>
    [GeneratedRegex(@"^\s*--\s*Build:\s*(?<build>\d+)", RegexOptions.Multiline, 500)]
    private static partial Regex HeaderBuildRegex();

    /// <summary>
    /// Locate the game on disk, then write its appmanifest. Steam rewrites manifests from memory on
    /// exit, so the write only sticks with Steam shut; it is restarted when this call stopped it.
    /// Never throws for an ordinary IO/format failure — the reason is in the result.
    /// </summary>
    public async Task<InstallStateRepairResult> RepairAsync(long appId, CancellationToken ct = default,
        string? recoveryOf = null, string? recoveryAction = null)
    {
        bool wasRunning = SteamService.IsSteamRunning();
        string action = string.IsNullOrWhiteSpace(recoveryAction) ? "repair" : recoveryAction;
        Operations.OperationJournal? journal = BeginRepairJournal(appId, wasRunning, recoveryOf, action);
        MarkRecoveryStarted(recoveryOf, action, journal);

        try
        {
            if (wasRunning) SteamService.StopSteam();
            journal?.StepDone("stop-steam");

            InstallStateRepairResult result;
            try
            {
                result = await Task.Run(() => RepairFromAppInfoAsync(appId, ct, journal), ct).ConfigureAwait(false);
            }
            finally
            {
                if (wasRunning) steam.StartSteam();
                journal?.StepDone("restart-steam"); // the step is the restart attempt; result stays file-centric
            }

            if (result.Repaired) journal?.Complete(); else journal?.Fail(result.Reason);
            return result;
        }
        catch (Exception ex)
        {
            journal?.Fail(ex.Message);
            throw;
        }
    }

    private Operations.OperationJournal? BeginRepairJournal(long appId, bool wasRunning,
        string? recoveryOf, string action)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["app-id"] = appId.ToString(CultureInfo.InvariantCulture),
            ["steam-was-running"] = wasRunning ? "true" : "false",
            ["recovery-action"] = action,
        };
        if (recoveryOf is not null) options["recovery-of"] = recoveryOf;
        return _journal?.Begin("repair-install", appId.ToString(CultureInfo.InvariantCulture),
            ["stop-steam", "read-inputs", "write-manifest", "index-library", "shared-depots",
                "write-appid", "clear-staging", "restart-steam"],
            _clock, options);
    }

    private void MarkRecoveryStarted(string? recoveryOf, string action, Operations.OperationJournal? journal)
    {
        if (recoveryOf is null || journal is null || _journal is null) return;
        try { _journal.TryMarkRecoveryStarted(recoveryOf, action, journal.Id, _clock); }
        catch { /* lineage is best-effort; losing it must never make the repair less safe */ }
    }

    /// <summary>Read the appinfo inputs, then run the repair pass with Steam assumed closed.</summary>
    private async Task<InstallStateRepairResult> RepairFromAppInfoAsync(long appId, CancellationToken ct,
        Operations.OperationJournal? journal)
    {
        if (steam.AppInfoPath is not { } appInfoPath || !_fs.FileExists(appInfoPath))
            return InstallStateRepairResult.Fail("no-appinfo");

        string? installDir;
        string name;
        string launchExe;
        using (var appInfo = new AppInfoFile(appInfoPath, _fs))
        {
            var body = appInfo.ReadAppBody((int)appId);
            if (body is null) return InstallStateRepairResult.Fail("no-appinfo");
            installDir = body.GetTable("config")?.GetText("installdir");
            name = body.GetTable("common")?.GetText("name")
                ?? appId.ToString(CultureInfo.InvariantCulture);
            launchExe = LaunchOption.ReadAll(body)
                .FirstOrDefault(static l => l.OsList.Length == 0
                    || string.Equals(l.OsList, "windows", StringComparison.OrdinalIgnoreCase))
                ?.Executable ?? "";
        }

        return await RepairCoreAsync(appId, installDir, launchExe, name, ct, journal).ConfigureAwait(false);
    }

    /// <summary>
    /// The repair pass with appinfo values already in hand. Internal so tests can exercise it
    /// without a multi-hundred-megabyte appinfo fixture.
    /// </summary>
    internal async Task<InstallStateRepairResult> RepairCoreAsync(
        long appId, string? installDir, string? launchExe, string name, CancellationToken ct = default,
        Operations.OperationJournal? journal = null)
    {
        try
        {
            if (steam.EffectivePath is not { } steamRoot) return InstallStateRepairResult.Fail("steam-not-found");
            if (string.IsNullOrWhiteSpace(installDir)) return InstallStateRepairResult.Fail("no-installdir");
            if (HasFullyInstalledManifest(steamRoot, appId)) return InstallStateRepairResult.Fail("already-installed");
            if (library.FindAdoptable(installDir, launchExe) is not { } candidate)
                return InstallStateRepairResult.Fail("no-candidate");

            var (depots, shared, buildId) = ReadLua(appId);
            long size = DirectorySize(candidate.FullPath);
            string acf = Path.Combine(candidate.SteamAppsDir, $"appmanifest_{appId}.acf");
            string folderName = Path.GetFileName(candidate.FullPath.TrimEnd(
                Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            string serialized = BuildAcf(appId, name, folderName, depots, shared, size, buildId);

            journal?.StepDone("read-inputs");
            await RunJournalStepAsync(journal, "write-manifest",
                () => WriteManifestAsync(acf, serialized, appId, ct)).ConfigureAwait(false);
            await RunJournalStepAsync(journal, "index-library",
                () => EnsureLibraryIndexEntryAsync(candidate.SteamAppsDir, appId, size, ct)).ConfigureAwait(false);
            await RunJournalStepAsync(journal, "shared-depots",
                () => EnsureSharedDepotsInstalledAsync(candidate.SteamAppsDir, shared, depots, ct)).ConfigureAwait(false);
            await RunJournalStepAsync(journal, "write-appid",
                () => WriteSteamAppIdAsync(candidate.FullPath, appId, ct)).ConfigureAwait(false);
            ClearStaging(candidate.SteamAppsDir, appId);
            journal?.StepDone("clear-staging");

            log?.LogInformation(
                "Repaired install state for {AppId}: {Dir} ({Size} bytes, {Depots} depots, {Shared} shared)",
                appId, candidate.FullPath, size, depots.Count, shared.Count);
            return new InstallStateRepairResult(true, "ok", candidate.FullPath);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log?.LogWarning(ex, "Install state repair for {AppId} failed", appId);
            return InstallStateRepairResult.Fail("write-failed");
        }
    }

    private static async Task RunJournalStepAsync(Operations.OperationJournal? journal, string name, Func<Task> step)
    {
        try
        {
            await step().ConfigureAwait(false);
            journal?.StepDone(name);
        }
        catch
        {
            journal?.StepFailed(name);
            throw;
        }
    }

    /// <summary>True when any library has this app's manifest carrying Steam's FullyInstalled bit.</summary>
    private bool HasFullyInstalledManifest(string steamRoot, long appId)
    {
        foreach (string root in library.GetLibraryRoots(steamRoot))
        {
            string acf = Path.Combine(root, "steamapps", $"appmanifest_{appId}.acf");
            try
            {
                if (!_fs.FileExists(acf)) continue;
                long? flags = SteamAppManifest.Parse(_fs.ReadAllText(acf)).StateFlags;
                if (flags is { } value && (value & FullyInstalledFlag) != 0) return true;
            }
            catch
            {
                // A corrupt or half-written manifest is not proof of a healthy install.
            }
        }
        return false;
    }

    /// <summary>
    /// Depot ids, gids and sizes out of the pinned lua, plus the owner of any shared depot. A depot
    /// with neither an active nor a commented pin has no honest gid to write and is left out.
    /// </summary>
    private (List<(long Id, string Gid, long Size)> Depots,
        Dictionary<long, long> Shared, long BuildId) ReadLua(long appId)
    {
        var depots = new List<(long, string, long)>();
        var shared = new Dictionary<long, long>();
        long buildId = 0;

        if (steam.StPlugInDir is not { } dir) return (depots, shared, buildId);
        string path = Path.Combine(dir, $"{appId}.lua");
        if (!_fs.FileExists(path)) return (depots, shared, buildId);

        string text;
        try { text = _fs.ReadAllText(path); }
        catch { return (depots, shared, buildId); }

        var build = HeaderBuildRegex().Match(text);
        if (build.Success
            && long.TryParse(build.Groups["build"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsedBuild))
        {
            buildId = parsedBuild;
        }

        if (LuaFileParser.ParseText(text, appId) is not { } lua) return (depots, shared, buildId);
        foreach (LuaEntry entry in lua.Entries)
        {
            if (!entry.HasKey || entry.Id == appId) continue;
            string? gid = lua.ActivePins.GetValueOrDefault(entry.Id)
                ?? lua.CommentedPins.GetValueOrDefault(entry.Id);
            if (gid is null) continue;

            depots.Add((entry.Id, gid, entry.SizeOnDisk ?? 0));
            if (entry.Comment is { } comment
                && SharedOwnerRegex().Match(comment) is { Success: true } match
                && long.TryParse(match.Groups["owner"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long owner)
                && owner != appId)
            {
                shared[entry.Id] = owner;
            }
        }

        return (depots, shared, buildId);
    }

    /// <summary>
    /// The appmanifest itself, ordered the way Steam writes one. <c>AutoUpdateBehavior 1</c> means
    /// "only update on launch": the lua describes one build and the scheduler must not immediately
    /// replace the adopted files with whatever Steam ships next.
    /// </summary>
    internal static string BuildAcf(
        long appId, string name, string installDir,
        IEnumerable<(long Id, string Gid, long Size)> depots,
        IReadOnlyDictionary<long, long> shared,
        long sizeOnDisk, long buildId)
    {
        var root = new TextVdf();
        var state = new TextVdf();
        root.Items.Add(TextVdfEntry.Node("AppState", state));

        SetLong(state, "appid", appId);
        SetLong(state, "Universe", 1);
        state.SetText("name", name);
        SetLong(state, "StateFlags", FullyInstalledFlag);
        state.SetText("installdir", installDir);
        SetLong(state, "SizeOnDisk", sizeOnDisk);
        SetLong(state, "StagingSize", 0);
        SetLong(state, "buildid", buildId);
        SetLong(state, "UpdateResult", 0);
        SetLong(state, "BytesToDownload", 0);
        SetLong(state, "BytesDownloaded", 0);
        SetLong(state, "BytesToStage", 0);
        SetLong(state, "BytesStaged", 0);
        SetLong(state, "TargetBuildID", buildId);
        SetLong(state, "AutoUpdateBehavior", 1);
        SetLong(state, "AllowOtherDownloadsWhileRunning", 0);
        SetLong(state, "ScheduledAutoUpdate", 0);

        var installed = state.EnsureTable("InstalledDepots");
        foreach (var (id, gid, size) in depots)
        {
            var depot = installed.EnsureTable(id.ToString(CultureInfo.InvariantCulture));
            depot.SetText("manifest", gid);
            SetLong(depot, "size", size);
        }

        var sharedTable = state.EnsureTable("SharedDepots");
        foreach (var (id, owner) in shared.OrderBy(static pair => pair.Key))
        {
            sharedTable.SetText(id.ToString(CultureInfo.InvariantCulture),
                owner.ToString(CultureInfo.InvariantCulture));
        }

        state.EnsureTable("UserConfig").SetText("language", "english");
        state.EnsureTable("MountedConfig");
        return root.Write();

        static void SetLong(TextVdf table, string key, long value) =>
            table.SetText(key, value.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>Write the new manifest atomically, backing up any broken manifest it replaces.</summary>
    private async Task WriteManifestAsync(string acf, string serialized, long appId, CancellationToken ct)
    {
        ValidateManifestText(serialized, appId, "pre-write");
        string? backupPath = null;
        if (_fs.FileExists(acf))
        {
            backupPath = $"{acf}.bak-{_clock.UtcNow:yyyyMMddHHmmssfff}";
            _fs.CopyFile(acf, backupPath);
        }

        try
        {
            await atomic.WriteTextAsync(acf, serialized, ct).ConfigureAwait(false);
            ValidateManifestText(await _fs.ReadAllTextAsync(acf, ct).ConfigureAwait(false), appId, "post-write");
        }
        catch
        {
            TryRestoreBackup(acf, backupPath);
            throw;
        }
    }

    private static void ValidateManifestText(string serialized, long appId, string phase)
    {
        var problems = SteamAppManifest.Parse(serialized).Validate(appId);
        if (problems.Count > 0)
            throw new AcfFormatException($"{phase} validation failed: {string.Join("; ", problems)}");
    }

    private void TryRestoreBackup(string acf, string? backupPath)
    {
        if (backupPath is null || !_fs.FileExists(backupPath)) return;
        try { _fs.CopyFile(backupPath, acf, overwrite: true); }
        catch (Exception ex)
        {
            log?.LogError(ex, "Failed to restore {Path} from {Backup}", acf, backupPath);
        }
    }

    /// <summary>Add the app to its library's <c>libraryfolders.vdf</c> apps block.</summary>
    private async Task EnsureLibraryIndexEntryAsync(string steamappsDir, long appId, long size, CancellationToken ct)
    {
        try
        {
            string vdf = Path.Combine(steamappsDir, "libraryfolders.vdf");
            if (!_fs.FileExists(vdf)) return;

            var document = TextVdf.Parse(await _fs.ReadAllTextAsync(vdf, ct).ConfigureAwait(false));
            if (document.GetTable("libraryfolders") is not { } folders) return;
            string libraryRoot = Path.GetDirectoryName(steamappsDir.TrimEnd(
                Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) ?? "";
            var entry = FindLibraryEntry(folders, libraryRoot);
            if (entry is null) return;

            string key = appId.ToString(CultureInfo.InvariantCulture);
            var apps = entry.EnsureTable("apps");
            if (apps.GetText(key) is not null) return;
            apps.SetText(key, size.ToString(CultureInfo.InvariantCulture));

            string backup = $"{vdf}.bak-{_clock.UtcNow:yyyyMMddHHmmssfff}";
            try { _fs.CopyFile(vdf, backup); }
            catch { /* the atomic write is still safer than the original in-place edit */ }
            await atomic.WriteTextAsync(vdf, document.Write(), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log?.LogWarning(ex, "Could not index repaired app {AppId} in libraryfolders.vdf", appId);
        }
    }

    private static TextVdf? FindLibraryEntry(TextVdf folders, string libraryRoot)
    {
        foreach (var item in folders.Items)
        {
            if (!item.IsTable) continue;
            string? path = item.Table!.GetText("path");
            if (path is not null && PathsEqual(path, libraryRoot)) return item.Table;
        }
        return null;
    }

    private static bool PathsEqual(string left, string right)
    {
        try
        {
            return string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// A shared depot only resolves when the app that owns it lists it as installed. Owner manifests
    /// go through the transactional ACF store rather than string surgery.
    /// </summary>
    private async Task EnsureSharedDepotsInstalledAsync(
        string steamappsDir, Dictionary<long, long> shared,
        List<(long Id, string Gid, long Size)> depots, CancellationToken ct)
    {
        foreach (var (depotId, owner) in shared)
        {
            string ownerAcf = Path.Combine(steamappsDir, $"appmanifest_{owner}.acf");
            if (!_fs.FileExists(ownerAcf)) continue;
            var pin = depots.FirstOrDefault(d => d.Id == depotId);
            if (pin.Id != depotId
                || !long.TryParse(pin.Gid, NumberStyles.Integer, CultureInfo.InvariantCulture, out long gid))
                continue;

            try
            {
                await acfStore.UpdateAsync(ownerAcf, owner, manifest =>
                {
                    if (manifest.ManifestIdForDepot(depotId) is null)
                        manifest.SetDepotManifest(depotId, gid, pin.Size);
                }, cancellationToken: ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log?.LogWarning(ex, "Could not register shared depot {DepotId} on owner {OwnerAppId}", depotId, owner);
            }
        }
    }

    /// <summary>Games launched from the exe rather than the library resolve their appid from this file.</summary>
    private async Task WriteSteamAppIdAsync(string installDir, long appId, CancellationToken ct)
    {
        try
        {
            await atomic.WriteTextAsync(Path.Combine(installDir, "steam_appid.txt"),
                appId.ToString(CultureInfo.InvariantCulture), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log?.LogWarning(ex, "Could not write steam_appid.txt for {AppId}", appId);
        }
    }

    /// <summary>Remove orphaned staging so Steam reconfigures instead of resuming a partial download.</summary>
    private void ClearStaging(string steamappsDir, long appId)
    {
        string staging = Path.Combine(steamappsDir, "downloading", appId.ToString(CultureInfo.InvariantCulture));
        try
        {
            if (_fs.DirectoryExists(staging)) _fs.DeleteDirectory(staging, recursive: true);
        }
        catch (Exception ex)
        {
            log?.LogWarning(ex, "Could not clear orphaned staging folder {Path}", staging);
        }
    }

    private long DirectorySize(string dir)
    {
        long total = 0;
        try
        {
            foreach (string file in _fs.EnumerateFiles(dir, "*", recursive: true))
            {
                try { total += _fs.GetFileLength(file); }
                catch { /* a disappearing file just is not counted */ }
            }
        }
        catch { /* unreadable directory: size is informational, not a repair blocker */ }
        return total;
    }
}
