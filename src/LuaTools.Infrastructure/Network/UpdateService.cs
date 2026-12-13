using Velopack;
using Velopack.Sources;
using LuaTools.Infrastructure.Configuration;
using LuaTools.Domain.Health;

namespace LuaTools.Infrastructure.Network;

/// <summary>
/// Silent background auto-update via Velopack + GitHub Releases. Checks on launch,
/// downloads the (delta) update in the background, and stages it to apply on next exit.
/// <para>
/// Resilience is two-layered: (1) <see cref="ProxiedFileDownloader"/> routes each repo's feed + package
/// downloads through GitHub mirrors for blocked/throttled regions (e.g. China); (2) it tries each repo in
/// <see cref="AppConfig.GithubReleasesRepos"/> in order, so if the PRIMARY repo is gone entirely
/// (banned / DMCA'd / account removed. Something the mirrors can't fix) it falls through to a backup repo.
/// </para>
/// </summary>
public class UpdateService
{
    /// <summary>
    /// SUP-001: pure decision helpers for the multi-repo trust model. The primary repo's own releases
    /// feed is the metadata authority — an update staged from it needs no corroboration. An update
    /// offered by a BACKUP repo is only trusted when at least one other reachable repo serves the same
    /// version+SHA256: a single compromised mirror can then never push a fake "newer" release.
    /// </summary>
    public static class UpdateConsensus
    {
        /// <summary>True when the offering repo is NOT the primary and therefore needs a second vote.</summary>
        public static bool NeedsConsensus(int repoIndex) => repoIndex > 0;

        /// <summary>Two release feeds agree on the update if they name the same target version AND the
        /// same package hash — same bytes, not merely same number.</summary>
        public static bool TargetMatches(string? offeredVersion, string? offeredSha,
            string? otherVersion, string? otherSha) =>
            !string.IsNullOrEmpty(offeredVersion)
            && string.Equals(offeredVersion, otherVersion, StringComparison.Ordinal)
            && !string.IsNullOrEmpty(offeredSha)
            && string.Equals(offeredSha, otherSha, StringComparison.OrdinalIgnoreCase);
    }

    // One UpdateManager per configured repo, in priority order (primary first). All share the proxied
    // downloader so every repo is also mirror-resilient. Lazily built: constructing an UpdateManager
    // touches VelopackLocator, which only exists inside a packaged app — the channel and the consensus
    // helpers must stay usable (and testable) outside it. The IUpdateSource is kept alongside because
    // UpdateManager.Source is protected and rollback needs to query the feed directly.
    private sealed record Repo(UpdateManager Mgr, IUpdateSource Source);
    private Repo[]? _reposBacking;
    private Repo[] Repos => _reposBacking ??= BuildRepos();
    private UpdateManager[]? _managersBacking;
    private UpdateManager[] Managers => _managersBacking ??= Repos.Select(r => r.Mgr).ToArray();

    /// <summary>LT-UPDATE-001: the channel this instance follows (read at construction —
    /// a channel change takes effect on the next app launch's update check).</summary>
    public string Channel { get; }

    /// <summary>LT-UPDATE-001: which version the last applied update replaced — the rollback point.</summary>
    public UpdateRollbackStore RollbackStore { get; }

    /// <summary>True while a rollback target is recorded (not a promise the feed still serves it).</summary>
    public bool CanRollback => RollbackStore.Load() is not null;

    private readonly Func<DateTimeOffset> _utcNow;

    public UpdateService(SettingsService? settings = null, UpdateRollbackStore? rollbackStore = null,
        Func<DateTimeOffset>? utcNow = null)
    {
        Channel = UpdateChannels.Normalize(settings?.UpdateChannel);
        RollbackStore = rollbackStore ?? new UpdateRollbackStore();
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow); // DEBT: same clock seam as the network services
    }

    private Repo[] BuildRepos()
    {
        bool prerelease = UpdateChannels.IncludesPrerelease(Channel);
        return AppConfig.GithubReleasesRepos
            .Select(repo =>
            {
                var src = new GithubSource(repo, accessToken: null, prerelease,
                    downloader: new ProxiedFileDownloader());
                return new Repo(new UpdateManager(src), src);
            })
            .ToArray();
    }

    // The manager whose repo actually produced the staged update. Apply against this same one.
    private UpdateManager? _stagedMgr;
    private UpdateInfo? _staged;

    /// <summary>Raised on the thread pool when an update has finished downloading and is ready.</summary>
    public event EventHandler? UpdateReady;

    /// <summary>True once an update is downloaded and waiting to be applied.</summary>
    public bool HasStagedUpdate => _staged is not null;

    /// <summary>Version staged for application on exit/restart, when one is staged.</summary>
    public string? StagedVersion => _staged?.TargetFullRelease.Version?.ToString();

    /// <summary>Truthful result of the latest automatic update probe.</summary>
    public HealthUpdateCheckState UpdateState { get; private set; } = HealthUpdateCheckState.Unknown;

    /// <summary>Raised when the probe result changes (including "checked and already current").</summary>
    public event EventHandler? UpdateStateChanged;

    private void SetUpdateState(HealthUpdateCheckState state)
    {
        if (UpdateState == state) return;
        UpdateState = state;
        UpdateStateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Check for, download, and stage an update. Tries each repo in order until one yields a
    /// usable update; the first success wins. No-op for un-installed (dev) builds.</summary>
    public async Task CheckAndStageAsync()
    {
        // IsInstalled is a property of the Velopack install, not the repo, so any manager answers it.
        if (Managers.Length == 0 || !Managers[0].IsInstalled)
        {
            SetUpdateState(HealthUpdateCheckState.Unmanaged); // `dotnet run` / unpacked builds
            return;
        }

        for (int i = 0; i < Managers.Length; i++)
        {
            var mgr = Managers[i];
            try
            {
                var info = await mgr.CheckForUpdatesAsync().ConfigureAwait(false);
                // A reachable repo returning null means we're already up to date. STOP. Don't fall
                // through to a backup (it may lag behind the primary and would offer no/older update).
                // Backups exist for an UNreachable primary, which surfaces as an exception below.
                if (info is null)
                {
                    SetUpdateState(HealthUpdateCheckState.UpToDate);
                    return;
                }

                // SUP-001: a backup repo offering an update while the primary is down must be
                // corroborated by another reachable repo serving the same version+SHA256. Otherwise
                // a single compromised mirror could feed us a malicious "newer" package.
                if (UpdateConsensus.NeedsConsensus(i) && !await HasConsensusAsync(info, mgr).ConfigureAwait(false))
                    continue; // uncorroborated backup — safer to wait for the primary

                await mgr.DownloadUpdatesAsync(info).ConfigureAwait(false);
                _stagedMgr = mgr;
                _staged = info;
                SetUpdateState(HealthUpdateCheckState.Staged);
                UpdateReady?.Invoke(this, EventArgs.Empty);
                return; // staged from this repo. Done
            }
            catch
            {
                // This repo is unreachable/gone (or a download failed). Fall through to the next backup.
            }
        }
        // Every repo failed (offline, or all repos down). Fail silently, retry next launch.
        SetUpdateState(HealthUpdateCheckState.Failed);
    }

    /// <summary>SUP-001: does any OTHER reachable repo offer the identical target (version + SHA256)?
    /// Unreachable repos don't vote — consensus requires an affirmative match, not just no dissent.</summary>
    private async Task<bool> HasConsensusAsync(UpdateInfo offered, UpdateManager offeredBy)
    {
        foreach (var other in Managers)
        {
            if (ReferenceEquals(other, offeredBy)) continue;
            try
            {
                var otherInfo = await other.CheckForUpdatesAsync().ConfigureAwait(false);
                if (otherInfo is not null
                    && UpdateConsensus.TargetMatches(
                        offered.TargetFullRelease.Version?.ToString(), offered.TargetFullRelease.SHA256,
                        otherInfo.TargetFullRelease.Version?.ToString(), otherInfo.TargetFullRelease.SHA256))
                    return true;
            }
            catch { /* unreachable repo — abstains */ }
        }
        return false;
    }

    /// <summary>Apply the staged update now and relaunch into the new version. <paramref name="restartArgs"/>
    /// are passed to the relaunched process (e.g. the loader's --minimized --tray-locked) so the new
    /// instance keeps its session semantics.</summary>
    public void ApplyAndRestart(string[]? restartArgs = null)
    {
        if (_stagedMgr is not null && _staged is not null)
        {
            RecordRollbackPoint(_stagedMgr, _staged);
            _stagedMgr.ApplyUpdatesAndRestart(_staged, restartArgs);
        }
    }

    /// <summary>Apply the staged update after the app exits (no forced restart).</summary>
    public void ApplyOnExit()
    {
        if (_stagedMgr is not null && _staged is not null)
        {
            RecordRollbackPoint(_stagedMgr, _staged);
            _stagedMgr.WaitExitThenApplyUpdates(_staged, silent: true, restart: false);
        }
    }

    /// <summary>Before leaving a version, remember it — the rollback point only matters if it
    /// names the build we were actually running, so the record is written here at apply time.</summary>
    private void RecordRollbackPoint(UpdateManager mgr, UpdateInfo staged)
    {
        try
        {
            RollbackStore.Save(
                mgr.CurrentVersion?.ToString() ?? "",
                staged.TargetFullRelease.Version?.ToString() ?? "",
                _utcNow());
        }
        catch { /* never let bookkeeping block the update */ }
    }

    /// <summary>
    /// LT-UPDATE-001: reinstall the version the last update replaced. Fetches each repo's release
    /// feed until one serves the recorded version; a backup feed's offer must be corroborated by
    /// another repo serving the same version+SHA256 — the same consensus rule as updates, since a
    /// hostile mirror would love to "helpfully" roll you back to a build it controls.
    /// Returns true when the rollback was staged (the caller must restart).
    /// </summary>
    public async Task<bool> RollbackAsync(string[]? restartArgs = null, CancellationToken ct = default)
    {
        var point = RollbackStore.Load();
        if (point is null || point.PreviousVersion.Length == 0) return false;
        if (Managers.Length == 0 || !Managers[0].IsInstalled) return false;

        for (int i = 0; i < Repos.Length; i++)
        {
            var repo = Repos[i];
            try
            {
                var asset = await FindReleaseAsync(repo, point.PreviousVersion).ConfigureAwait(false);
                if (asset is null) continue;

                if (UpdateConsensus.NeedsConsensus(i) && !await HasRollbackConsensusAsync(asset, repo).ConfigureAwait(false))
                    continue;

                var info = new UpdateInfo(asset, isDowngrade: true, null!, []);
                await repo.Mgr.DownloadUpdatesAsync(info, progress: null, cancelToken: ct).ConfigureAwait(false);
                RollbackStore.Clear();
                repo.Mgr.ApplyUpdatesAndRestart(info, restartArgs);
                return true;
            }
            catch (OperationCanceledException) { throw; }
            catch { /* this repo unreachable — try the next */ }
        }
        return false;
    }

    /// <summary>Search one repo's feed for a specific released version. Null = not served / unreachable.</summary>
    private static async Task<VelopackAsset?> FindReleaseAsync(Repo repo, string version)
    {
        var feed = await repo.Source.GetReleaseFeed(
            Velopack.Logging.NullVelopackLogger.Instance, appId: null!, channel: null!,
            stagingId: null, latestLocalRelease: null!).ConfigureAwait(false);
        return feed.Assets.FirstOrDefault(a =>
            string.Equals(a.Version?.ToString(), version, StringComparison.Ordinal));
    }

    /// <summary>Does another reachable repo serve the identical rollback target (version+SHA256)?</summary>
    private async Task<bool> HasRollbackConsensusAsync(VelopackAsset target, Repo offeredBy)
    {
        foreach (var other in Repos)
        {
            if (ReferenceEquals(other, offeredBy)) continue;
            try
            {
                var match = await FindReleaseAsync(other, target.Version?.ToString() ?? "").ConfigureAwait(false);
                if (match is not null && UpdateConsensus.TargetMatches(
                        target.Version?.ToString(), target.SHA256, match.Version?.ToString(), match.SHA256))
                    return true;
            }
            catch { /* unreachable repo — abstains */ }
        }
        return false;
    }
}
