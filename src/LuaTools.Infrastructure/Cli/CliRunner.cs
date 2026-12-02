using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;

using LuaTools.Domain;
using LuaTools.Domain.Health;
using LuaTools.Application.Abstractions;
using LuaTools.Infrastructure.Diagnostics;
using LuaTools.Infrastructure.Downloads;
using LuaTools.Infrastructure.Sources;
using LuaTools.Domain.Downloads;

namespace LuaTools.Infrastructure.Cli;

/// <summary>
/// CLI-002: verbs that run WITHOUT starting WPF. <c>LuaTools.exe &lt;verb&gt;</c> from a
/// terminal gives machine-checkable answers (JSON with <c>--json</c>) and never prompts. All
/// verbs are read-only except <c>cache groom</c> and <c>queue clear</c>, which refuse to run
/// while the GUI holds the single-instance mutex. Because the assembly targets WinExe it has no console by default —
/// we attach to the parent's when one exists; launched from Explorer the output simply goes nowhere.
/// </summary>
public static class CliRunner
{
    // Exit codes (documented contract):
    //   0 success
    //   1 unexpected error
    //   2 verification/validation failed (data intact — the CHECK failed)
    //   3 unknown command / bad arguments
    public const int Ok = 0, Error = 1, CheckFailed = 2, BadArgs = 3;

    /// <summary>True when args look like a CLI invocation (and WPF should not start).</summary>
    public static bool IsCliInvocation(string[] args) =>
        args.Length > 0 && Verbs.Contains(args[0].ToLowerInvariant());

    private static readonly HashSet<string> Verbs =
        ["status", "queue", "cache", "diagnostics", "config", "manifests", "auth", "update",
         "stores", "help", "--help", "-h"];

    /// <summary>WinExe has no console — attach to the parent's if it has one (cmd/PowerShell).</summary>
    public static void AttachParentConsole()
    {
        try { AttachConsole(-1 /*ATTACH_PARENT_PROCESS*/); } catch { /* no parent console — GUI mode is fine without one */ }
        try { Console.OutputEncoding = System.Text.Encoding.UTF8; } catch { /* cosmetic only */ }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(int dwProcessId);

    /// <summary>Entry point: returns the process exit code. Never throws.</summary>
    public static int Run(string[] args)
    {
        try
        {
            AttachParentConsole();
            string verb = args[0].ToLowerInvariant();
            bool json = args.Any(a => a is "--json" or "-j");
            // LT-CLI-002: --dry-run is global — every mutating verb honors it. Non-mutating verbs
            // ignore it (they change nothing anyway).
            bool dryRun = args.Any(a => a is "--dry-run" or "-n");
            return verb switch
            {
                "status" => RunStatus(json),
                "queue" => args.ElementAtOrDefault(1) switch
                {
                    "list" or null => RunQueueList(json),
                    "clear" => RunQueueClear(json, dryRun),
                    _ => Bad("queue: expected 'queue list' or 'queue clear'"),
                },
                "cache" => args.ElementAtOrDefault(1) switch
                {
                    "inspect" or null => RunCacheInspect(json),
                    "groom" => RunCacheGroom(args.Skip(2).ToArray(), dryRun, json),
                    _ => Bad("cache: expected 'cache inspect' or 'cache groom'"),
                },
                "diagnostics" => args.ElementAtOrDefault(1) is "export"
                    ? RunDiagnosticsExport(args.ElementAtOrDefault(2), dryRun, json)
                    : Bad("diagnostics: expected 'diagnostics export <zip-path>'"),
                "config" => args.ElementAtOrDefault(1) is "validate" or null
                    ? RunConfigValidate(ResolveSettingsPath(), json)
                    : Bad("config: expected 'config validate'"),
                "manifests" => args.ElementAtOrDefault(1) switch
                {
                    "verify" or null => RunManifestsVerify(json),
                    "fetch" => RunManifestsFetch(args.ElementAtOrDefault(2), args.ElementAtOrDefault(3), json, dryRun, args.ElementAtOrDefault(4)),
                    _ => Bad("manifests: expected 'manifests verify' or 'manifests fetch <depot-id> <manifest-id>'"),
                },
                "auth" => args.ElementAtOrDefault(1) is "status" or null
                    ? RunAuthStatus(json)
                    : Bad("auth: expected 'auth status'"),
                "update" => args.ElementAtOrDefault(1) is "rollback"
                    ? RunUpdateRollback(dryRun, json)
                    : Bad("update: expected 'update rollback'"),
                "stores" => args.ElementAtOrDefault(1) switch
                {
                    "audit" or null => RunStoresAudit(json),
                    "repair" => RunStoresRepair(dryRun, json),
                    _ => Bad("stores: expected 'stores audit' or 'stores repair'"),
                },
                "help" or "--help" or "-h" => PrintHelp(),
                _ => Bad($"unknown command '{verb}'"),
            };
        }
        catch (Exception ex)
        {
            Out($"error: {ex.GetType().Name}: {ex.Message}", err: true);
            return Error;
        }
    }

    // ── Verbs ────────────────────────────────────────────────────────

    private static int RunStatus(bool json)
    {
        var steam = new SteamService(new SettingsService());
        var paths = new PlatformPaths();
        var env = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["appVersion"] = AppVersion(),
            ["os"] = Environment.OSVersion.ToString(),
            ["arch"] = Environment.Is64BitOperatingSystem ? "x64" : "x86",
            ["clr"] = Environment.Version.ToString(),
            ["steamPath"] = steam.EffectivePath,
            ["steamValid"] = steam.IsValid,
            ["dataDir"] = paths.DataDir,
        };
        return Emit(env, json,
            $"app {env["appVersion"]} · {env["os"]} · {env["arch"]} · .NET {env["clr"]}\n" +
            $"steam: {(steam.EffectivePath is null ? "not detected" : env["steamPath"])} " +
            $"({(steam.IsValid ? "ok" : "invalid")})\ndata: {paths.DataDir}");
    }

    private static int RunQueueList(bool json)
    {
        var p = new QueuePersistence(new AtomicFileWriter(), new PlatformPaths());
        var items = p.LoadInterrupted(); // the file IS the truth between restarts
        if (json) return Emit(new
        {
            items = items.Select(i => new
            {
                i.DedupeKey,
                i.Kind,
                i.AppId,
                i.Title,
                i.Status,
                i.BytesRead
            }).ToList()
        }, json, "");

        if (items.Count == 0) return Emit(null, json, "queue: empty");
        foreach (var i in items)
            Out($"{i.Status,-12} {i.Kind,-16} {i.Title} ({i.DedupeKey})");
        return Ok;
    }

    /// <summary>
    /// Discard the persisted resume file — recovery when a stuck/corrupt snapshot would keep
    /// re-enqueueing a bad job on every start. Same GUI-running guard as cache groom.
    /// </summary>
    private static int RunQueueClear(bool json, bool dryRun)
    {
        var p = new QueuePersistence(new AtomicFileWriter(), new PlatformPaths());
        int n = p.LoadInterrupted().Count;
        if (dryRun)
            return Emit(new { cleared = false, dryRun = true, wouldDrop = n }, json,
                $"queue clear (dry-run): would drop {n} persisted item{(n == 1 ? "" : "s")}");

        if (GuiIsRunning())
            return Emit(new { cleared = false, reason = "gui-running" }, json,
                "queue clear: the GUI is running — manage the live queue from Downloads instead");

        p.Clear();
        return Emit(new { cleared = true, dropped = n }, json,
            $"queue clear: dropped {n} persisted item{(n == 1 ? "" : "s")} — nothing will resume on next start");
    }

    /// <summary>
    /// LT-UPDATE-001: reinstall the version the last update replaced. Dry-run reports the recorded
    /// rollback point without touching the network or Velopack. The real path only works from a
    /// packaged install — a dev build has no Velopack locator and answers "not possible" honestly.
    /// </summary>
    private static int RunUpdateRollback(bool dryRun, bool json)
    {
        var store = new UpdateRollbackStore();
        var point = store.Load();
        if (point is null)
            return Emit(new { rollback = false, reason = "no-rollback-point" }, json,
                "update rollback: no rollback point recorded — nothing has updated yet");

        if (dryRun)
            return Emit(new { rollback = false, dryRun = true, target = point.PreviousVersion, from = point.AppliedVersion }, json,
                $"update rollback (dry-run): would reinstall {point.PreviousVersion} (recorded {point.At:u})");

        var svc = new UpdateService(new SettingsService(), store);
#pragma warning disable VSTHRD002 // console path: no SynchronizationContext — sync wait can't deadlock
        bool ok = svc.RollbackAsync().GetAwaiter().GetResult();
#pragma warning restore VSTHRD002
        return ok
            ? Emit(new { rollback = true, target = point.PreviousVersion }, json,
                $"update rollback: {point.PreviousVersion} staged — restarting into it")
            : Emit(new { rollback = false, reason = "target-not-served" }, json,
                $"update rollback: {point.PreviousVersion} is not served by any configured repo (or this isn't an installed build)");
    }

    private static int RunCacheInspect(bool json)
    {
        var paths = new PlatformPaths();
        IVaultAdmin vault = new LuaVault(() => null, paths.VaultDir);
        var stats = vault.CollectStats();
        var data = new
        {
            totalBytes = stats.TotalBytes,
            luaFiles = stats.LuaFiles,
            orphanBytes = stats.OrphanBytes,
            orphanFiles = stats.OrphanFiles,
            corruptBytes = stats.CorruptBytes,
            corruptFiles = stats.CorruptFiles,
            evictableBytes = stats.EvictableBytes,
            evictableVariants = stats.EvictableVariants,
        };
        return Emit(data, json,
            $"luavault: {stats.LuaFiles} files, {ByteFormat.Size(stats.TotalBytes)}" +
            (stats.CorruptFiles > 0 ? $" · {stats.CorruptFiles} CORRUPT" : "") +
            (stats.OrphanFiles > 0 ? $" · {stats.OrphanFiles} orphan" : ""));
    }

    /// <summary>
    /// First mutating verb: delete orphans, quarantine corrupt, LRU-evict to <c>--max-bytes</c>
    /// (default: the settings cap). Refuses to run while the GUI holds the single-instance
    /// mutex — a lua written mid-download isn't indexable yet and would look like an orphan.
    /// </summary>
    private static int RunCacheGroom(string[] rest, bool dryRun, bool json)
    {
        // The global parse already sees --dry-run/-n anywhere; keep the per-verb scan too so
        // 'cache groom --dry-run' keeps working when invoked through the internal seam.
        dryRun |= rest.Any(a => a is "--dry-run" or "-n");
        long? capOverride = null;
        int i = 0;
        while (i < rest.Length)
        {
            if (rest[i] is "--max-bytes")
            {
                if (i + 1 >= rest.Length
                    || !long.TryParse(rest[i + 1], CultureInfo.InvariantCulture, out long v) || v <= 0)
                    return Bad("cache groom: --max-bytes needs a positive integer");
                capOverride = v;
                i += 2;
            }
            else
            {
                i++;
            }
        }

        if (GuiIsRunning())
            return Emit(new { groomed = false, reason = "gui-running" }, json,
                "cache groom: the GUI is running — close it first (the vault mutates live)");

        var paths = new PlatformPaths();
        IVaultAdmin vault = new LuaVault(() => null, paths.VaultDir);
        long cap = capOverride ?? new SettingsService().LuaVaultMaxBytes;
        return RunCacheGroomCore(vault, cap, dryRun, json);
    }

    /// <summary>Pure groom core — test seam takes the admin port + cap directly.</summary>
    internal static int RunCacheGroomCore(IVaultAdmin vault, long cap, bool dryRun, bool json)
    {
        if (dryRun)
        {
            var s = vault.CollectStats();
            return Emit(new
            {
                dryRun = true,
                capBytes = cap,
                wouldDeleteOrphans = s.OrphanFiles,
                orphanBytes = s.OrphanBytes,
                wouldQuarantineCorrupt = s.CorruptFiles,
                corruptBytes = s.CorruptBytes,
                evictableVariants = s.EvictableVariants,
                evictableBytes = s.EvictableBytes,
            }, json,
                $"cache groom (dry-run): cap {ByteFormat.Size(cap)} — " +
                $"{s.OrphanFiles} orphan ({ByteFormat.Size(s.OrphanBytes)}), " +
                $"{s.CorruptFiles} corrupt ({ByteFormat.Size(s.CorruptBytes)}), " +
                $"{s.EvictableVariants} evictable ({ByteFormat.Size(s.EvictableBytes)})");
        }

        var r = vault.Groom(cap);
        return Emit(new
        {
            groomed = true,
            capBytes = cap,
            r.OrphansDeleted,
            r.CorruptQuarantined,
            r.VariantsEvicted,
            r.BytesFreed,
        }, json,
            $"cache groom: {r.OrphansDeleted} orphans deleted, {r.CorruptQuarantined} corrupt quarantined, " +
            $"{r.VariantsEvicted} variants evicted — {ByteFormat.Size(r.BytesFreed)} freed");
    }

    /// <summary>True when the GUI process holds the single-instance mutex.</summary>
    private static bool GuiIsRunning()
    {
        try
        {
            using var m = Mutex.OpenExisting("LuaToolsGui.SingleInstance");
            bool free = m.WaitOne(0);
            if (free) m.ReleaseMutex();
            return !free;
        }
        catch (WaitHandleCannotBeOpenedException) { return false; }
    }

    /// <summary>LT-DATA-003: audit every versioned JSON store — Missing/Ok/Legacy/TooNew/Corrupt.
    /// Read-only; safe while the GUI runs. Corrupt exits CheckFailed so scripts can gate on it.</summary>
    private static int RunStoresAudit(bool json)
    {
        var reports = new StoreHealthService(PhysicalFileSystem.Instance).AuditAll();
        int corrupt = reports.Count(r => r.Status == StoreHealthStatus.Corrupt);
        if (json)
        {
            Emit(new
            {
                stores = reports.Select(r => new
                {
                    r.ProbeName,
                    r.Path,
                    status = r.Status.ToString(),
                    r.SchemaVersion,
                    r.Detail,
                    r.Reparable,
                }).ToList(),
                corrupt,
            }, json, "");
            return corrupt > 0 ? CheckFailed : Ok;
        }

        foreach (var r in reports)
            Out($"{r.Status,-13} {r.ProbeName,-15} {r.Path}" +
                (r.Detail is null ? "" : $"  — {r.Detail}"));
        if (corrupt > 0)
        {
            Out($"stores: {corrupt} corrupt — run 'stores repair' to quarantine them", err: true);
            return CheckFailed;
        }
        Out($"stores: {reports.Count} store(s) audited — no corrupt files");
        return Ok;
    }

    /// <summary>Quarantine every Corrupt store so its owner starts clean (originals kept as
    /// &lt;file&gt;.corrupt-&lt;ts&gt;). Mutating — refuses while the GUI holds the mutex.</summary>
    private static int RunStoresRepair(bool dryRun, bool json)
    {
        var svc = new StoreHealthService(PhysicalFileSystem.Instance);
        var reports = svc.AuditAll();
        int reparable = reports.Count(r => r.Reparable);
        if (dryRun)
            return Emit(new { quarantined = 0, dryRun = true, wouldQuarantine = reparable }, json,
                $"stores repair (dry-run): would quarantine {reparable} corrupt file(s)");
        if (reparable == 0)
            return Emit(new { quarantined = 0 }, json, "stores repair: nothing corrupt — all stores healthy");
        if (GuiIsRunning())
            return Emit(new { quarantined = 0, reason = "gui-running" }, json,
                "stores repair: the GUI is running — it owns these stores; close it first");

        var moved = svc.Repair(reports);
        return Emit(new { quarantined = moved.Count, moved }, json,
            $"stores repair: quarantined {moved.Count} corrupt file(s) — originals kept as .corrupt-<ts>");
    }

    private static int RunDiagnosticsExport(string? zipPath, bool dryRun, bool json)
    {
        if (string.IsNullOrWhiteSpace(zipPath))
            return Bad("diagnostics export: missing <zip-path>");
        var svc = new DiagnosticsService(new SettingsService());
        if (dryRun)
        {
            // Collect + report what WOULD ship, write nothing — the preview IS the dry-run.
#pragma warning disable VSTHRD002 // CLI verbs are synchronous; RunAsync callers bridge via .Result at the entry point
            var report = svc.CollectAsync().GetAwaiter().GetResult();
#pragma warning restore VSTHRD002
            return Emit(new
            {
                dryRun = true,
                zipPath = Path.GetFullPath(zipPath),
                sections = DiagnosticsService.DescribeContents(),
                exclusions = DiagnosticsService.DescribeExclusions(),
                reportBytes = JsonSerializer.Serialize(report).Length
            },
                json, $"diagnostics export (dry-run): would write {Path.GetFullPath(zipPath)} " +
                      $"with {DiagnosticsService.DescribeContents().Count + 2} entries " +
                      $"(report.json ≈{JsonSerializer.Serialize(report).Length} B, logtail.log, inventory.txt)");
        }
#pragma warning disable VSTHRD002 // console path: no SynchronizationContext — sync wait can't deadlock
        svc.ExportAsync(zipPath).GetAwaiter().GetResult();
#pragma warning restore VSTHRD002
        Out($"diagnostics written to {Path.GetFullPath(zipPath)}");
        return Ok;
    }

    /// <summary>Pure validation core — test seam takes the file directly.</summary>
    internal static int RunConfigValidate(string settingsPath, bool json, IFileSystem? fs = null)
    {
        fs ??= PhysicalFileSystem.Instance;
        if (!fs.FileExists(settingsPath))
        {
            Emit(new { valid = false, reason = "missing" }, json, $"settings: {settingsPath} not found");
            return CheckFailed;
        }

        try
        {
            using var doc = JsonDocument.Parse(fs.ReadAllText(settingsPath));
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                Emit(new { valid = false, reason = "root is not an object" }, json,
                    "settings: invalid — root is not a JSON object");
                return CheckFailed;
            }
#pragma warning disable IDISP004 // JsonElement enumerators are value-type no-op disposables; the parent JsonDocument is disposed
            int keys = doc.RootElement.EnumerateObject().Count();
#pragma warning restore IDISP004
            return Emit(new { valid = true, keys }, json, $"settings: valid ({keys} keys)");
        }
        catch (JsonException ex)
        {
            Emit(new { valid = false, reason = ex.Message }, json,
                $"settings: invalid JSON — {ex.Message}");
            return CheckFailed;
        }
    }

    private static string ResolveSettingsPath() =>
        Path.Combine(Platform.AppData.Dir, "settings.json");

    private static int RunManifestsVerify(bool json, IFileSystem? fs = null)
    {
        fs ??= PhysicalFileSystem.Instance;
        var steam = new SteamService(new SettingsService(fs: fs), fs: fs);
        string? dir = steam.DepotCacheDir ?? steam.LegacyDepotCacheDir;
        if (dir is null || !fs.DirectoryExists(dir))
            return Emit(new { verified = 0, bad = 0, depotcache = (string?)null }, json,
                "depotcache: not found (is Steam installed?)");

        return VerifyManifestDir(dir, json, fs);
    }

    /// <summary>Pure verify core — test seam takes the directory directly.</summary>
    internal static int VerifyManifestDir(string dir, bool json, IFileSystem? fs = null)
    {
        fs ??= PhysicalFileSystem.Instance;
        var bad = new List<string>();
        int count = 0;
        foreach (var f in fs.EnumerateFiles(dir, "*.manifest"))
        {
            count++;
            if (!ManifestJobFactory.IsSteamManifest(f))
                bad.Add(Path.GetFileName(f));
        }
        var data = new { verified = count, bad = bad.Count, badFiles = bad, depotcache = dir };
        if (bad.Count > 0)
        {
            Emit(data, json, $"manifests: {count} checked, {bad.Count} BAD:\n" +
                             string.Join("\n", bad.Select(b => "  " + b)));
            return CheckFailed;
        }
        return Emit(data, json, $"manifests: {count} checked, all valid");
    }

    /// <summary>
    /// Fetch one manifest into depotcache via the lua.tools API chain. Auth comes from the
    /// persisted session (a refresh token DPAPI-stored by the GUI) — without one the only honest
    /// answer is "sign in via the GUI first": the CLI has no sign-in flow. Same GUI-running
    /// guard as the other mutators: depotcache is shared live state.
    /// </summary>
    private static int RunManifestsFetch(string? depotArg, string? manifestArg, bool json, bool dryRun, string? appArg = null)
    {
        if (!long.TryParse(depotArg, CultureInfo.InvariantCulture, out long depotId) || depotId <= 0
            || string.IsNullOrWhiteSpace(manifestArg)
            || !long.TryParse(manifestArg, CultureInfo.InvariantCulture, out _))
            return Bad("manifests fetch: expected numeric <depot-id> <manifest-id> [app-id]");
        string manifestId = manifestArg;
        long? appId = appArg is not null && long.TryParse(appArg, CultureInfo.InvariantCulture, out long a) && a > 0
            ? a : null;

        if (dryRun)
            return Emit(new { fetched = false, dryRun = true, depotId, manifestId }, json,
                $"manifests fetch (dry-run): would fetch manifest {manifestId} for depot {depotId} " +
                "via packs then the API chain (no network, nothing written)");

        if (GuiIsRunning())
            return Emit(new { fetched = false, reason = "gui-running" }, json,
                "manifests fetch: the GUI is running — fetch from Downloads instead (shared depotcache)");

        var fs = PhysicalFileSystem.Instance;
        var settings = new SettingsService(fs);
        var steam = new SteamService(settings, fs: fs);
        using var auth = new AuthService(fs: fs);
        var ghProxy = new GithubProxy(new NegativeCacheService());
        var cache = new CacheService(fs);
        var depotTool = new DepotDownloaderService(ghProxy,
            steam, auth, cache, Microsoft.Extensions.Logging.Abstractions.NullLogger<DepotDownloaderService>.Instance, fs: fs);
        var installer = new LuaInstaller(steam, settings, cache, new LuaVault(steam, fs: fs), fs: fs);
        var request = new ManifestFetchRequest(depotId, manifestId, appId);

        // Keyless first: pack-declared depot sources plus the depot→app index can serve this with
        // no session at all. The signed-in API chain is only the fallback.
        if (TryPackFetch(ghProxy, depotTool, installer, request, fs) is { } packed)
            return Emit(new { fetched = true, depotId, manifestId, packed.ManifestPath, packed.Provenance },
                json, $"manifests fetch: installed {Path.GetFileName(packed.ManifestPath)} ({packed.Provenance})");

#pragma warning disable VSTHRD002 // console path: no SynchronizationContext — sync wait can't deadlock
        bool restored = auth.InitializeAsync().GetAwaiter().GetResult();
#pragma warning restore VSTHRD002
        if (!restored || !auth.IsSignedIn)
            return Emit(new { fetched = false, reason = "no-session" }, json,
                "manifests fetch: no pack source could serve it and no signed-in session — sign in via the GUI first (the CLI can't)");

        using var appInfo = new SteamAppInfoCache(cache,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<SteamAppInfoCache>.Instance, fs: fs);
        using var covers = new CoverCache(fs);
        using var api = new LuaToolsApiClient(auth, appInfo, covers);
        return RunApiFetch(api, depotTool, installer, request, depotId, manifestId, json, fs);
    }

    /// <summary>The authenticated leg: the API chain, which needs the session checked by the caller.</summary>
    private static int RunApiFetch(
        LuaToolsApiClient api, DepotDownloaderService depotTool, LuaInstaller installer,
        ManifestFetchRequest request, long depotId, string manifestId, bool json, PhysicalFileSystem fs)
    {
        var chain = new ManifestFetchChain([new ApiManifestSource(api, depotTool, installer, fs: fs)]);
        try
        {
#pragma warning disable VSTHRD002 // CLI verbs are synchronous; RunAsync callers bridge via .Result at the entry point
            var result = chain.FetchAsync(request, CancellationToken.None).GetAwaiter().GetResult();
#pragma warning restore VSTHRD002
            return Emit(new { fetched = true, depotId, manifestId, result.ManifestPath, result.Provenance },
                json, $"manifests fetch: installed {Path.GetFileName(result.ManifestPath)} ({result.Provenance})");
        }
        catch (DownloadAbortedException ex)
        {
            return Emit(new { fetched = false, reason = ex.Message }, json,
                $"manifests fetch: {ex.Message}");
        }
    }

    /// <summary>The keyless leg of 'manifests fetch': pack-declared depot urls, resolving the app
    /// via the local depot→app index when the user didn't pass it. Null when packs can't serve.</summary>
    private static ManifestSourceResult? TryPackFetch(
        GithubProxy ghProxy, DepotDownloaderService depotTool, LuaInstaller installer,
        ManifestFetchRequest request, PhysicalFileSystem fs)
    {
        var packs = new SourcePackRegistry(new PlatformPaths(), fs);
        var index = new DepotAppIndex(ghProxy, new PlatformPaths(), fs);
        var local = new LocalFolderService(new PlatformPaths(), fs);
        var chain = new ManifestFetchChain(
            [new LocalFolderDepotSource(local, depotTool, installer, depotIndex: index),
             new PackDepotManifestSource(ghProxy, depotTool, installer, packs, depotIndex: index)]);
        try
        {
#pragma warning disable VSTHRD002 // console path: sync wait can't deadlock here
            return chain.FetchAsync(request, CancellationToken.None).GetAwaiter().GetResult();
#pragma warning restore VSTHRD002
        }
        catch (DownloadAbortedException) { return null; }
    }

    /// <summary>LT-CLI-001: which credentials are stored — presence only, values never printed.
    /// Reports the five known slots (stable contract) plus any extra slot a keyed pack source stored.</summary>
    private static int RunAuthStatus(bool json)
    {
        var settings = new SettingsService();
        var slots = new SortedDictionary<string, bool>(StringComparer.Ordinal);
        foreach (var name in settings.ConfiguredKeyNames)
            slots[name] = settings.KeyFor(name) is not null;
        // Known slots always appear (set or not) so scripts get a stable shape; KeyFor covers
        // the legacy plaintext hubcap fallback the file listing can't see.
        foreach (var known in new[] { "hubcap", "manifestdex", "ryuu", "steam-webapi", "steamgriddb" }
                     .Where(k => !slots.ContainsKey(k)))
            slots[known] = settings.KeyFor(known) is not null;

        if (json) return Emit(new { keys = slots }, json, "");
        return Emit(null, json, "auth: " + string.Join("  ",
            slots.Select(kv => $"{kv.Key}-key={(kv.Value ? "set" : "-")}")));
    }

    // ── Output plumbing ──────────────────────────────────────────────

    private static int PrintHelp()
    {
        Out("""
            LuaTools — read-only CLI (GUI starts when invoked with no verb)

            verbs:
              status                    versions, OS/arch, Steam detection, data dir
              queue list                in-flight/persisted queue items
              queue clear               drop the persisted resume file (stuck-job recovery)
              cache inspect             luavault size/orphan/corrupt accounting
              cache groom               bound the vault to the cap [--dry-run] [--max-bytes N]
              diagnostics export <zip>  write the support bundle to <zip>
              config validate           settings.json parses + is an object
              manifests verify          every depotcache .manifest has the Steam magic
              manifests fetch <d> <m> [a]  pull manifest <m> for depot <d> — packs first (keyless, app-id [a] optional), API needs GUI session
              auth status               which credentials are stored (values never shown)
              update rollback           reinstall the version the last update replaced [--dry-run]
              stores audit              health-check every JSON store (queue/settings/watch/vault)
              stores repair             quarantine corrupt stores so they reload clean [--dry-run]

            flags:
              --json, -j                machine-readable output
              --dry-run, -n             mutating verbs report what they WOULD do, change nothing

            exit codes: 0 ok · 1 error · 2 check failed · 3 bad arguments
            """);
        return Ok;
    }

    private static int Bad(string message)
    {
        Out(message, err: true);
        return BadArgs;
    }

    private static int Emit(object? data, bool json, string text)
    {
        if (json) Out(JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true }));
        else if (!string.IsNullOrEmpty(text)) Out(text);
        return Ok;
    }

    private static void Out(string s, bool err = false)
    {
        if (err) Console.Error.WriteLine(s); else Console.WriteLine(s);
    }

    private static string AppVersion()
    {
        try
        {
            var asm = System.Reflection.Assembly.GetExecutingAssembly();
            return System.Diagnostics.FileVersionInfo.GetVersionInfo(asm.Location).ProductVersion
                   ?? asm.GetName().Version?.ToString() ?? "unknown";
        }
        catch { return "unknown"; }
    }
}
