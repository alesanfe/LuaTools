using System.Globalization;
using LuaTools.Domain.Health;
using LuaTools.Infrastructure.Operations;
using Microsoft.Extensions.Logging;

namespace LuaTools.Infrastructure.Health;

/// <summary>
/// DEBT-001: collects raw facts from the real subsystems, then delegates every status decision to
/// <see cref="HealthSnapshotBuilder"/>. Remote probes are cached so dashboard refreshes triggered by
/// queue/connectivity events stay cheap and never turn a paint/navigation event into network IO.
/// </summary>
public sealed class HealthService
{
    private static readonly TimeSpan RecentFailureWindow = TimeSpan.FromHours(24);

    private readonly SteamService _steam;
    private readonly AuthService _auth;
    private readonly UnlockerService _unlocker;
    private readonly PluginInstallerService _plugin;
    private readonly DownloadQueue _queue;
    private readonly OperationJournalStore? _journal;
    private readonly StoreHealthService? _stores;
    private readonly UpdateService? _updates;
    private readonly ConnectivityService? _connectivity;
    private readonly IHealthEventSource? _events;
    private readonly IClock _clock;
    private readonly IUiMarshaller _ui;
    private readonly ILogger<HealthService>? _logger;
    private readonly object _cacheGate = new();
    private readonly SemaphoreSlim _remoteGate = new(1, 1);
    private PluginStatus? _pluginStatus;
    private ModeState? _modeState;

    public HealthService(
        SteamService steam,
        AuthService auth,
        UnlockerService unlocker,
        PluginInstallerService plugin,
        DownloadQueue queue,
        OperationJournalStore? journal = null,
        StoreHealthService? stores = null,
        UpdateService? updates = null,
        ConnectivityService? connectivity = null,
        IHealthEventSource? events = null,
        IClock? clock = null,
        IUiMarshaller? ui = null,
        ILogger<HealthService>? logger = null)
    {
        _steam = steam;
        _auth = auth;
        _unlocker = unlocker;
        _plugin = plugin;
        _queue = queue;
        _journal = journal;
        _stores = stores;
        _updates = updates;
        _connectivity = connectivity;
        _events = events;
        _clock = clock ?? new SystemClock();
        _ui = ui ?? new InlineUiMarshaller();
        _logger = logger;
    }

    /// <summary>Captures a consistent dashboard snapshot. Pass <c>false</c> for event-driven refreshes;
    /// pass <c>true</c> when entering the dashboard so remote plugin/mode state is refreshed once.</summary>
    public async Task<AppHealthSnapshot> CaptureAsync(bool includeRemote = true, CancellationToken ct = default)
    {
        if (includeRemote)
            await RefreshRemoteAsync(ct).ConfigureAwait(false);

        var queueFacts = await _ui.InvokeAsync(CollectQueueFacts).ConfigureAwait(false);
        var journalOperations = await Task.Run(CollectJournalOperations, ct).ConfigureAwait(false);
        var storeCounts = await Task.Run(CollectStoreCounts, ct).ConfigureAwait(false);

        PluginStatus? plugin;
        ModeState? modeState;
        lock (_cacheGate)
        {
            plugin = _pluginStatus;
            modeState = _modeState;
        }

        var selectedMode = _unlocker.SelectedMode;
        string? selectedModeName = selectedMode is null ? null : _unlocker.SelectedModeDisplayName;
        if (modeState?.Mode != selectedMode)
            modeState = null;

        var operations = queueFacts.Operations.Concat(journalOperations).ToList();
        var errors = (_events?.RecentErrors(5) ?? []).Concat(queueFacts.ErrorEvents).ToList();
        var facts = new HealthFacts
        {
            SteamValid = _steam.IsValid,
            SteamPath = _steam.EffectivePath,
            SignedIn = _auth.IsSignedIn,
            AccountDisplayName = _auth.DisplayName,
            Network = _connectivity?.Status switch
            {
                ConnectivityStatus.Online => HealthNetworkState.Online,
                ConnectivityStatus.BackendUnavailable => HealthNetworkState.BackendUnavailable,
                ConnectivityStatus.Offline => HealthNetworkState.Offline,
                _ => HealthNetworkState.Unknown,
            },
            SelectedMode = selectedMode,
            SelectedModeName = selectedModeName,
            ModeStatus = modeState?.Status,
            ModeLatestVersion = modeState?.LatestVersion,
            Plugin = plugin,
            ActiveDownloads = queueFacts.Active,
            ActionRequiredDownloads = queueFacts.ActionRequired,
            RecentFailedDownloads = queueFacts.RecentFailed,
            Operations = operations,
            CorruptStores = storeCounts.Corrupt,
            LegacyStores = storeCounts.Legacy,
            TooNewStores = storeCounts.TooNew,
            AppUpdateState = _updates?.UpdateState ?? HealthUpdateCheckState.Unknown,
            AppUpdateVersion = _updates?.StagedVersion,
            RecentErrors = errors,
        };
        return HealthSnapshotBuilder.Build(facts, _clock.UtcNow);
    }

    private async Task RefreshRemoteAsync(CancellationToken ct)
    {
        await _remoteGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var selected = _unlocker.SelectedMode;
            var pluginTask = ProbePluginAsync(ct);
            var modeTask = ProbeModeAsync(selected, ct);
            var plugin = await pluginTask.ConfigureAwait(false);
            var mode = await modeTask.ConfigureAwait(false);
            lock (_cacheGate)
            {
                if (plugin is not null) _pluginStatus = plugin;
                if (mode is not null) _modeState = mode;
            }
        }
        finally
        {
            _remoteGate.Release();
        }
    }

    private async Task<PluginStatus?> ProbePluginAsync(CancellationToken ct)
    {
        try
        {
            return await _plugin.GetStatusAsync(ct: ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Health plugin probe failed");
            return null;
        }
    }

    private async Task<ModeState?> ProbeModeAsync(UnlockerMode? mode, CancellationToken ct)
    {
        if (mode is null) return null;
        try
        {
            return await _unlocker.GetStateAsync(mode.Value, forceRefresh: false, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Health mode probe failed");
            return null;
        }
    }

    private QueueFacts CollectQueueFacts()
    {
        var cutoff = _clock.UtcNow.Add(-RecentFailureWindow);
        var items = _queue.Items.ToList();
        var history = _queue.History.ToList();
        var active = items.Count(i => i.IsActive);
        var actionRequired = items.Count(i => i.NeedsAction);
        var failures = history
            .Where(h => h.Status == DownloadStatus.Failed &&
                DateTimeOffset.FromUnixTimeMilliseconds(h.Record.CompletedAtMs) >= cutoff)
            .ToList();
        var operations = items
            .Where(i => i.IsActive)
            .OrderBy(i => i.EnqueuedAt)
            .Take(10)
            .Select(i => new HealthOperation(
                $"download:{i.Id}",
                HealthOperationFamily.Download,
                i.Job.Kind.ToString(),
                i.Title,
                i.Status.ToString(),
                i.TotalBytes > 0 ? i.Percent : null,
                i.EnqueuedAt,
                Interrupted: false))
            .ToList();
        var events = failures
            .OrderByDescending(h => h.Record.CompletedAtMs)
            .Take(5)
            .Select(h => new HealthEvent(
                "download",
                h.Title,
                h.Message ?? h.FailureCode ?? h.StatusLabel,
                DateTimeOffset.FromUnixTimeMilliseconds(h.Record.CompletedAtMs),
                h.FailureCode))
            .ToList();
        return new QueueFacts(active, actionRequired, failures.Count, operations, events);
    }

    private List<HealthOperation> CollectJournalOperations()
    {
        if (_journal is null) return [];
        try
        {
            return _journal.ScanInProgress()
                .Take(10)
                .Select(r =>
                {
                    var interrupted = !_journal.IsLive(r.Id);
                    var total = Math.Max(1, r.Steps.Count);
                    var done = r.Steps.Count(s => string.Equals(s.State, "done", StringComparison.Ordinal));
                    if (!DateTimeOffset.TryParse(r.StartedUtc, CultureInfo.InvariantCulture,
                            DateTimeStyles.RoundtripKind, out var startedAt))
                        startedAt = _clock.UtcNow;
                    return new HealthOperation(
                        r.Id,
                        HealthOperationFamily.Journal,
                        r.Kind,
                        r.Target,
                        interrupted ? "interrupted" : "in-progress",
                        r.Steps.Count == 0 ? null : done * 100.0 / total,
                        startedAt,
                        interrupted);
                })
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger?.LogDebug(ex, "Health journal scan failed");
            return [];
        }
    }

    private StoreCounts CollectStoreCounts()
    {
        if (_stores is null) return new StoreCounts(0, 0, 0);
        try
        {
            var reports = _stores.AuditAll();
            return new StoreCounts(
                reports.Count(r => r.Status == StoreHealthStatus.Corrupt),
                reports.Count(r => r.Status == StoreHealthStatus.LegacyFormat),
                reports.Count(r => r.Status == StoreHealthStatus.TooNew));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger?.LogDebug(ex, "Health store audit failed");
            return new StoreCounts(0, 0, 0);
        }
    }

    private sealed record QueueFacts(
        int Active,
        int ActionRequired,
        int RecentFailed,
        List<HealthOperation> Operations,
        List<HealthEvent> ErrorEvents);

    private sealed record StoreCounts(int Corrupt, int Legacy, int TooNew);
}
