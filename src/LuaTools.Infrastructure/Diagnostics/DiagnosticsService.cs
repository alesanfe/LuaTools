using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using LuaTools.Infrastructure.Downloads;
using LuaTools.Domain.Diagnostics;
using LuaTools.Domain.Downloads;

namespace LuaTools.Infrastructure.Diagnostics;

// ── OBS-002: exportable diagnostic package ──────────────────────────────────
// One zip with a JSON report + the tail of the structured log. Everything that
// leaves the machine passes through DiagnosticsSanitizer: no usernames in paths,
// no tokens/cookies/credentials, no private file contents — metadata only.

public sealed class DiagnosticsService
{
    private static readonly string[] SensitiveConfigFragments =
        ["key", "token", "secret", "password", "credential", "cookie", "auth"];

    private readonly SettingsService _settings;
    private readonly DownloadQueue? _queue;
    private readonly CompatibilityService? _compat;
    private readonly IFileSystem _fs;
    private readonly IClock _clock;
    private readonly IAppStrings _strings;
    private readonly string _logDir;
    private readonly bool _skipServiceProbes; // tests: never touch the network

    public DiagnosticsService(SettingsService settings, DownloadQueue? queue = null,
        CompatibilityService? compat = null, IFileSystem? fs = null, IClock? clock = null,
        IAppStrings? strings = null)
    {
        _settings = settings;
        _queue = queue;
        _compat = compat;
        _fs = fs ?? PhysicalFileSystem.Instance;
        _clock = clock ?? SystemClock.Instance;
        _strings = strings ?? NullAppStrings.Instance;
        _logDir = Path.Combine(Platform.AppData.Dir, "logs");
    }

    // Test hooks: fake log dir, no network probes.
    internal DiagnosticsService(SettingsService settings, string logDir, bool skipServiceProbes = true,
        IFileSystem? fs = null, IClock? clock = null, IAppStrings? strings = null)
        : this(settings, fs: fs, clock: clock, strings: strings)
    {
        _logDir = logDir;
        _skipServiceProbes = skipServiceProbes;
    }

    /// <summary>Collects the full report. Individual section failures degrade to an error note,
    /// never abort the export — a broken collector shouldn't block support diagnostics.</summary>
    public async Task<DiagnosticReport> CollectAsync(CancellationToken ct = default)
    {
        var env = CollectEnvironment();
        var versions = CollectVersions();
        var services = await CollectServiceHealthAsync(ct).ConfigureAwait(false);
        var config = CollectConfig();
        var errors = CollectRecentErrors();
        var caches = CollectCaches();
        var queue = CollectQueue();
        // OBS-003: refresh size gauges right before snapshotting so the report and metrics agree.
        Metrics.SetGauge("luavault.bytes", caches.LuaVaultBytes);
        Metrics.SetGauge("depotcache.bytes", caches.DepotCacheBytes);
        return new DiagnosticReport(_clock.UtcNow, env, versions, services, config,
            errors, caches, queue, Metrics.Current?.Snapshot(),
            CircuitBreakers.Current?.Snapshot(), CollectCompat());
    }

    /// <summary>Section names for the export preview — the user sees exactly what ships.</summary>
    public static IReadOnlyList<string> DescribeContents() =>
    [
        "environment — OS, architecture, CLR, free disk space (no user names)",
        "versions — GUI and BetterSteamTools DLL versions",
        "services — reachability of lua.tools / db / mirrors (status + latency only)",
        "config — non-sensitive settings snapshot",
        "recentErrors — last errors/warnings from the structured log",
        "caches — size and file counts only",
        "queue — download state counts (no URLs)",
        "metrics — local counters: cache hits, retries, download timings, failures",
        "circuits — per-host circuit breaker state (RES-003)",
        "compat — preflight findings vs compatibility.json (PORT-003)",
        "logtail.log — last 200 log lines, sanitized",
    ];

    /// <summary>
    /// LT-DIAG-003: the formal exclusion list — the counterpart of <see cref="DescribeContents"/>.
    /// "Never shipped" is a stronger guarantee than "not currently shipped": each entry names a
    /// thing support explicitly does NOT get, and it travels inside the bundle (inventory.txt)
    /// so the recipient can verify the boundary holds without trusting our intent.
    /// </summary>
    public static IReadOnlyList<string> DescribeExclusions() =>
    [
        "credentials — auth.dat, DPAPI secret blobs, saved passwords",
        "API keys — provider keys (settings fields matching key/token/secret/password/credential/cookie/auth are filtered out entirely)",
        "depot/decryption keys — never exported, never logged",
        "urls and titles — queue exports counts only; download URLs, paths and titles stay local",
        "file contents — payloads, save games, manifests, lua files (sizes and counts only)",
        "full logs — only the last 200 lines; older history stays local",
        "identities — user names in paths are scrubbed; machine/account names are never read",
        "registry — nothing is read from or written about the Windows registry",
        "other apps' data — only LuaTools' own stores are probed",
    ];

    public async Task ExportAsync(string zipPath, CancellationToken ct = default)
    {
        var report = await CollectAsync(ct).ConfigureAwait(false);
        using var fs = _fs.OpenFile(zipPath, FileMode.Create, FileAccess.Write, FileShare.None);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);

        var reportEntry = zip.CreateEntry("report.json");
        using (var s = reportEntry.Open())
        {
            await JsonSerializer.SerializeAsync(s, report,
                new JsonSerializerOptions { WriteIndented = true }, ct).ConfigureAwait(false);
        }

        var logEntry = zip.CreateEntry("logtail.log");
        using (var s = logEntry.Open())
        using (var w = new StreamWriter(s))
        {
            foreach (string line in ReadLogTail(200))
                await w.WriteLineAsync(DiagnosticsSanitizer.Scrub(line)).ConfigureAwait(false);
        }

        var inv = zip.CreateEntry("inventory.txt");
        using (var s = inv.Open())
        using (var w = new StreamWriter(s))
        {
            await w.WriteLineAsync("CONTENTS — what this bundle ships:").ConfigureAwait(false);
            foreach (string item in DescribeContents())
                await w.WriteLineAsync($"+ {item}").ConfigureAwait(false);
            await w.WriteLineAsync("").ConfigureAwait(false);
            await w.WriteLineAsync("EXCLUSIONS — what this bundle deliberately does NOT ship:").ConfigureAwait(false);
            foreach (string item in DescribeExclusions())
                await w.WriteLineAsync($"- {item}").ConfigureAwait(false);
        }
    }

    // ── Sections ─────────────────────────────────────────────────────

    private static DiagnosticEnvironment CollectEnvironment()
    {
        long? free = null;
        try { free = new DriveInfo(AppContext.BaseDirectory).AvailableFreeSpace; } catch { /* probe is best-effort — free space stays null */ }
        return new DiagnosticEnvironment(
            DiagnosticsSanitizer.Scrub(Environment.OSVersion.ToString()),
            Environment.Is64BitOperatingSystem ? "x64" : "x86",
            Environment.Version.ToString(),
            Environment.ProcessorCount,
            free,
            DiagnosticsSanitizer.Scrub(System.Globalization.CultureInfo.CurrentCulture.Name));
    }

    private static DiagnosticVersions CollectVersions()
    {
        string gui = "unknown";
        try
        {
            var asm = System.Reflection.Assembly.GetExecutingAssembly();
            gui = System.Diagnostics.FileVersionInfo.GetVersionInfo(asm.Location).ProductVersion
                  ?? asm.GetName().Version?.ToString() ?? "unknown";
        }
        catch { /* version probe is best-effort — falls back to "unknown" */ }
        string dll = "not-loaded";
        try
        {
            dll = AppDomain.CurrentDomain.GetAssemblies()
                .FirstOrDefault(a => a.GetName().Name is "BetterSteamTools" or "OpenSteamTools")
                ?.GetName().Version?.ToString() ?? "not-loaded";
        }
        catch { /* BetterSteamTools may not be loaded */ }
        return new DiagnosticVersions(gui, dll);
    }

    /// <summary>PORT-003: preflight findings as "SEVERITY code — localized text" lines.</summary>
    private IReadOnlyList<string>? CollectCompat()
    {
        if (_compat is null) return null;
        try
        {
            var findings = _compat.Preflight();
            return findings.Count == 0
                ? ["ok — all compatibility checks pass"]
                : findings.Select(f => $"{f.Severity.ToString().ToUpperInvariant()} {f.Code} — " +
                                       DiagnosticsSanitizer.Scrub(CompatFindingText.Localize(f, _strings)))
                          .ToList();
        }
        catch (Exception ex) { return [$"collector error: {ex.GetType().Name}"]; }
    }

    /// <summary>HEAD/GET probes to the service endpoints — status + latency only, never bodies.</summary>
    private async Task<IReadOnlyDictionary<string, string>> CollectServiceHealthAsync(CancellationToken ct)
    {
        if (_skipServiceProbes)
            return new Dictionary<string, string>(StringComparer.Ordinal) { ["api"] = "skipped", ["db"] = "skipped", ["manifest"] = "skipped" };
        var endpoints = new (string Name, string Url)[]
        {
            ("api", AppConfig.ApiBaseUrl),
            ("db", AppConfig.SupabaseUrl),
            ("manifest", AppConfig.ManifestBackendUrl),
            ("manifestMirror", "https://manifest.luastools.xyz"),
        };
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, url) in endpoints)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                // The manifest backend is the lone http:// endpoint (SEC-001 server side pending);
                // probing it needs the plain client, everything else goes through CreateSecure.
                using var http = url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                    ? AppHttp.CreateSecure(TimeSpan.FromSeconds(8))
                    : AppHttp.Create(TimeSpan.FromSeconds(8));
                using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct)
                    .ConfigureAwait(false);
                sw.Stop();
                result[name] = $"{(int)resp.StatusCode} in {sw.ElapsedMilliseconds}ms";
            }
            catch (Exception ex)
            {
                result[name] = $"unreachable ({ex.GetType().Name})";
            }
        }
        return result;
    }

    /// <summary>Non-sensitive settings only. Anything whose name smells like a secret is excluded
    /// by the fragment filter — belt-and-suspenders with the DPAPI store keeping real keys out.</summary>
    private IReadOnlyDictionary<string, object?> CollectConfig()
    {
        var map = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var prop in typeof(SettingsService).GetProperties())
        {
            if (SensitiveConfigFragments.Any(f =>
                    prop.Name.Contains(f, StringComparison.OrdinalIgnoreCase)))
                continue;
            if (prop.GetIndexParameters().Length > 0) continue;
            try
            {
                var v = prop.GetValue(_settings);
                map[prop.Name] = v switch
                {
                    string s => DiagnosticsSanitizer.Scrub(s),
                    null or string or bool or int or long or double or DateTime => v,
                    _ => $"({v.GetType().Name})",
                };
            }
            catch { map[prop.Name] = "(unreadable)"; }
        }
        return map;
    }

    /// <summary>Last errors/warnings from the structured log — already field-structured, but each
    /// line still passes through the sanitizer for paths/usernames.</summary>
    private IReadOnlyList<string> CollectRecentErrors() =>
        ReadLogTail(200)
            .Where(l => l.Contains("\"lvl\":\"ERR\"", StringComparison.Ordinal)
                     || l.Contains("\"lvl\":\"WAR\"", StringComparison.Ordinal))
            .TakeLast(50)
            .Select(DiagnosticsSanitizer.Scrub)
            .ToList();

    private DiagnosticCaches CollectCaches()
    {
        string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LuaTools");
        (long bytes, int files) LuaVault = DirStats(Path.Combine(root, "LuaVault"));
        (long bytes, int files) depot = DirStats(Path.Combine(root, "DepotCache"));
        return new DiagnosticCaches(LuaVault.bytes, LuaVault.files, depot.bytes, depot.files);

        (long, int) DirStats(string dir)
        {
            try
            {
                if (!_fs.DirectoryExists(dir)) return (0, 0);
                var files = _fs.EnumerateFiles(dir, "*", recursive: true).ToList();
                return (files.Sum(f => _fs.GetFileLength(f)), files.Count);
            }
            catch { return (0, 0); }
        }
    }

    private DiagnosticQueue CollectQueue()
    {
        if (_queue is null)
            return new DiagnosticQueue(0, 0, 0, 0, 0, 0, 0);
        var items = _queue.Items.ToList();
        return new DiagnosticQueue(
            items.Count,
            items.Count(i => i.Status == DownloadStatus.Queued),
            items.Count(i => i.Status is DownloadStatus.Downloading or DownloadStatus.Installing
                or DownloadStatus.Verifying or DownloadStatus.AwaitingConfirmation),
            items.Count(i => i.Status == DownloadStatus.Paused),
            items.Count(i => i.Status == DownloadStatus.Completed),
            items.Count(i => i.Status == DownloadStatus.Failed),
            items.Count(i => i.Status == DownloadStatus.Cancelled));
    }

    private IEnumerable<string> ReadLogTail(int maxLines)
    {
        try
        {
            if (!_fs.DirectoryExists(_logDir)) yield break;
            var file = _fs.EnumerateFiles(_logDir, "luatools-*.log")
                .OrderByDescending(f => f, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
            if (file is null) yield break;
            // FileShare.ReadWrite: the logger keeps it open.
            var lines = new Queue<string>(maxLines);
            using var reader = new StreamReader(_fs.OpenFile(file, FileMode.Open,
                FileAccess.Read, FileShare.ReadWrite));
            while (reader.ReadLine() is { } line)
            {
                lines.Enqueue(line);
                if (lines.Count > maxLines) lines.Dequeue();
            }
            foreach (var l in lines) yield return l;
        }
        finally { /* iterator-block requires the try/finally shape; nothing to release beyond reader */ }
    }
}
