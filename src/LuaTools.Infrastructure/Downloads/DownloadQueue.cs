using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

using System.Globalization;
namespace LuaTools.Infrastructure.Downloads;

/// <summary>
/// The app's single download scheduler: manifests and Denuvo fixes from every entry point (the Add
/// page, the Fixes page, the Steam store plugin and the protocol handler) run through this one queue.
/// </summary>
/// <remarks>
/// <para><b>Threading.</b> All queue state — <see cref="Items"/>, <see cref="History"/>, every
/// <see cref="DownloadItem"/> property and every scheduling decision — lives on the WPF dispatcher.
/// Only the HTTP stream and the install call run on background threads. That removes the need for any
/// locking around the collections and makes bindings safe by construction. The dispatcher is touched
/// once per state transition plus a throttled progress tick, never once per network chunk.</para>
///
/// <para><b>Concurrency policy.</b> The pump starts queued items up to the limits
/// <see cref="QueueConcurrencyPolicy"/> allows — a global cap, a per-kind cap and a per-drive cap,
/// re-read every cycle so settings apply live. The historical default is unlimited on every axis
/// except Depot (1 — the downloader serializes runs anyway). An item the policy refuses stays
/// Queued and is retried on the next kick, i.e. when an in-flight item settles.</para>
///
/// <para><b>Installs are always serialized</b> behind <c>_installGate</c>, and are now the only limiter
/// in the pipeline: <c>LuaInstaller.InstallArchive</c> writes into Steam's shared depotcache with a
/// File.Exists guard that two concurrent installs would race.</para>
/// </remarks>
public class DownloadQueue : IHostedService
{
    private readonly CacheService _cache;
    private readonly ILogger<DownloadQueue> _log;
    private readonly QueuePersistence _queuePersistence;

    /// <summary>Signals the pump that the schedule may have changed.</summary>
    private readonly SemaphoreSlim _kick = new(0);

    /// <summary>Serializes the install phase. See the remarks above.</summary>
    private readonly SemaphoreSlim _installGate = new(1, 1);

    /// <summary>How long a successful item lingers in the queue before clearing itself.</summary>
    private static readonly TimeSpan AutoDismissDelay = TimeSpan.FromSeconds(3);

    private readonly CancellationTokenSource _shutdown = new();
    private Task? _pump;

    private readonly IUiMarshaller _ui;
    private readonly IClock _clock;
    private readonly IFileSystem _fs;
    private readonly IAppStrings _strings;
    /// <summary>REL-002: turns a persisted <see cref="JobSpec"/> back into a runnable job —
    /// <see cref="ManifestJobFactory.RebuildJob"/> in production. Null in unit tests that don't
    /// exercise resume; spec'd items then degrade to interrupted-history entries, same as spec-less.</summary>
    private readonly Func<JobSpec, DownloadJob>? _jobRebuilder;

    /// <summary>LT-QUEUE-001: re-read every pump cycle so a settings change applies live. Null →
    /// <see cref="QueueConcurrencyPolicy.Unlimited"/> (the pre-cap behavior tests rely on).</summary>
    private readonly Func<QueueConcurrencyPolicy> _policySource;

    public DownloadQueue(CacheService cache, ILogger<DownloadQueue> log, QueuePersistence queuePersistence,
        IUiMarshaller? uiOverride = null, Func<JobSpec, DownloadJob>? jobRebuilder = null, IClock? clock = null,
        IFileSystem? fs = null, IAppStrings? strings = null,
        Func<QueueConcurrencyPolicy>? policySource = null)
    {
        _cache = cache;
        _log = log;
        _queuePersistence = queuePersistence;
        _ui = uiOverride ?? new InlineUiMarshaller();
        _jobRebuilder = jobRebuilder;
        _clock = clock ?? SystemClock.Instance;
        _fs = fs ?? PhysicalFileSystem.Instance;
        _strings = strings ?? NullAppStrings.Instance;
        _policySource = policySource ?? (() => QueueConcurrencyPolicy.Unlimited);
    }

    /// <summary>Active and recently finished items, in scheduling order. Index = priority.</summary>
    public ObservableCollection<DownloadItem> Items { get; } = [];

    /// <summary>Finished downloads from this and previous sessions, newest first.</summary>
    public ObservableCollection<DownloadHistoryEntry> History { get; } = [];

    /// <summary>Raised when <see cref="ActiveCount"/> changes.</summary>
    public event EventHandler? StateChanged;

    public int ActiveCount => Items.Count(i => i.IsActive);

    // ── Lifecycle ────────────────────────────────────────────────────

    public Task StartAsync(CancellationToken cancellationToken)
    {
        foreach (var r in _cache.GetDownloadHistory().OrderByDescending(r => r.CompletedAtMs))
            History.Add(new DownloadHistoryEntry(r, _strings));

        // REL-002: items that were active when the app last died were never settled. Snapshots
        // carrying a JobSpec are rebuilt and re-enqueued (jobs are idempotent by construction —
        // a manifest install overwrites stplug-in, a depot run re-validates chunks). A snapshot
        // that was Paused goes back paused only when the kind supports it. Spec-less snapshots
        // (or rebuild failures) still get the honest interrupted-history entry.
        foreach (var snap in _queuePersistence.LoadInterrupted())
        {
            DownloadJob? job = null;
            if (snap.Spec is { } spec && _jobRebuilder is { } rb)
            {
                try { job = rb(spec); }
                catch (Exception ex)
                {
                    _log.LogWarning(ex, "Could not rebuild persisted download {Key}", snap.DedupeKey);
                }
            }

            if (job is null)
            {
                var record = new DownloadHistoryRecord(
                    $"interrupted-{snap.DedupeKey}", snap.Kind, snap.AppId, snap.Title, snap.SubTitle,
                    snap.BytesRead, DownloadStatus.Cancelled.ToString(),
                    _strings.Get(StringKey.Downloads_Err_Interrupted),
                    _clock.UtcNow.ToUnixTimeMilliseconds(), snap.OutputPath);
                History.Insert(0, new DownloadHistoryEntry(record, _strings));
                continue;
            }

            var item = Enqueue(job);
            // LT-QUEUE-003: restore the depot checkpoint — verified depots stay done, but the
            // interrupted one gets re-hashed (the same rule Resume() applies after a pause).
            if (snap.CompletedDepots is { } done)
                foreach (long id in done) item.CompletedDepots.Add(id);
            item.NeedsValidate = true;
            if (string.Equals(snap.Status, nameof(DownloadStatus.Paused))) Pause(item);
            _log.LogInformation("Resumed download after restart: {Key}", snap.DedupeKey);
        }
        _queuePersistence.Clear();

        _pump = Task.Run(() => PumpAsync(_shutdown.Token), CancellationToken.None);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Cancel everything in flight and record it. Anything still active when the app closes is written
    /// to history as cancelled rather than silently vanishing.
    /// </summary>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await _shutdown.CancelAsync().ConfigureAwait(false);

        List<DownloadItem> active = [];
        await _ui.PostAsync(() => active = Items.Where(i => i.IsActive).ToList()).ConfigureAwait(false);

        foreach (var item in active)
        {
            try { await item.Cts.CancelAsync().ConfigureAwait(false); } catch { /* already disposed */ }
        }

        await _ui.PostAsync(() =>
        {
            foreach (var item in active)
            {
                if (!item.IsActive) continue;
                item.Message ??= _strings.Get(StringKey.Downloads_Err_Interrupted);
                item.TransitionTo(DownloadStatus.Cancelled, "app shutdown");
                History.Insert(0, new DownloadHistoryEntry(
                    DownloadHistoryEntry.From(item, DownloadStatus.Cancelled), _strings));
                item.SettleCompletion(null);
            }
            PersistHistory();
            _queuePersistence.Save(Items);
        }).ConfigureAwait(false);

        if (_pump is not null)
        {
            try { await _pump.WaitAsync(TimeSpan.FromSeconds(3), cancellationToken).ConfigureAwait(false); }
            catch { /* pump is parked on _kick; shutdown proceeds regardless */ }
        }

        _shutdown.Dispose();
    }

    // ── Public API ───────────────────────────────────────────────────

    /// <summary>UX-002: when false the pump leaves Queued items parked. Enqueue still works —
    /// they pile up until resumed. Raised as <see cref="AcceptingNewChanged"/> for the UI.</summary>
    public bool AcceptingNew { get; private set; } = true;
    public event EventHandler? AcceptingNewChanged;

    public void SetAcceptingNew(bool value) => _ui.Invoke(() =>
    {
        if (AcceptingNew == value) return;
        AcceptingNew = value;
        AcceptingNewChanged?.Invoke(this, EventArgs.Empty);
        Metrics.Increment("download.queue_pause", ("paused", !value));
        if (value) Kick();
    });

    /// <summary>
    /// Add a job, or return the existing active item with the same
    /// <see cref="DownloadJob.DedupeKey"/>. This is the app-wide replacement for the per-page
    /// <c>if (IsBusy) return;</c> gates and for the HTTP server's duplicate-appid 409 check.
    /// </summary>
    private readonly object _enqueueGate = new();

    public DownloadItem Enqueue(DownloadJob job)
    {
        // The dedupe check-then-add must be atomic even when callers bypass the UI dispatcher
        // (e.g. a background service thread whose Dispatcher.CurrentDispatcher isn't the UI one —
        // each would serialize on a different dispatcher and race).
        lock (_enqueueGate)
            return _ui.Invoke(() =>
            {
                if (FindActiveCore(job.DedupeKey) is { } existing)
                {
                    Metrics.Increment("download.deduped", ("kind", job.Kind.ToString()));
                    _log.LogDebug("Download already queued, reusing item: {Key}", job.DedupeKey);
                    return existing;
                }

                using var scope = Correlation.Scope(_log, "download.enqueue",
                    ("DedupeKey", job.DedupeKey), ("AppId", job.AppId), ("Kind", job.Kind.ToString()));
                var item = new DownloadItem(job, strings: _strings) { UtcNow = () => _clock.UtcNow.UtcDateTime };
                Items.Add(item);
                item.PropertyChanged += OnItemPropertyChanged;
                // LT-QUEUE-005: an edge (or transitive chain) back to itself could never settle — fail it
                // now rather than leaving a row parked in Queued forever.
                if (item.Job.DependsOn is { Count: > 0 } && CreatesDependencyCycle(item))
                {
                    _log.LogWarning("Download {Key} enqueued with a dependency cycle", job.DedupeKey);
                    Finish(item, DownloadStatus.Failed,
                        _strings.Get(StringKey.Downloads_Err_Dependency), null);
                    return item;
                }
                StateChanged?.Invoke(this, EventArgs.Empty);
                _queuePersistence.Save(Items);
                Kick();
                return item;
            });
    }

    /// <summary>The in-flight item for a dedupe key, or null.</summary>
    public DownloadItem? FindActive(string dedupeKey) =>
        _ui.Invoke(() => FindActiveCore(dedupeKey));

    private DownloadItem? FindActiveCore(string dedupeKey) =>
        Items.FirstOrDefault(i => i.IsActive &&
            string.Equals(i.Job.DedupeKey, dedupeKey, StringComparison.OrdinalIgnoreCase));

    public void Cancel(DownloadItem item) => _ui.Invoke(() =>
    {
        if (!item.IsActive) return;

        // Nothing is running for a Queued item (it never entered RunItemAsync) OR for a Paused one
        // (Pause cancelled the token and RunItemAsync already returned at its PauseRequested check), so
        // in both cases no one is left to observe the token and settle the item — this has to do it.
        //
        // Paused used to be missed here, which left the row stuck: Cancel appeared to do nothing, and
        // because Paused counts as active it offered no Remove either, so Resume was the only way out.
        // Retrying is in the same boat: the job already threw and only the backoff timer is
        // outstanding — cancelling the token aborts that wait, and Finish below settles the row.
        bool nothingRunning = item.Status is DownloadStatus.Queued or DownloadStatus.Paused
            or DownloadStatus.Retrying;

        try { item.Cts.Cancel(); } catch { /* CTS may already be disposed by a prior cancel */ }
        if (nothingRunning)
        {
            item.PauseRequested = false; // settled, not parked: don't let a later path read it as a pause
            Finish(item, DownloadStatus.Cancelled, _strings.Get(StringKey.Err_CancelledByUser), null);
        }
        Kick();
    });

    /// <summary>
    /// Pause a running depot download. Kills the child process but leaves its bytes on disk; Resume
    /// picks up from the first unfinished depot. Only depot jobs can pause (see DownloadItem.CanPause) —
    /// they're the only kind whose partial work survives the process dying.
    /// </summary>
    public void Pause(DownloadItem item) => _ui.Invoke(() =>
    {
        if (!item.CanPause) return;
        item.PauseRequested = true;
        item.TransitionTo(DownloadStatus.Paused, "user pause");
        item.BytesPerSecond = 0;
        item.Eta = null;
        try { item.Cts.Cancel(); } catch { /* already disposed */ }
        StateChanged?.Invoke(this, EventArgs.Empty);
    });

    /// <summary>Resume a paused depot download from the first depot it hadn't finished.</summary>
    public void Resume(DownloadItem item) => _ui.Invoke(() =>
    {
        if (!item.CanResume) return;
        item.PauseRequested = false;
        item.NeedsValidate = true;   // the interrupted depot must be re-hashed, not trusted
        item.ResetCts();
        item.TransitionTo(DownloadStatus.Queued, "user resume");
        StateChanged?.Invoke(this, EventArgs.Empty);
        Kick();
    });

    /// <summary>Re-enqueue a failed or cancelled item's job as a fresh item at the tail.</summary>
    public DownloadItem Retry(DownloadItem item)
    {
        _ui.Invoke(() => Remove(item));
        var fresh = Enqueue(item.Job);

        // A depot job's progress lives on disk, not in the item, so a retry must inherit what the failed
        // attempt finished. Without this the new item restarts at depot 1 with NeedsValidate false, and
        // the half-written depot that caused the failure would be skipped as "already complete" —
        // silently leaving a corrupt install.
        if (item.Job.Kind is DownloadKind.Depot && !ReferenceEquals(fresh, item))
        {
            foreach (long id in item.CompletedDepots) fresh.CompletedDepots.Add(id);

            // Same reasoning for the files themselves: they are on disk under the SAME output folder, so
            // without this a cancel of the retry would offer to delete only what the retry re-created and
            // orphan the rest — and with nothing recorded yet it suppresses the prompt entirely.
            foreach (string f in item.CreatedFiles) fresh.CreatedFiles.Add(f);

            fresh.NeedsValidate = true;
        }
        return fresh;
    }

    /// <summary>Move a pending item up (-1) or down (+1). No-op once it has started.</summary>
    public void Move(DownloadItem item, int delta) => _ui.Invoke(() =>
    {
        if (item.Status != DownloadStatus.Queued) return;
        int from = Items.IndexOf(item);
        if (from < 0) return;
        int to = Math.Clamp(from + delta, 0, Items.Count - 1);
        if (to == from) return;
        Items.Move(from, to);
        Kick();
    });

    /// <summary>Drop a finished item from the active list. History keeps the record.</summary>
    public void Remove(DownloadItem item) => _ui.Invoke(() =>
    {
        if (item.IsActive) return;
        item.PropertyChanged -= OnItemPropertyChanged;
        Items.Remove(item);
        item.Dispose();
        StateChanged?.Invoke(this, EventArgs.Empty);
        _queuePersistence.Save(Items);
    });

    public void ClearHistory() => _ui.Invoke(() =>
    {
        History.Clear();
        PersistHistory();
    });

    /// <summary>Drop one finished download from the history. Nothing on disk is touched.</summary>
    public void RemoveHistory(DownloadHistoryEntry entry) => _ui.Invoke(() =>
    {
        if (History.Remove(entry)) PersistHistory();
    });

    /// <summary>
    /// UX-001 "from cache": record a vault apply as a history entry. Reinstalling a stored variant
    /// never passes through the pump (there is no download), so without this the user sees no
    /// provenance for where the live lua came from. <see cref="LuaVault.Apply"/> verifies the
    /// content hash before copying, which is what the "vault-hash" verification key claims.
    /// </summary>
    public void RecordLocalApply(long appId, string title, string subTitle, long bytes, string? revealPath) =>
        _ui.Invoke(() =>
        {
            var record = new DownloadHistoryRecord(
                $"vault-{appId}-{_clock.UtcNow.ToUnixTimeMilliseconds()}", "Vault", appId, title, subTitle,
                bytes, DownloadStatus.Completed.ToString(), Message: null,
                _clock.UtcNow.ToUnixTimeMilliseconds(), revealPath,
                Source: "luavault", Verification: "vault-hash");
            History.Insert(0, new DownloadHistoryEntry(record, _strings));
            while (History.Count > 100) History.RemoveAt(History.Count - 1);
            PersistHistory();
        });

    /// <summary>
    /// PLG-001: record a plugin lifecycle event (install/update/uninstall) on the shared history
    /// feed. These actions never pass through the pump either, and the Plugin page renders the
    /// <c>Source == "plugin"</c> slice of this same list as its recent activity.
    /// </summary>
    public void RecordPluginAction(string title, string subTitle, bool ok, string? error = null) =>
        _ui.Invoke(() =>
        {
            var record = new DownloadHistoryRecord(
                $"plugin-{_clock.UtcNow.ToUnixTimeMilliseconds()}", "Plugin", 0, title, subTitle,
                0, (ok ? DownloadStatus.Completed : DownloadStatus.Failed).ToString(), error,
                _clock.UtcNow.ToUnixTimeMilliseconds(), RevealPath: null,
                Source: "plugin", Verification: null);
            History.Insert(0, new DownloadHistoryEntry(record, _strings));
            while (History.Count > 100) History.RemoveAt(History.Count - 1);
            PersistHistory();
        });

    private void OnItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!string.Equals(e.PropertyName, nameof(DownloadItem.Status))) return;
        StateChanged?.Invoke(this, EventArgs.Empty);
        // LT-QUEUE-002: every transition lands on disk, not just the settle ones — a crash
        // mid-download then replays exactly where the item actually stood.
        SchedulePersist();
    }

    /// <summary>Coalesces bursts of transitions into one atomic write ~250 ms out. A transition
    /// arriving while a save sleeps is covered by that save (the snapshot reads live state);
    /// one arriving after the flag resets schedules the next pass.</summary>
    private int _persistQueued;

    private void SchedulePersist()
    {
        if (Interlocked.Exchange(ref _persistQueued, 1) != 0) return;
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromMilliseconds(250), CancellationToken.None).ConfigureAwait(false);
            try
            {
                await _ui.PostAsync(() => _queuePersistence.Save(Items)).ConfigureAwait(false);
            }
            catch (Exception ex) { _log.LogDebug(ex, "Deferred queue persist skipped"); }
            finally { Interlocked.Exchange(ref _persistQueued, 0); }
        }, CancellationToken.None);
    }

    // ── Scheduler ────────────────────────────────────────────────────

    private void Kick()
    {
        try { _kick.Release(); }
        catch (SemaphoreFullException) { /* already signalled */ }
        catch (ObjectDisposedException) { /* shutting down */ }
    }

    private async Task PumpAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await _kick.WaitAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }

            try
            {
                await _ui.PostAsync(StartEligible).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _log.LogDebug(ex, "Download pump cycle failed");
            }
        }
    }

    /// <summary>Start every queued item the concurrency policy admits. Dispatcher thread only.</summary>
    private void StartEligible()
    {
        if (!AcceptingNew) return; // queue paused: queued items stay parked until resumed

        // Snapshot first: RunItemAsync can settle an item synchronously and mutate Items re-entrantly.
        var ready = Items.Where(i => i.Status == DownloadStatus.Queued
                                     && !i.Cts.IsCancellationRequested).ToList();

        // LT-QUEUE-001: items already Downloading hold slots; each admitted item joins them so
        // starts decided in this same cycle count against each other. An item the policy refuses
        // stays Queued — the Kick in RunItemAsync's finally retries when a slot frees.
        var policy = _policySource();
        var inFlight = Items.Where(i => i.Status == DownloadStatus.Downloading).ToList();

        foreach (var item in ready)
        {
            // LT-QUEUE-005: operation graph — edges gate before the policy does. A dep that failed
            // cancels the dependent outright (settling inside the ready loop is safe: Finish only
            // mutates that one item); a dep still working keeps it Queued for the next settle kick.
            if (!DependenciesSatisfied(item, out bool depFailed))
            {
                if (depFailed)
                    Finish(item, DownloadStatus.Cancelled,
                        _strings.Get(StringKey.Downloads_Err_Dependency), null);
                continue;
            }
            if (!policy.Admits(item, inFlight)) continue;
            item.TransitionTo(DownloadStatus.Downloading, "pump start");
            inFlight.Add(item);
            StateChanged?.Invoke(this, EventArgs.Empty);
            _ = RunItemAsync(item);
        }
    }

    /// <summary>LT-QUEUE-005: true when every edge of <paramref name="item"/> is satisfied (settled
    /// Completed or already gone from the queue). <paramref name="dependencyFailed"/> marks the
    /// terminal-failure case the caller must settle — a dep that ended Failed/Cancelled can never
    /// turn green later, so the dependent is cancelled now instead of waiting forever.</summary>
    private bool DependenciesSatisfied(DownloadItem item, out bool dependencyFailed)
    {
        dependencyFailed = false;
        if (item.Job.DependsOn is not { Count: > 0 } deps) return true;
        foreach (string key in deps)
        {
            var dep = Items.FirstOrDefault(x =>
                string.Equals(x.Job.DedupeKey, key, StringComparison.OrdinalIgnoreCase));
            if (dep is null || dep.Status == DownloadStatus.Completed) continue;
            if (dep.Status is DownloadStatus.Failed or DownloadStatus.Cancelled)
            {
                dependencyFailed = true;
                return false;
            }
            return false; // still queued, running, paused or retrying → wait for the next kick
        }
        return true;
    }

    /// <summary>LT-QUEUE-005: true when following the item's edges through the queue's active
    /// items loops back to itself. Checked once at enqueue — a cycle found later would just be
    /// an unstartable item, so refusing it up front is the honest signal.</summary>
    private bool CreatesDependencyCycle(DownloadItem item)
    {
        var edges = Items.ToDictionary(i => i.Job.DedupeKey,
            i => i.Job.DependsOn ?? (IReadOnlyList<string>)[], StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var stack = new Stack<string>(item.Job.DependsOn ?? []);
        while (stack.TryPop(out string? key))
        {
            if (!seen.Add(key)) continue;
            if (string.Equals(key, item.Job.DedupeKey, StringComparison.OrdinalIgnoreCase)) return true;
            if (edges.TryGetValue(key, out var next))
                foreach (string n in next) stack.Push(n);
        }
        return false;
    }

    private async Task RunItemAsync(DownloadItem item)
    {
        DownloadedFile? file = null;
        var ct = item.Cts.Token;

        try
        {
            // ── 1. Download ──────────────────────────────────────────
            file = await DownloadFileAsync(item, ct).ConfigureAwait(false);

            // ── 2. Optional confirmation gate ────────────────────────
            if (!await ConfirmGatePassedAsync(item, file, ct).ConfigureAwait(false)) return;

            // ── 3. Install (always serialized) ───────────────────────
            await InstallFileAsync(item, file, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // A pause cancels the same token a real cancel does. Leave the item parked in Paused and
            // keep its bytes: Resume re-enters this method and skips the depots already finished.
            if (item.PauseRequested) return;
            if (file is not null) DeleteStaged(file.FilePath);
            await _ui.PostAsync(() =>
                Finish(item, DownloadStatus.Cancelled, _strings.Get(StringKey.Err_CancelledByUser), null)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await HandleJobFailureAsync(item, file, ex).ConfigureAwait(false);
        }
        finally
        {
            Kick();
        }
    }

    /// <summary>RunItemAsync phase 1: fetch the job's bytes to a staged file. Background thread.</summary>
    private async Task<DownloadedFile> DownloadFileAsync(DownloadItem item, CancellationToken ct)
    {
        // Progress is time-throttled here rather than in the services: a report arrives per 80 KB
        // chunk (~25,000 for a 2 GB zip) and posting each one would flood the UI thread.
        long lastPostTicks = 0;
        var sink = new ProgressRelay<DownloadProgress>(p =>
        {
            long now = _clock.UtcNow.Ticks;
            bool done = p.TotalBytes is > 0 && p.BytesRead >= p.TotalBytes.Value;
            if (!done && now - lastPostTicks < TimeSpan.TicksPerMillisecond * 100) return;
            lastPostTicks = now;
            _ui.Post(() => item.ApplySample(p.BytesRead, p.TotalBytes));
        });

        return await Task.Run(() => item.Job.DownloadAsync(item, sink, ct), ct).ConfigureAwait(false);
    }

    /// <summary>
    /// RunItemAsync phase 2: the job's optional confirmation gate. True = proceed to install;
    /// false = the gate declined (or cancellation landed) and the item has already been settled
    /// as cancelled, so the caller returns.
    /// </summary>
    private async Task<bool> ConfirmGatePassedAsync(DownloadItem item, DownloadedFile file, CancellationToken ct)
    {
        if (item.Job.ConfirmAsync is not { } confirm) return true;

        await _ui.PostAsync(() =>
        {
            item.TransitionTo(DownloadStatus.AwaitingConfirmation, "confirm gate");
            StateChanged?.Invoke(this, EventArgs.Empty);
        }).ConfigureAwait(false);

        bool proceed;
        try { proceed = await confirm(file, item, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) { proceed = false; }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "Download confirm gate threw; treating as declined");
            proceed = false;
        }

        if (proceed && !ct.IsCancellationRequested) return true;

        DeleteStaged(file.FilePath);
        await _ui.PostAsync(() =>
            Finish(item, DownloadStatus.Cancelled, _strings.Get(StringKey.Add_Status_Cancelled), null)).ConfigureAwait(false);
        return false;
    }

    /// <summary>RunItemAsync phase 3: consume the staged file, serialized behind <see cref="_installGate"/>.</summary>
    private async Task InstallFileAsync(DownloadItem item, DownloadedFile file, CancellationToken ct)
    {
        await _ui.PostAsync(() => item.TransitionTo(DownloadStatus.Installing, "install start")).ConfigureAwait(false);

        await _installGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        JobResult result;
        try
        {
            result = await Task.Run(() => item.Job.InstallAsync(file, item, ct), CancellationToken.None).ConfigureAwait(false);
        }
        finally { _installGate.Release(); }

        await _ui.PostAsync(() => Finish(
            item,
            result.Ok ? DownloadStatus.Completed : DownloadStatus.Failed,
            result.Message,
            result)).ConfigureAwait(false);
    }

    /// <summary>Settle an item whose job threw something other than cancellation.</summary>
    private async Task HandleJobFailureAsync(DownloadItem item, DownloadedFile? file, Exception ex)
    {
        if (file is not null) DeleteStaged(file.FilePath);
        _log.LogDebug(ex, "Download job failed: {Key}", item.Job.DedupeKey);
        // Both of these carry a message meant for the user; anything else is unexpected, so it gets
        // the generic text and the detail goes to the log above.
        string message = ex is ApiException or DownloadAbortedException
            ? ex.Message
            : string.Format(CultureInfo.CurrentCulture, _strings.Get(StringKey.Add_Err_Download),
                _strings.Get(StringKey.Nav_SignInDiscord));

        // Some aborts are not failures — a declined elevation prompt, or a runtime that installed but
        // wants a reboot. Those settle as Cancelled so they don't read as something having broken.
        var status = ex is DownloadAbortedException { IsCancellation: true }
            ? DownloadStatus.Cancelled
            : DownloadStatus.Failed;

        // LT-DIAG-001: the typed code travels with the item → the history row carries it for
        // diagnostics grouping, and the same classification feeds the metrics tag below.
        item.Failure = FailureClassifier.FromException(ex, item.Job.DedupeKey);

        // DOW-008: transient failures retry themselves with backoff before going terminal.
        // Bounded (MaxAutoAttempts) and never for credential/404-type errors.
        if (status == DownloadStatus.Failed
            && item.AutoRetryAttempt < DownloadRetryPolicy.MaxAutoAttempts
            && DownloadRetryPolicy.IsRetryable(ex))
        {
            await AutoRetryAsync(item, ex).ConfigureAwait(false);
            return;
        }

        await _ui.PostAsync(() => Finish(item, status, message, null)).ConfigureAwait(false);
    }

    /// <summary>
    /// DOW-008: park a failed item in <see cref="DownloadStatus.Retrying"/> for the policy's
    /// backoff, then transition it back to Queued so the pump picks it up again. The SAME item
    /// is reused — not a fresh enqueue — so depot progress (<see cref="DownloadItem.CompletedDepots"/>)
    /// and <see cref="DownloadItem.CreatedFiles"/> survive intact.
    /// </summary>
    /// <remarks>
    /// The wait observes a linked token: cancelling the row or shutting the app down aborts the
    /// delay and the item settles as cancelled instead of springing back to life afterwards.
    /// </remarks>
    private async Task AutoRetryAsync(DownloadItem item, Exception cause)
    {
        var attempt = item.AutoRetryAttempt + 1;
        var delay = DownloadRetryPolicy.Backoff(attempt);

        await _ui.PostAsync(() =>
        {
            if (!item.IsActive) return;
            item.AutoRetryAttempt = attempt;
            item.RetryWaitCts = CancellationTokenSource.CreateLinkedTokenSource(item.Cts.Token);
            item.Message = string.Format(CultureInfo.CurrentCulture, _strings.Get(StringKey.Downloads_AutoRetryScheduled),
                attempt, DownloadRetryPolicy.MaxAutoAttempts, (int)delay.TotalSeconds);
            item.TransitionTo(DownloadStatus.Retrying, $"auto retry {attempt}: {cause.GetType().Name}");
            Metrics.Increment("download.auto_retry",
                ("kind", item.Job.Kind.ToString()), ("attempt", attempt.ToString(CultureInfo.InvariantCulture)));
            StateChanged?.Invoke(this, EventArgs.Empty);
        }).ConfigureAwait(false);

        if (item.RetryWaitCts is null) return; // settled while we were posting

        try { await Task.Delay(delay, item.RetryWaitCts.Token).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            // User cancelled (or shutdown) during the backoff — settle as cancelled, not retried.
            await _ui.PostAsync(() =>
                Finish(item, DownloadStatus.Cancelled, _strings.Get(StringKey.Err_CancelledByUser), null)).ConfigureAwait(false);
            return;
        }

        await _ui.PostAsync(() =>
        {
            if (!item.IsActive || _shutdown.IsCancellationRequested) return;
            try { item.RetryWaitCts?.Dispose(); } catch { /* best effort */ }
            item.RetryWaitCts = null;
            item.ResetCts();
            // Depot jobs must re-hash the interrupted depot's on-disk bytes — same reasoning as Resume.
            if (item.Job.Kind is DownloadKind.Depot) item.NeedsValidate = true;
            item.TransitionTo(DownloadStatus.Queued, $"auto retry {attempt} firing");
            StateChanged?.Invoke(this, EventArgs.Empty);
            Kick();
        }).ConfigureAwait(false);
    }

    /// <summary>Settle an item into a terminal state and record it. Dispatcher thread only.</summary>
    private void Finish(DownloadItem item, DownloadStatus status, string? message, JobResult? result)
    {
        if (!item.IsActive) return; // already settled (e.g. cancelled while queued)

        item.Message = message;
        using var scope = Correlation.Scope(_log, "download.finish",
            ("DedupeKey", item.Job.DedupeKey), ("AppId", item.AppId),
            ("Status", status.ToString()), ("Bytes", item.BytesRead));
        if (!item.TransitionTo(status, message ?? status.ToString())
            && item.LastInvalidTransition is { } bad)
            _log.LogWarning("Illegal download transition refused: {Bad}", bad);
        _log.LogDebug("Download settled {DedupeKey} → {Status}", item.Job.DedupeKey, status);

        // OBS-003: duration + failure-source counters.
        Metrics.RecordDuration("download.ms",
            (_clock.Now - item.EnqueuedAt).TotalMilliseconds,
            ("kind", item.Job.Kind.ToString()), ("status", status.ToString()));
        if (status == DownloadStatus.Failed)
            Metrics.Increment("download.failure",
                ("kind", item.Job.Kind.ToString()),
                ("code", item.Failure?.Code ?? "unclassified"),
                ("reason", item.LastTransitionReason ?? "unknown"));
        // MET-001: an auto-retried item that completes proves the retry policy works — count those
        // separately from first-shot successes.
        if (status == DownloadStatus.Completed && item.AutoRetryAttempt > 0)
            Metrics.Increment("download.retry_succeeded",
                ("kind", item.Job.Kind.ToString()),
                ("attempts", item.AutoRetryAttempt.ToString(CultureInfo.InvariantCulture)));

        // Before the history row is built: From() copies the reveal path off the item, and settling the
        // result (which carries it) happens further down.
        item.RecordInstalledPath(result?.InstalledPath);

        History.Insert(0, new DownloadHistoryEntry(DownloadHistoryEntry.From(item, status), _strings));
        while (History.Count > 100) History.RemoveAt(History.Count - 1);
        PersistHistory();

        item.SettleCompletion(result);

        // Per-job continuation only. There is deliberately no queue-wide "finished" event: each entry
        // point already reports its own outcome, and a global subscriber double-notified all of them.
        try { item.Job.OnFinished?.Invoke(item, result); }
        catch (Exception ex) { _log.LogDebug(ex, "Download OnFinished continuation threw"); }

        StateChanged?.Invoke(this, EventArgs.Empty);

        // A successful item has nothing left to act on — History keeps the record, so clear it from the
        // queue. Failed/Cancelled stay put: their message and Retry button are the only copy the user gets.
        _queuePersistence.Save(Items);
        if (status == DownloadStatus.Completed) _ = AutoDismissAsync(item);
    }

    /// <summary>Drop a completed item from the queue after a beat, so the user can read the outcome first.</summary>
    private async Task AutoDismissAsync(DownloadItem item)
    {
        try { await Task.Delay(AutoDismissDelay, _shutdown.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) { return; } // shutting down; leave the list alone

        try
        {
            await _ui.PostAsync(() =>
            {
                // Re-check: the user may have dismissed it, or Retry may have swapped it out.
                if (item.Status == DownloadStatus.Completed && Items.Contains(item)) Remove(item);
            }).ConfigureAwait(false);
        }
        catch (Exception ex) { _log.LogDebug(ex, "Auto-dismiss failed"); }
    }

    private void PersistHistory()
    {
        try { _cache.SaveDownloadHistory(History.Select(h => h.Record)); }
        catch (Exception ex) { _log.LogDebug(ex, "Persisting download history failed"); }
    }

    /// <summary>Best-effort delete of a staged file the install never consumed.</summary>
    private void DeleteStaged(string path)
    {
        try { if (_fs.FileExists(path)) _fs.DeleteFile(path); } catch { /* best effort */ }
    }
}
