using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LuaTools.Domain;
using LuaTools.Domain.Depots;
using LuaTools.Domain.Downloads;
using LuaTools.Infrastructure.Downloads.DepotKeys;
using LuaTools.Infrastructure.Security;
using Microsoft.Extensions.Logging;

namespace LuaTools.Infrastructure.Downloads;

public partial class DepotDownloaderService(
    GithubProxy gh,
    SteamService steam,
    AuthService auth,
    CacheService cache,
    ILogger<DepotDownloaderService> log,
    IClock? clock = null,
    IFileSystem? fs = null,
    DepotKeyResolver? keyResolver = null,
    ToolVersionPins? pins = null)
{
    private readonly IClock _clock = clock ?? SystemClock.Instance;
    private readonly IFileSystem _fs = fs ?? PhysicalFileSystem.Instance;
    private readonly ToolVersionPins _pins = pins ?? ToolVersionPins.Empty;

    /// <summary>The LT-KEYS-002 chain. DI injects the registered providers; a manually built
    /// service (tests, static call sites) gets the same default chain here.</summary>
    private readonly DepotKeyResolver _keyResolver = keyResolver
        ?? new DepotKeyResolver(
        [
            new LuaDepotKeyProvider(steam, fs ?? PhysicalFileSystem.Instance),
            new ConfigVdfDepotKeyProvider(steam, fs: fs ?? PhysicalFileSystem.Instance),
        ]);

    /// <summary>Port fallback for the static helpers (public surface called without an instance).</summary>
    private static readonly IFileSystem StaticFs = PhysicalFileSystem.Instance;

    /// <summary>
    /// Whether missing manifests can be fetched from the API. Guests can still download depots whose
    /// manifest Steam already has — they just can't pull new ones. Checked locally so the picker never
    /// needs a request to decide what to grey out.
    /// </summary>
    public bool CanFetchManifests => !auth.IsGuest;

    private static readonly string ToolDir = Path.Combine(Platform.AppData.Dir, "depotdownloader");

    private static string ExePath => Path.Combine(ToolDir, "DepotDownloaderMod.exe");

    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    /// <summary>Kill the child if it produces no output for this long — it's prompting or wedged.</summary>
    private static readonly TimeSpan SilenceTimeout = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Chunks fetched concurrently per depot (the tool's <c>-max-downloads</c>). This is the main
    /// throughput knob and the tool's own README points at it: "Try increasing -max-downloads to
    /// saturate the network more."
    /// </summary>
    /// <remarks>
    /// Raised from the tool's default of 8, which does not saturate a fast connection. The value feeds
    /// <c>MaxDegreeOfParallelism</c> over both the file loop and the chunk queue, and requests are
    /// round-robined across Steam's real CDN server list, so this is spread over several hosts rather
    /// than hammering one. Memory cost is bounded — each in-flight chunk rents roughly its uncompressed
    /// size (about 1 MB) from an ArrayPool.
    ///
    /// <para>Beyond some point the limit stops being the network: SteamKit2 decompresses chunks in
    /// managed code, so on a very fast link CPU becomes the ceiling and raising this further buys
    /// nothing. If downloads ever look CPU-bound or the CDN starts refusing connections, this is the
    /// first number to turn back down.</para>
    /// </remarks>
    private const int MaxChunkDownloads = 32;

    private readonly SemaphoreSlim _toolGate = new(1, 1);
    private readonly SemaphoreSlim _runGate = new(1, 1);

    /// <summary>
    /// Map one stdout line to a phase, or null when it says nothing about phase.
    /// </summary>
    /// <remarks>
    /// These are printed PER FILE, so a large depot emits thousands. The caller reports only on change.
    /// Order matters: "Downloading depot N manifest" has to be tested before the bare
    /// "Downloading depot N", or every manifest fetch would read as the download starting.
    /// </remarks>
    private const string PreAllocatingPrefix = "Pre-allocating ";

    private static DepotPhase? PhaseOf(string line) => line switch
    {
        _ when line.StartsWith(PreAllocatingPrefix, StringComparison.Ordinal) => DepotPhase.PreAllocating,
        _ when line.StartsWith("Validating ", StringComparison.Ordinal) => DepotPhase.Validating,
        _ when line.StartsWith("Downloading depot ", StringComparison.Ordinal)
               && line.EndsWith(" manifest", StringComparison.Ordinal) => DepotPhase.Manifest,
        _ when line.StartsWith("Downloading depot ", StringComparison.Ordinal) => DepotPhase.Downloading,
        _ => null,
    };

    /// <summary>Matches the tool's per-file progress line, e.g. " 42.17% game/data.pak".</summary>
    [GeneratedRegex(@"^\s*(?<pct>[0-9]+(?:\.[0-9]+)?)%\s+(?<file>.+)$", RegexOptions.None, 500)]
    private static partial Regex ProgressRegex();

    // ── Tool acquisition ─────────────────────────────────────────────

    /// <summary>How long an up-to-date check is trusted before we ask GitHub again.</summary>
    /// <remarks>Matches the re-pack workflow's own poll interval; checking more often can't find
    /// anything newer. Also keeps a 10-depot game from making 10 API calls, since RunAsync calls this
    /// once per depot.</remarks>
    private static readonly TimeSpan ToolCheckInterval = TimeSpan.FromHours(6);

    private bool CheckedRecently(long lastMs) =>
        lastMs > 0 && _clock.UtcNow.ToUnixTimeMilliseconds() - lastMs < (long)ToolCheckInterval.TotalMilliseconds;

    /// <summary>
    /// Ensure the tool is on disk and reasonably current. Null only if it couldn't be obtained at all.
    /// </summary>
    /// <remarks>
    /// This used to be a bare <c>File.Exists</c>, which pinned whoever downloaded once to that build
    /// forever. The re-pack repo now republishes on every upstream release, so the installed release tag
    /// is recorded and re-checked at most every <see cref="ToolCheckInterval"/>.
    ///
    /// <para><b>A failed check never disables a working tool.</b> Every failure path below falls back to
    /// an existing <c>ExePath</c>, so an offline user who already has the tool keeps downloading depots
    /// exactly as before. Returning null is reserved for "there is no usable tool at all".</para>
    /// </remarks>
    public async Task<string?> EnsureToolAsync(IProgress<DownloadProgress>? progress, CancellationToken ct = default)
    {
        if (_fs.FileExists(ExePath) && CheckedRecently(cache.DepotDownloaderCheckedAtMs)) return ExePath;

        await _toolGate.WaitAsync(ct).ConfigureAwait(false);
        bool have = false;
        try
        {
            have = _fs.FileExists(ExePath);
            if (have && CheckedRecently(cache.DepotDownloaderCheckedAtMs)) return ExePath; // won the race

            var found = await ResolveLatestReleaseAsync(ct).ConfigureAwait(false);
            if (found is null)
            {
                if (have) RecordToolCheckAttempt();
                return have ? ExePath : null;
            }
            var (release, asset) = found.Value;

            // Already on the published build: record that we looked and skip the ~37 MB download.
            if (have && !string.IsNullOrEmpty(release.TagName)
                     && string.Equals(release.TagName, cache.DepotDownloaderVersion, StringComparison.Ordinal))
            {
                cache.DepotDownloaderCheckedAtMs = _clock.UtcNow.ToUnixTimeMilliseconds();
                return ExePath;
            }

            string? zipSha = await DownloadAndInstallToolAsync(asset, have, progress, ct).ConfigureAwait(false);
            if (zipSha is null) return have ? ExePath : null;

            RecordToolInstall(release, asset, zipSha);
            return ExePath;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            log.LogDebug(ex, "Obtaining DepotDownloader failed");
            // Same backoff as the explicit failure paths: a throwing check must not be retried per depot.
            if (have) cache.DepotDownloaderCheckedAtMs = _clock.UtcNow.ToUnixTimeMilliseconds();
            return have ? ExePath : null;
        }
        finally { _toolGate.Release(); }
    }

    /// <summary>DepotDownloader ships fixed asset names — the framework build is the first .zip
    /// the API lists, so it is the name the release flow has always installed.</summary>
    private const string DepotDownloaderAssetName = "DepotDownloader-framework.zip";

    /// <summary>The latest GitHub release and its distributable .zip asset, or null when GitHub can't tell us.</summary>
    /// <remarks>
    /// Three rungs, cheapest first: (1) releases.atom answers "what is the newest tag" with no REST
    /// call and no rate budget — when that tag is the installed one, nothing else is fetched;
    /// (2) the conditional REST call (ETag-cached, repeats are free) supplies the asset list AND the
    /// sha256 digest that verifies whatever mirror serves the 37 MB zip; (3) with the API fully
    /// unreachable — github.com down AND every api mirror down — the atom tag plus DepotDownloader's
    /// fixed asset name still resolves ".../releases/latest/download/&lt;name&gt;" with zero API calls.
    /// Rung 3 installs without a digest check (documented in the provenance URL it records), which is
    /// only acceptable because no tool at all is the alternative in a fully api-blocked region.
    /// </remarks>
    private async Task<(GithubRelease Release, GithubAsset Asset)?> ResolveLatestReleaseAsync(CancellationToken ct)
    {
        bool have = _fs.FileExists(ExePath);
        string? pin = _pins.GetPin("depotdownloader");
        if (pin is not null)
        {
            // SUP-003: a pin is a promise — when it's already installed there is nothing to
            // resolve, and an unfetchable pin must NOT silently fall back to "latest".
            if (have && string.Equals(pin, cache.DepotDownloaderVersion, StringComparison.Ordinal))
                return null;
            var pinned = await FetchReleaseApiAsync(
                ToolVersionPins.ReleaseApiUrl(AppConfig.DepotDownloaderRepo, pin), ct)
                .ConfigureAwait(false);
            return pinned;
        }

        var latestTag = await gh.LatestTagAsync(AppConfig.DepotDownloaderRepo, ct).ConfigureAwait(false);
        if (have && !string.IsNullOrEmpty(cache.DepotDownloaderVersion)
                && latestTag is not null
                && string.Equals(latestTag, cache.DepotDownloaderVersion, StringComparison.Ordinal))
            return null; // already current — caller treats null-with-tool as "keep existing"

        var viaApi = await FetchReleaseApiAsync(
            $"https://api.github.com/repos/{AppConfig.DepotDownloaderRepo}/releases/latest", ct)
            .ConfigureAwait(false);
        if (viaApi is { } v) return v;

        if (latestTag is not { } tag) return null; // atom failed AND api failed → nothing reliable to name
        Metrics.Increment("depotdl.stable_url_fallback");
        var asset = new GithubAsset
        {
            Name = DepotDownloaderAssetName,
            DownloadUrl = $"https://github.com/{AppConfig.DepotDownloaderRepo}/releases/latest/download/{DepotDownloaderAssetName}",
        };
        return (new GithubRelease { TagName = tag, Assets = [asset] }, asset);
    }

    /// <summary>Conditional (etag) GET on a release endpoint — the digest-bearing asset list.</summary>
    private async Task<(GithubRelease Release, GithubAsset Asset)?> FetchReleaseApiAsync(string url, CancellationToken ct)
    {
        using var res = await gh.SendAsync(url, ct).ConfigureAwait(false);
        if (res is null || !res.IsSuccessStatusCode)
        {
            log.LogDebug("DepotDownloader release lookup failed: {Status}", res?.StatusCode);
            return null;
        }

        var release = JsonSerializer.Deserialize<GithubRelease>(await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false), JsonOpts);
        var asset = release?.Assets.FirstOrDefault(a => a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));
        if (asset is null)
        {
            log.LogDebug("DepotDownloader release has no .zip asset");
            return null;
        }

        return (release!, asset);
    }

    /// <summary>
    /// Download the tool package with automatic retries. A transient network failure doesn't take
    /// down the whole update process.
    /// </summary>
    private async Task DownloadReleaseWithRetryAsync(
        string url, string destination, IProgress<double?>? progress, CancellationToken ct,
        int maxRetries = 4)
    {
        Exception? lastException = null;

        for (int attempt = 1; attempt <= maxRetries; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                // Drop any partial file before a new attempt so an incomplete zip can't be
                // mistaken for a valid download.
                if (attempt > 1)
                {
                    try { if (_fs.FileExists(destination)) _fs.DeleteFile(destination); }
                    catch (Exception cleanupEx)
                    {
                        log.LogDebug(cleanupEx,
                            "Could not remove partial download before attempt {Attempt}", attempt);
                    }
                }

                log.LogDebug("DepotDownloader download: attempt {Attempt}/{MaxRetries}",
                    attempt, maxRetries);
                await gh.DownloadAsync(url, destination, progress, ct).ConfigureAwait(false);

                if (!_fs.FileExists(destination))
                    throw new IOException("Download finished without producing the expected file.");
                long length = new FileInfo(destination).Length;
                if (length <= 0)
                    throw new IOException("The server returned an empty file.");

                log.LogDebug("DepotDownloader download finished on attempt {Attempt}: {Size} bytes",
                    attempt, length);
                return;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                lastException = ex;
                log.LogWarning(ex,
                    "DepotDownloader download failed on attempt {Attempt}/{MaxRetries}: {Message}",
                    attempt, maxRetries, ex.Message);
                if (attempt >= maxRetries) break;

                await Task.Delay(2000 * (1 << (attempt - 1)), ct).ConfigureAwait(false); // 2s, 4s, 8s…
            }
        }

        throw new HttpRequestException(
            "Could not download DepotDownloader after several attempts.", lastException);
    }

    /// <summary>
    /// Download the release zip, verify it against the published digest, and extract it over the tool
    /// dir. Returns the zip's hash once <see cref="ExePath"/> is in place, or null when the install
    /// can't be trusted — the caller then falls back to any existing tool.
    /// </summary>
    private async Task<string?> DownloadAndInstallToolAsync(
        GithubAsset asset, bool have, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        _fs.CreateDirectory(ToolDir);
        string zipPath = Path.Combine(ToolDir, "depotdownloader.zip");
        // GithubProxy only reports a 0..1 fraction; the release tells us the real size, so convert
        // here rather than making the caller show a meaningless "45 of 100".
        var sink = progress is null ? null : new ProgressRelay<double?>(f =>
            progress.Report(new DownloadProgress(
                (long)((f ?? 0) * asset.Size), asset.Size > 0 ? asset.Size : null)));
        await DownloadReleaseWithRetryAsync(asset.DownloadUrl, zipPath, sink, ct).ConfigureAwait(false);

        // Verify before extracting over a working install: this is an executable we then run, and
        // both UnlockerService and PluginInstallerService check the same way.
        if (!AssetHash.Matches(zipPath, asset.Digest))
        {
            log.LogDebug("DepotDownloader asset digest mismatch; keeping the existing tool");
            try { _fs.DeleteFile(zipPath); } catch { /* stale download cleanup is best-effort */ }
            if (have) RecordToolCheckAttempt(); // don't re-download a bad asset on the very next depot
            return null;
        }

        string zipSha = AssetHash.OfFile(zipPath);

        // Extract the WHOLE zip: the exe needs SteamKit2.dll and friends beside it.
        await SafeExtractor.ExtractArchiveStagedAsync(zipPath, ToolDir, ct: ct).ConfigureAwait(false);
        try { _fs.DeleteFile(zipPath); } catch { /* leftover zip is harmless */ }

        if (!_fs.FileExists(ExePath))
        {
            if (have) RecordToolCheckAttempt();
            return null;
        }

        return zipSha;
    }

    /// <summary>Stamp the installed release tag and write the tool's provenance record.</summary>
    private void RecordToolInstall(GithubRelease release, GithubAsset asset, string zipSha)
    {
        cache.DepotDownloaderVersion = release.TagName;
        cache.DepotDownloaderCheckedAtMs = _clock.UtcNow.ToUnixTimeMilliseconds();
        ToolProvenanceStore.Write(ToolDir, new ToolProvenance(
            "DepotDownloaderMod", asset.DownloadUrl, release.TagName, zipSha,
            ToolProvenanceStore.SignatureOf(ToolDir, "DepotDownloaderMod.exe").ToString(),
            _clock.UtcNow, ExeSha256: FileHash.Sha256(ExePath)));
    }

    // A failed lookup still counts as "we looked". Without this the throttle only advances on
    // success, and since RunAsync calls this once PER DEPOT, an offline 10-depot game would make
    // ten lookups — each walking every GithubProxy mirror — where the old File.Exists check made
    // none. Backing off costs at most one interval of update latency.
    private void RecordToolCheckAttempt() =>
        cache.DepotDownloaderCheckedAtMs = _clock.UtcNow.ToUnixTimeMilliseconds();

    // ── Input sourcing ───────────────────────────────────────────────

    /// <summary>
    /// Depot-id to decryption key for an app, resolved through the LT-KEYS-002 provider chain
    /// (installed lua first, then Steam's own config.vdf — first value wins per depot id).
    /// </summary>
    public IReadOnlyDictionary<long, string> ResolveKeys(long appId) =>
        _keyResolver.Resolve(appId).Keys;

    /// <summary>
    /// LT-DL-TOKEN-001: the PICS access token the installed lua carries for this app, or null.
    /// Same source the kernel reads (addtoken in config/stplug-in/&lt;appid&gt;.lua), same semantics:
    /// injected into product-info requests for apps whose metadata anonymous PICS won't serve.
    /// Only kernel-valid tokens surface — LuaAppliableParser already filtered the dead lines.
    /// </summary>
    public ulong? ResolveAppToken(long appId) =>
        LuaAppTokenResolver.Resolve(_fs, steam.StPlugInDir, appId);

    /// <summary>Access-denied signatures in the mod's output, from its source
    /// (ContentDownloader.cs / Steam3Session.cs): the depot or app isn't visible to anonymous
    /// PICS — precisely the failure the lua's app token exists to fix. Exact substrings pinned
    /// by the upstream messages; a reworded upstream release should update these together.
    /// </summary>
    public static bool IsAccessDeniedLine(string line) =>
        line.Contains("is not available from this account", StringComparison.Ordinal)
        || line.Contains("Insufficient privileges", StringComparison.Ordinal);

    /// <summary>
    /// Same resolution with the audit trail attached: which source supplied which keys, which were
    /// unavailable/disabled/malformed. Diagnostics never carry key material.
    /// </summary>
    public DepotKeyResult ResolveKeysDetailed(long appId) => _keyResolver.Resolve(appId);

    /// <summary>
    /// The depotcache path for a depot at a given manifest version, or null when Steam doesn't have it.
    /// A game added with "Auto Update Apps" on has its pins commented out and its manifests skipped, so
    /// this is genuinely absent for many installs — callers must check BEFORE queueing, not mid-run.
    /// </summary>
    public string? ResolveManifestPath(long depotId, string manifestId)
    {
        if (CachedManifestPath(depotId, manifestId) is not { } path) return null;

        // Existence is not enough. A half-written or truncated file (a killed download, a full disk)
        // stays on disk under the right name and would be handed to the downloader, which fails on it
        // with a raw parse error. Requiring the file to parse AND to declare the depot and gid its name
        // claims turns that into a clean cache miss, which the fetch path then repairs.
        return ManifestFile.Matches(path, depotId, manifestId) ? path : null;
    }

    /// <summary>
    /// The name a depot's manifest has in depotcache, whether or not it is there.
    /// </summary>
    /// <remarks>
    /// Prefers the real depotcache, then falls back to a file left in the old, wrong
    /// <c>config\depotcache</c> (see <c>SteamService.DepotCacheDir</c>). The fallback is a read
    /// convenience only — it keeps existing installs from re-fetching thousands of manifests at once —
    /// so a hit there is still a real file the caller can hand to the downloader. Writes always go to
    /// the real folder, which is the only one Steam itself reads.
    /// </remarks>
    private string? CachedManifestPath(long depotId, string manifestId)
    {
        string name = $"{depotId}_{manifestId}.manifest";

        if (steam.DepotCacheDir is not { } dir) return null;
        string path = Path.Combine(dir, name);
        if (_fs.FileExists(path)) return path;

        if (steam.LegacyDepotCacheDir is { } legacyDir)
        {
            string legacy = Path.Combine(legacyDir, name);
            if (_fs.FileExists(legacy)) return legacy;
        }

        return path; // nothing on disk: name the real location, so callers report/fetch the right path
    }

    /// <summary>
    /// Delete a cached manifest that failed validation, so a re-fetch can actually replace it.
    /// </summary>
    /// <remarks>
    /// Mandatory before re-fetching, not a tidy-up: <c>LuaInstaller.InstallManifestFile</c> SKIPS a
    /// destination that already exists (deliberately, since the name is content-addressed and Steam may
    /// hold the file open). So a corrupt entry would survive the fetch, be handed back, and fail again
    /// on every attempt — the download could never recover on its own.
    /// </remarks>
    public bool DiscardCachedManifest(long depotId, string manifestId)
    {
        if (CachedManifestPath(depotId, manifestId) is not { } path) return false;
        try
        {
            if (!_fs.FileExists(path)) return false;
            _fs.DeleteFile(path);
            log.LogDebug("Discarded unreadable cached manifest {Path}", path);
            return true;
        }
        catch (Exception ex)
        {
            log.LogDebug(ex, "Could not discard cached manifest {Path}", path);
            return false; // Steam holding it open; the fetch below will fail loudly rather than silently
        }
    }

    /// <summary>Free bytes on the volume that will hold <paramref name="path"/>, or null if unknown.</summary>
    /// <remarks>
    /// Shared by the depot picker (which warns before you commit) and the job's own pre-check (which
    /// refuses before a byte is allocated). One implementation so the two can never disagree.
    /// </remarks>
    public static long? FreeSpaceFor(string path)
    {
        try
        {
            string? root = Path.GetPathRoot(Path.GetFullPath(path));
            return root is null ? null : new DriveInfo(root).AvailableFreeSpace;
        }
        catch { return null; } // unmapped/UNC path: let the download try and fail on its own terms
    }

    /// <summary>The volume label a path lives on ("C:\"), for display. Empty when it can't be resolved.</summary>
    public static string DriveOf(string path)
    {
        try { return Path.GetPathRoot(Path.GetFullPath(path)) ?? ""; }
        catch { return ""; }
    }

    /// <summary>
    /// Write the <c>depotID;hexKey</c> file the -depotkeys flag expects. Staged under the shared downloads
    /// staging folder so SweepStale() reclaims it if we crash before deleting it.
    /// </summary>
    /// <remarks>The caller MUST delete this when the run finishes — it contains decryption keys.</remarks>
    public string WriteKeysFile(IReadOnlyDictionary<long, string> keys)
    {
        _fs.CreateDirectory(HttpFileDownloader.StagingFolder);
        string path = Path.Combine(HttpFileDownloader.StagingFolder, $"depotkeys_{Guid.NewGuid():N}.txt");

        var sb = new StringBuilder();
        foreach (var (id, key) in keys) sb.Append(id).Append(';').Append(key).Append('\n');
        _fs.WriteAllText(path, sb.ToString());
        return path;
    }

    // ── Process invocation ───────────────────────────────────────────

    /// <summary>
    /// Download one depot. <paramref name="depotFraction"/> reports 0..1 for THIS depot; the caller
    /// aggregates across depots. Serialized app-wide (see class remarks).
    /// </summary>
    public async Task<DepotRunResult> RunAsync(
        long appId, DepotSelection sel, string keysFile, string outDir, bool validate,
        IProgress<double>? depotFraction, CancellationToken ct, IProgress<DepotPhase>? phase = null,
        IProgress<string>? createdFile = null, ulong? appToken = null)
    {
        string? exe = await EnsureToolAsync(null, ct).ConfigureAwait(false);
        if (exe is null) return new DepotRunResult(false, "tool");
        // SUP-003: the tool dir is ours alone — a binary that no longer matches the install
        // record was substituted by something else, and running it would be code execution.
        if (ToolProvenanceStore.VerifyManagedExe(exe) == ToolVerification.Mismatch)
        {
            log.LogWarning("DepotDownloader binary no longer matches its install record — refusing to run it");
            return new DepotRunResult(false, "the depot downloader on disk was replaced after install (hash mismatch)");
        }

        await _runGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            _fs.CreateDirectory(outDir);

            // LT-DL-TOKEN-001: two attempts at most. The first runs exactly as it always has —
            // anonymous, no token — so nothing that works today can regress. Only when the tool
            // itself reports the access failure (PICS won't serve this app to anonymous) AND the
            // installed lua carries a kernel-valid token do we retry once with -apptoken, the
            // mod's documented flag for the same injection BST's kernel does in-process.
            for (int attempt = 0; attempt < 2; attempt++)
            {
                bool withToken = attempt == 1;
                var result = await RunDepotAttemptAsync(
                    exe, appId, sel, keysFile, outDir, validate, withToken ? appToken : null,
                    depotFraction, phase, createdFile, ct).ConfigureAwait(false);

                if (result.Outcome == DepotAttemptOutcome.Success)
                {
                    depotFraction?.Report(1d);
                    return new DepotRunResult(true, null);
                }
                if (result.Outcome == DepotAttemptOutcome.AccessDenied && !withToken && appToken.HasValue)
                {
                    log.LogInformation(
                        "Depot {Depot} invisible to anonymous PICS — retrying once with the lua's app token",
                        sel.DepotId);
                    validate = true; // the retry must not trust whatever the failed attempt left
                    continue;
                }
                return result.Failure ?? new DepotRunResult(false, "unknown");
            }
            return new DepotRunResult(false, "unreachable — the loop always returns");
        }
        finally { _runGate.Release(); }
    }

    /// <summary>One external-tool attempt. Interprets the exit into a tri-state outcome so the
    /// caller can tell "failed because anonymous can't see this app" (retryable with the lua's
    /// token) apart from every other failure (terminal).</summary>
    private async Task<DepotAttemptResult> RunDepotAttemptAsync(
        string exe, long appId, DepotSelection sel, string keysFile, string outDir, bool validate,
        ulong? appToken, IProgress<double>? depotFraction, IProgress<DepotPhase>? phase,
        IProgress<string>? createdFile, CancellationToken ct)
    {
        var psi = BuildDepotStartInfo(exe, appId, sel, keysFile, outDir, validate, appToken);

        using var proc = Process.Start(psi);
        if (proc is null) return new DepotAttemptResult(DepotAttemptOutcome.Failure, new DepotRunResult(false, "spawn"));

        long lastOutput = _clock.UtcNow.Ticks;
        string? lastError = null;
        string? lastLine = null;
        bool accessDenied = false;

        DepotPhase? lastPhase = null;
        proc.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            Interlocked.Exchange(ref lastOutput, _clock.UtcNow.Ticks);
            // Access-denied signatures from the mod's source (ContentDownloader.cs): the depot
            // isn't visible to anonymous PICS — precisely what the token fixes.
            if (IsAccessDeniedLine(e.Data)) accessDenied = true;
            HandleDepotOutputLine(e.Data, depotFraction, phase, createdFile, ref lastPhase, ref lastLine);
        };
        proc.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            Interlocked.Exchange(ref lastOutput, _clock.UtcNow.Ticks);
            lastError = e.Data;
        };
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        bool timedOut = await AwaitDepotExitAsync(proc, () => Interlocked.Read(ref lastOutput), ct).ConfigureAwait(false);

        if (timedOut) return new DepotAttemptResult(DepotAttemptOutcome.Failure, new DepotRunResult(false, "timeout"));
        if (proc.ExitCode != 0)
        {
            // The failure detail is captured EITHER way: access-denied decides the retry, but when
            // the retry itself is denied the user still deserves the real error, not "unknown".
            var failure = ResolveExitFailure(proc, sel.DepotId, lastError, lastLine);
            return new DepotAttemptResult(
                accessDenied ? DepotAttemptOutcome.AccessDenied : DepotAttemptOutcome.Failure, failure);
        }
        return new DepotAttemptResult(DepotAttemptOutcome.Success, null);
    }

    /// <summary>Tri-state result of one external-tool attempt.</summary>
    private sealed record DepotAttemptResult(DepotAttemptOutcome Outcome, DepotRunResult? Failure);

    private enum DepotAttemptOutcome { Success, Failure, AccessDenied }

    /// <summary>
    /// The command line for one depot run: <paramref name="exe"/> plus the full
    /// -app/-depot/-manifest/-dir argument set.
    /// </summary>
    private static ProcessStartInfo BuildDepotStartInfo(
        string exe, long appId, DepotSelection sel, string keysFile, string outDir, bool validate,
        ulong? appToken = null)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = ToolDir,
        };
        // ArgumentList quotes each value itself, so paths with spaces need no manual escaping.
        // Deliberately NO -username/-qr (would prompt) and NO -loginid (ignored when anonymous).
        // Both resolved by the run loop before we get here: the id from the owning app for a shared
        // depot, the path from depotcache (or fetched into it).
        string manifestId = sel.ManifestId
            ?? throw new InvalidOperationException("depot selection carried no manifest id");
        string manifestPath = sel.ManifestPath
            ?? throw new InvalidOperationException("depot selection carried no manifest path");

        foreach (string a in new[]
        {
            "-app", appId.ToString(CultureInfo.InvariantCulture),
            "-depot", sel.DepotId.ToString(CultureInfo.InvariantCulture),
            "-manifest", manifestId,
            "-depotkeys", keysFile,
            "-manifestfile", manifestPath,
            "-dir", outDir,
            "-max-downloads", MaxChunkDownloads.ToString(),
        }) psi.ArgumentList.Add(a);

        // LT-DL-TOKEN-001: only present on the access-denied retry — the mod applies it as
        // PICSRequest.AccessToken, the same injection Hooks_NetPacket performs in the client.
        if (appToken is { } token)
        {
            psi.ArgumentList.Add("-apptoken");
            psi.ArgumentList.Add(token.ToString(CultureInfo.InvariantCulture));
        }

        // Mandatory on a resume: without it the tool short-circuits and reports success over a
        // partially-written file. See class remarks.
        if (validate) psi.ArgumentList.Add("-validate");

        return psi;
    }

    /// <summary>
    /// Handle one stdout line: per-file progress, the created-file record a cancel is allowed to
    /// delete, phase changes, and the trailing "last real line" that explains a non-zero exit.
    /// </summary>
    private static void HandleDepotOutputLine(
        string data, IProgress<double>? depotFraction, IProgress<DepotPhase>? phase,
        IProgress<string>? createdFile, ref DepotPhase? lastPhase, ref string? lastLine)
    {
        var m = ProgressRegex().Match(data);
        if (m.Success && double.TryParse(m.Groups["pct"].Value, NumberStyles.Float,
                CultureInfo.InvariantCulture, out double pct))
        {
            // A progress line IS the download phase; chunks are moving by definition.
            if (lastPhase != DepotPhase.Downloading)
            {
                lastPhase = DepotPhase.Downloading;
                phase?.Report(DepotPhase.Downloading);
            }
            depotFraction?.Report(Math.Clamp(pct / 100d, 0d, 1d));
            return;
        }

        string trimmed = data.Trim();

        // "Pre-allocating X" is printed ONLY when X did not already exist, so it is exactly the
        // set of files this run created — which is what a cancel is allowed to delete. Anything
        // the user already had is reported as "Validating" instead and is never recorded.
        if (createdFile is not null
            && trimmed.StartsWith(PreAllocatingPrefix, StringComparison.Ordinal))
        {
            string path = trimmed[PreAllocatingPrefix.Length..].Trim();
            if (path.Length > 0) createdFile.Report(path);
        }

        // Only on CHANGE: these are per-file, so a big depot would otherwise emit thousands.
        if (PhaseOf(trimmed) is { } p && p != lastPhase)
        {
            lastPhase = p;
            phase?.Report(p);
        }

        // The tool writes fatal errors to STDOUT via Console.WriteLine and leaves stderr empty
        // ("There is not enough space on the disk", "No valid depot key for N", ...). Keeping the
        // last non-progress line is what turns a useless "exit 1" into the actual reason.
        //
        // Skip stack frames: an unhandled exception prints its message and THEN a dozen "at ..."
        // lines, so keeping the literal last line surfaced "at DepotDownloader.Program.<Main>"
        // rather than the message that actually explains the failure.
        string line = data.Trim();
        if (line.Length > 0 && !line.StartsWith("at ", StringComparison.Ordinal)) lastLine = line;
    }

    /// <summary>
    /// Wait for the child to finish; cancellation and the silence watchdog both resolve to killing it.
    /// Returns true when the watchdog had to fire.
    /// </summary>
    private async Task<bool> AwaitDepotExitAsync(Process proc, Func<long> lastOutputTicks, CancellationToken ct)
    {
        // Cancellation (user cancelled, or Pause) and the watchdog both resolve to "kill the child".
        using var reg = ct.Register(() => TryKill(proc));
        bool timedOut = false;

        while (!proc.WaitForExit(2000))
        {
            if (_clock.UtcNow.Ticks - lastOutputTicks() <= SilenceTimeout.Ticks) continue;
            log.LogDebug("DepotDownloader silent for {Timeout}, killing", SilenceTimeout);
            timedOut = true;
            TryKill(proc);
            break;
        }

        // Blocking overload with no timeout also waits for the async readers to drain.
        await proc.WaitForExitAsync(ct).ConfigureAwait(false);
        return timedOut;
    }

    /// <summary>Turn a non-zero exit into the tool's own error text when stdout/stderr gave one.</summary>
    private DepotRunResult ResolveExitFailure(Process proc, long depotId, string? lastError, string? lastLine)
    {
        string? why = lastError ?? lastLine;
        if (why is { Length: > 300 }) why = why[..300];
        log.LogDebug("DepotDownloader exited {Code} for depot {Depot}: {Err}",
            proc.ExitCode, depotId, why);
        return new DepotRunResult(false, why ?? $"exit {proc.ExitCode}");
    }

    /// <summary>
    /// The folder DepotDownloader creates inside its output directory. Its presence is proof the
    /// downloader actually ran there, which is what makes deleting the folder safe to offer.
    /// </summary>
    private const string DownloaderMarkerDir = ".DepotDownloader";

    /// <summary>True when the downloader has actually written to this folder.</summary>
    public static bool HasDownloadedContent(string? dir) =>
        !string.IsNullOrWhiteSpace(dir)
        && StaticFs.DirectoryExists(Path.Combine(dir, DownloaderMarkerDir));

    /// <summary>
    /// Delete exactly the files this download created, then tidy up after them. Returns false only if
    /// something was left behind.
    /// </summary>
    /// <remarks>
    /// <para><b>Deliberately not a recursive delete of the output folder.</b> That folder is chosen by
    /// the user through the Change picker, so it can legitimately be an existing game directory being
    /// repaired — wiping it would destroy an install we never created. Only paths the downloader
    /// reported <c>Pre-allocating</c> are removed, and it prints that line only for files that did not
    /// already exist.</para>
    ///
    /// <para>Every path is checked to be inside <paramref name="dir"/> before deletion, so a malformed
    /// or hostile line in the child's stdout cannot reach outside the download folder.</para>
    ///
    /// <para>Call only once the child process has exited. The kill is asynchronous and the downloader
    /// holds handles on what it pre-allocated, so deleting too early just fails.</para>
    /// </remarks>
    public static bool TryDeleteCreatedFiles(string? dir, IEnumerable<string> createdFiles)
    {
        if (string.IsNullOrWhiteSpace(dir)) return false;

        string root;
        try { root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir)); }
        catch { return false; }

        bool allGone = true;
        var touched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string f in createdFiles)
        {
            try
            {
                // Resolved against the output folder, not our own working directory (which is ToolDir):
                // absolute paths are unaffected, and a relative one lands where the downloader meant it.
                string full = Path.GetFullPath(f, root);
                // Containment check: never delete outside the folder we were given.
                if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (StaticFs.FileExists(full)) StaticFs.DeleteFile(full);
                if (Path.GetDirectoryName(full) is { Length: > 0 } parent) touched.Add(parent);
            }
            catch { allGone = false; } // locked or vanished; the folder just keeps it
        }

        // The downloader's own bookkeeping is ours by definition, so it goes too.
        try
        {
            string marker = Path.Combine(root, DownloaderMarkerDir);
            if (StaticFs.DirectoryExists(marker)) StaticFs.DeleteDirectory(marker, recursive: true);
        }
        catch { allGone = false; }

        PruneEmptyDirectories(root, touched);
        return allGone;
    }

    /// <summary>
    /// Remove directories left empty by the deletion, deepest first, stopping at (and keeping) the root.
    /// </summary>
    /// <remarks>
    /// Walks up from the folders we actually emptied rather than scanning the whole tree. The output
    /// directory is user-chosen and can be an existing game folder, so sweeping every empty directory
    /// under it would delete ones that were there before this download and are none of our business.
    /// </remarks>
    private static void PruneEmptyDirectories(string root, HashSet<string> touched)
    {
        foreach (string start in touched.OrderByDescending(d => d.Length))
        {
            string? dir = start;
            // Up the chain: emptying a leaf can leave its parent empty too, but never remove the root.
            while (dir is not null
                   && dir.Length > root.Length
                   && dir.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    if (!StaticFs.DirectoryExists(dir)) { dir = Path.GetDirectoryName(dir); continue; }
                    if (StaticFs.EnumerateFileSystemEntries(dir).Any()) break; // still holds something
                    StaticFs.DeleteDirectory(dir);
                }
                catch { break; } // in use or denied: stop climbing this branch
                dir = Path.GetDirectoryName(dir);
            }
        }
    }

    private static void TryKill(Process proc)
    {
        try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { /* already gone */ }
    }
}
