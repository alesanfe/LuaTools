using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using LuaTools.Domain;
using LuaTools.Domain.Downloads;
using Microsoft.Extensions.Logging;
using Velopack.Windows;
using LuaTools.Infrastructure.Network;
using LuaTools.Infrastructure.Platform;
using LuaTools.Infrastructure.Caching;
using LuaTools.Infrastructure.Security;
using LuaTools.Infrastructure.Configuration;
using LuaTools.Domain.Depots;

namespace LuaTools.Infrastructure.Processes;

/// <summary>
/// Downloads and launches SteamAutoCrack (SteamAutoCracks/Steam-auto-crack).
/// </summary>
/// <remarks>
/// <para>We can only <b>open</b> it. The published release contains a single GUI exe with no
/// SteamAutoCrack.CLI.exe, and that GUI parses no command-line arguments, so there is no way to hand it
/// an appid or a path. The user does everything inside their own window.</para>
///
/// <para>Their exe is a FRAMEWORK-DEPENDENT net10.0-windows single-file build: the bundle carries no
/// hostpolicy/coreclr/System.Private.CoreLib and declares Microsoft.WindowsDesktop.App, so it cannot
/// start without the .NET 10 <i>Desktop</i> runtime. <see cref="EnsureRuntimeAsync"/> installs that on
/// demand through Velopack's Runtimes API, which we already depend on for updates.</para>
///
/// <para>Update handling mirrors <see cref="DepotDownloaderService"/> and <see cref="SteamlessService"/>:
/// the installed release tag is recorded, re-checked at most every <see cref="ToolCheckInterval"/>, the
/// asset digest is verified before extracting, and <b>every failure path falls back to an existing exe
/// while still recording the attempt</b> so a failing check is not retried on the next click.</para>
/// </remarks>
public class SteamAutoCrackService(
    GithubProxy gh,
    CacheService cache,
    ILogger<SteamAutoCrackService> log,
    IFileSystem? fs = null,
    IClock? clock = null,
    ToolVersionPins? pins = null)
{
    private readonly IFileSystem _fs = fs ?? PhysicalFileSystem.Instance;
    private readonly IClock _clock = clock ?? SystemClock.Instance;
    private readonly ToolVersionPins _pins = pins ?? ToolVersionPins.Empty;

    /// <summary>Where the SAC bundle (exe + bundled Goldberg payload) lives — internal so
    /// <see cref="EmulatorService"/> can reuse the same vetted, hash-verified install instead of
    /// downloading a second copy of the same DLLs.</summary>
    internal static readonly string ToolDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LuaToolsGui", "steamautocrack");

    private static string ExePath => Path.Combine(ToolDir, "SteamAutoCrack.exe");

    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    /// <summary>How long an up-to-date check is trusted before we ask GitHub again.</summary>
    private static readonly TimeSpan ToolCheckInterval = TimeSpan.FromHours(6);

    private readonly SemaphoreSlim _gate = new(1, 1);

    private bool CheckedRecently(long lastMs) =>
        lastMs > 0 && _clock.UtcNow.ToUnixTimeMilliseconds() - lastMs < (long)ToolCheckInterval.TotalMilliseconds;

    // ── Runtime ──────────────────────────────────────────────────────

    /// <summary>
    /// The .NET 10 Desktop runtime their exe needs, named for this machine's architecture.
    /// </summary>
    /// <remarks>
    /// Velopack's static fields stop at DOTNET8, but GetRuntimeByName parses the id generically, so
    /// "net10-x64-desktop" resolves fine on 1.2.0 without an upgrade. Their asset carries no RID in its
    /// name, so the OS architecture is the honest guess at which runtime it wants.
    /// </remarks>
    private static string RuntimeId => RuntimeInformation.OSArchitecture switch
    {
        Architecture.X86 => "net10-x86-desktop",
        Architecture.Arm64 => "net10-arm64-desktop",
        _ => "net10-x64-desktop",
    };

    // Velopack marks Runtimes [Obsolete] ("no longer used by Velopack, and does not represent the
    // current supported runtimes" - docs.velopack.io/packaging/bootstrapping). It is deprecated because
    // Velopack now bootstraps runtimes through its own installer rather than at app runtime, which is
    // not what we need: this is an on-demand install for a THIRD-PARTY exe, long after our own setup ran.
    //
    // The API still works on 1.2.0 - verified live against .NET 10, which has no static field:
    //   GetRuntimeByName("net10-x64-desktop") -> ".NET 10 WindowsDesktop (x64)"
    //   CheckIsInstalled() -> true on a machine with WindowsDesktop.App 10.0.9
    //   GetDownloadUrl()   -> builds.dotnet.microsoft.com/.../windowsdesktop-runtime-10.0.11-win-x64.exe
    //
    // If a future Velopack drops these types, the replacement is doing it by hand: query
    // dotnetcli.blob.core.windows.net for the latest 10.0 release, download the desktop runtime exe and
    // run it with /install /quiet-style switches. Detection can fall back to parsing `dotnet
    // --list-runtimes` for a Microsoft.WindowsDesktop.App 10.x entry.
#pragma warning disable CS0618 // deliberate: see above

    /// <summary>
    /// Is the runtime their exe needs already present? Local and cheap - no network, no install.
    /// </summary>
    /// <remarks>
    /// Presence of the major version is all their exe needs; patch-level servicing is Windows Update's
    /// job, so this deliberately does not chase 10.0.x updates.
    /// </remarks>
    public async Task<bool> RuntimeInstalledAsync()
    {
        try
        {
            var runtime = Runtimes.GetRuntimeByName(RuntimeId);
            return runtime is not null && await runtime.CheckIsInstalled().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            log.LogDebug(ex, "Checking for the .NET runtime failed");
            return false;
        }
    }

    /// <summary>
    /// Make sure the .NET 10 Desktop runtime is present, installing it if not. Returns Ready when their
    /// exe can actually start.
    /// </summary>
    public async Task<SacPrepareResult> EnsureRuntimeAsync(
        IProgress<double?>? progress, CancellationToken ct = default)
    {
        try
        {
            var runtime = Runtimes.GetRuntimeByName(RuntimeId);
            if (runtime is null)
            {
                log.LogDebug("Unknown .NET runtime id {Id}", RuntimeId);
                return SacPrepareResult.RuntimeFailed;
            }

            if (await runtime.CheckIsInstalled().ConfigureAwait(false)) return SacPrepareResult.Ready;

            if (!await runtime.CheckIsSupported().ConfigureAwait(false))
            {
                log.LogDebug("{Runtime} is not supported on this machine", runtime.DisplayName);
                return SacPrepareResult.RuntimeFailed;
            }

            _fs.CreateDirectory(ToolDir);
            string installer = Path.Combine(ToolDir, $"{runtime.Id}.exe");
            await runtime.DownloadToFile(installer, p => progress?.Report(p / 100d), null, null).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();

            // Not quiet: this elevates, and the user should see what they are approving.
            var result = await runtime.InvokeInstaller(installer, false, null).ConfigureAwait(false);
            try { _fs.DeleteFile(installer); } catch { /* leftover installer is harmless */ }

            return result switch
            {
                Runtimes.RuntimeInstallResult.InstallSuccess => SacPrepareResult.Ready,
                Runtimes.RuntimeInstallResult.UserCancelled => SacPrepareResult.RuntimeDeclined,
                Runtimes.RuntimeInstallResult.RestartRequired => SacPrepareResult.RuntimeNeedsRestart,
                _ => SacPrepareResult.RuntimeFailed,
            };
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            log.LogDebug(ex, "Installing the .NET runtime for SteamAutoCrack failed");
            return SacPrepareResult.RuntimeFailed;
        }
    }
#pragma warning restore CS0618

    // ── Tool ─────────────────────────────────────────────────────────

    /// <summary>
    /// Ensure SteamAutoCrack is on disk and reasonably current. Null only if no usable copy exists.
    /// </summary>
    /// <param name="force">
    /// Skip the throttle. Load-bearing for the background-update path: <see cref="IsUpdateAvailableAsync"/>
    /// records the check timestamp, so without this the job it queues would see "checked recently" and
    /// skip the very download it was queued to perform.
    /// </param>
    public async Task<string?> EnsureToolAsync(
        IProgress<DownloadProgress>? progress, bool force = false, CancellationToken ct = default)
    {
        if (!force && _fs.FileExists(ExePath) && CheckedRecently(cache.SteamAutoCrackCheckedAtMs)) return ExePath;

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        bool have = false;
        try
        {
            have = _fs.FileExists(ExePath);
            if (!force && have && CheckedRecently(cache.SteamAutoCrackCheckedAtMs)) return ExePath; // won the race

            // A failed lookup still counts as "we looked", so an offline click backs off instead of
            // re-walking the whole GithubProxy mirror chain every time the button is pressed.
            void RecordAttempt() =>
                cache.SteamAutoCrackCheckedAtMs = _clock.UtcNow.ToUnixTimeMilliseconds();

            var (release, asset) = await FetchLatestZipAssetAsync(ct).ConfigureAwait(false);
            if (asset is null)
            {
                if (have) RecordAttempt();
                return have ? ExePath : null;
            }

            if (!force && have && !string.IsNullOrEmpty(release!.TagName)
                             && string.Equals(release.TagName, cache.SteamAutoCrackVersion, StringComparison.Ordinal))
            {
                RecordAttempt();
                return ExePath;
            }

            if (!await DownloadAndInstallAsync(asset, release!, progress, ct).ConfigureAwait(false))
            {
                if (have) RecordAttempt();
                return have ? ExePath : null;
            }

            RecordAttempt();
            return ExePath;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            log.LogDebug(ex, "Obtaining SteamAutoCrack failed");
            if (have) cache.SteamAutoCrackCheckedAtMs = _clock.UtcNow.ToUnixTimeMilliseconds();
            return have ? ExePath : null;
        }
        finally { _gate.Release(); }
    }

    /// <summary>Latest release → the single distributable .zip asset. Null asset when the lookup fails
    /// or the release carries no zip; the caller falls back to an existing copy either way.</summary>
    private async Task<(GithubRelease? Release, GithubAsset? Asset)> FetchLatestZipAssetAsync(CancellationToken ct)
    {
        string url = ToolVersionPins.ReleaseApiUrl(AppConfig.SteamAutoCrackRepo, _pins.GetPin("steamautocrack"));
        using var res = await gh.SendAsync(url, ct).ConfigureAwait(false);
        if (res is null || !res.IsSuccessStatusCode)
        {
            log.LogDebug("SteamAutoCrack release lookup failed: {Status}", res?.StatusCode);
            return (null, null);
        }

        var release = JsonSerializer.Deserialize<GithubRelease>(await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false), JsonOpts);
        var asset = release?.Assets.FirstOrDefault(a => a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));
        if (asset is null)
        {
            log.LogDebug("SteamAutoCrack release has no .zip asset");
            return (release, null);
        }
        return (release, asset);
    }

    /// <summary>Download + verify + extract the asset into <see cref="ToolDir"/>, then record
    /// provenance + the installed version. False → the caller falls back to an existing copy.</summary>
    private async Task<bool> DownloadAndInstallAsync(
        GithubAsset asset, GithubRelease release, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        _fs.CreateDirectory(ToolDir);
        string zipPath = Path.Combine(ToolDir, "steamautocrack.zip");
        var sink = progress is null ? null : new ProgressRelay<double?>(f =>
            progress.Report(new DownloadProgress(
                (long)((f ?? 0) * asset.Size), asset.Size > 0 ? asset.Size : null)));
        await gh.DownloadAsync(asset.DownloadUrl, zipPath, sink, ct).ConfigureAwait(false);

        // Verify before extracting over a working copy: we launch this binary afterwards.
        if (!AssetHash.Matches(zipPath, asset.Digest))
        {
            log.LogDebug("SteamAutoCrack asset digest mismatch; keeping the existing copy");
            try { _fs.DeleteFile(zipPath); } catch { /* stale download cleanup is best-effort */ }
            return false;
        }

        // Extract preserving the TREE. Unlike DepotDownloader's flat zip, Goldberg/ and TEMP/ sit
        // beside the exe and their code resolves those from its own base directory, so flattening
        // would break the bundled emulator and the seeded app list.
        //
        // This throws if the user has SteamAutoCrack OPEN (the exe is locked) - which a background
        // update can easily hit. That is caught below, falls back to the existing copy and records
        // the attempt, so it simply retries after the next interval. Not a case worth blocking on.
        string zipSha = AssetHash.OfFile(zipPath);
        await SafeExtractor.ExtractArchiveStagedAsync(zipPath, ToolDir, ct: ct).ConfigureAwait(false);
        try { _fs.DeleteFile(zipPath); } catch { /* leftover zip is harmless */ }

        if (!_fs.FileExists(ExePath))
            return false;

        ToolProvenanceStore.Write(ToolDir, new ToolProvenance(
            "SteamAutoCrack", asset.DownloadUrl, release.TagName, zipSha,
            ToolProvenanceStore.SignatureOf(ToolDir, "SteamAutoCrack.exe").ToString(),
            _clock.UtcNow));
        cache.SteamAutoCrackVersion = release.TagName;
        return true;
    }

    /// <summary>
    /// Open it immediately when nothing needs downloading. False means the caller should run the full
    /// job (which installs the runtime and/or the tool).
    /// </summary>
    /// <remarks>
    /// This exists so a launch that transfers zero bytes never touches the queue: a queued job would
    /// flash a progress row and, worse, leave a permanent entry in the user's download history next to
    /// their real game downloads.
    ///
    /// The runtime check is not redundant with <c>File.Exists</c>. A framework-dependent exe with no
    /// runtime still STARTS, and then shows Windows' own "you must install .NET" dialog - so skipping it
    /// would hand the user that dialog instead of our install flow.
    /// </remarks>
    public async Task<bool> TryLaunchIfReadyAsync(CancellationToken ct = default)
    {
        if (!_fs.FileExists(ExePath)) return false;
        if (!await RuntimeInstalledAsync().ConfigureAwait(false)) return false;
        return Launch();
    }

    /// <summary>
    /// Throttled "is there a newer build?" probe. No download, and never blocks a launch.
    /// </summary>
    /// <remarks>
    /// Returns false when already current, when the 6h window has not elapsed, and on any failure -
    /// recording the attempt each time so an offline machine does not re-walk the mirror chain on every
    /// click. A true result is expected to be followed by <c>EnsureToolAsync(force: true)</c>.
    /// </remarks>
    public async Task<bool> IsUpdateAvailableAsync(CancellationToken ct = default)
    {
        if (!_fs.FileExists(ExePath)) return false;
        if (CheckedRecently(cache.SteamAutoCrackCheckedAtMs)) return false;

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (CheckedRecently(cache.SteamAutoCrackCheckedAtMs)) return false; // won the race

            void RecordAttempt() =>
                cache.SteamAutoCrackCheckedAtMs = _clock.UtcNow.ToUnixTimeMilliseconds();

            string url = ToolVersionPins.ReleaseApiUrl(AppConfig.SteamAutoCrackRepo, _pins.GetPin("steamautocrack"));
            using var res = await gh.SendAsync(url, ct).ConfigureAwait(false);
            if (res is null || !res.IsSuccessStatusCode) { RecordAttempt(); return false; }

            var release = JsonSerializer.Deserialize<GithubRelease>(await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false), JsonOpts);
            RecordAttempt();

            return !string.IsNullOrEmpty(release?.TagName)
                && !string.Equals(release.TagName, cache.SteamAutoCrackVersion, StringComparison.Ordinal);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            log.LogDebug(ex, "Checking for a SteamAutoCrack update failed");
            cache.SteamAutoCrackCheckedAtMs = _clock.UtcNow.ToUnixTimeMilliseconds();
            return false;
        }
        finally { _gate.Release(); }
    }

    /// <summary>Open SteamAutoCrack's window. Fire-and-forget; we don't wait for it to exit.</summary>
    public bool Launch()
    {
        if (!_fs.FileExists(ExePath)) return false;
        try
        {
            // WorkingDirectory matters: their exe looks for Goldberg/ and TEMP/ next to itself.
            using var proc = Process.Start(new ProcessStartInfo(ExePath)
            {
                UseShellExecute = true,
                WorkingDirectory = ToolDir,
            });
            return true;
        }
        catch (Exception ex)
        {
            log.LogDebug(ex, "Launching SteamAutoCrack failed");
            return false;
        }
    }
}
