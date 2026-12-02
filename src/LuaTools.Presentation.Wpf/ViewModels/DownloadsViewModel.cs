using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LuaTools.Presentation.Services;
using LuaTools.Domain;
using LuaTools.Application.Abstractions;
using LuaTools.Infrastructure.Downloads;
using LuaTools.Domain.Downloads;

using System.Globalization;
namespace LuaTools.Presentation.ViewModels;

/// <summary>
/// The Downloads page. A thin projection over <see cref="DownloadQueue"/>: it holds no download state
/// of its own, so the queue stays the single source of truth for every entry point (Add, Fixes, the
/// store plugin and the protocol handler).
/// </summary>
public partial class DownloadsViewModel : ObservableObject
{
    private readonly DownloadQueue _queue;

    private readonly ManifestJobFactory _jobs;
    private readonly SteamAutoCrackService _sac;
    private readonly ToastService _toast;
    private readonly IDialogService _dialogs;

    public DownloadsViewModel(DownloadQueue queue, ManifestJobFactory jobs, SteamAutoCrackService sac,
        ToastService toast, IDialogService? dialogs = null)
    {
        _queue = queue;
        _jobs = jobs;
        _sac = sac;
        _toast = toast;
        _dialogs = dialogs ?? NullDialogService.Instance;

        _queue.Items.CollectionChanged += (_, _) => RaiseCounts();
        _queue.History.CollectionChanged += (_, _) => RaiseCounts();
        _queue.StateChanged += (_, _) => RaiseCounts();
        _queue.AcceptingNewChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(IsQueuePaused));
            OnPropertyChanged(nameof(QueuePauseLabel));
        };

        // UX-002: status filter over the live item list. StateChanged covers status transitions
        // (the collection itself doesn't change when an item moves Queued → Downloading).
        ItemsView = (ListCollectionView)CollectionViewSource.GetDefaultView(_queue.Items);
        ItemsView.Filter = o => o is DownloadItem i && MatchesFilter(i);
        _queue.StateChanged += (_, _) => ItemsView.Refresh();

        // DOW-006: free-text search over the history list (title/subtitle/status/provider).
        HistoryView = (ListCollectionView)CollectionViewSource.GetDefaultView(_queue.History);
        HistoryView.Filter = o => o is DownloadHistoryEntry e && MatchesHistorySearch(e);
        ((INotifyCollectionChanged)HistoryView).CollectionChanged += (_, _) => RebuildHistoryRows();
        RebuildHistoryRows();
    }

    /// <summary>Bound directly by the view: <c>ItemsView</c> (filtered) and <c>Queue.History</c>.</summary>
    public DownloadQueue Queue => _queue;

    /// <summary>Filtered view of <see cref="DownloadQueue.Items"/> per <see cref="StatusFilter"/>.</summary>
    public ListCollectionView ItemsView { get; }

    /// <summary>Status filter for the queue list. "" = all; otherwise one DownloadStatus name
    /// ("Queued", "Downloading", "Installing", "Paused", "Failed") or "Active" for any in-flight.</summary>
    [ObservableProperty]
    private string _statusFilter = "";

    /// <summary>ComboBox index ↔ StatusFilter string. Order mirrors the ComboBoxItems in the view.</summary>
    public int StatusFilterIndex
    {
        get => StatusFilter switch
        {
            "Active" => 1,
            "Queued" => 2,
            "Downloading" => 3,
            "Installing" => 4,
            "Paused" => 5,
            "Failed" => 6,
            _ => 0,
        };
        set
        {
            StatusFilter = value switch
            {
                1 => "Active",
                2 => "Queued",
                3 => "Downloading",
                4 => "Installing",
                5 => "Paused",
                6 => "Failed",
                _ => "",
            };
            OnPropertyChanged(nameof(StatusFilterIndex));
        }
    }

    partial void OnStatusFilterChanged(string value) => ItemsView.Refresh();

    /// <summary>DOW-006: filtered view of <see cref="DownloadQueue.History"/> by the search box.</summary>
    public ListCollectionView HistoryView { get; }

    // PERF-001: the page has one outer ScrollViewer, so a list inside it can never virtualize
    // (it gets infinite height). Instead, cap the rendered history at a window of rows and
    // grow it on demand — bounds layout cost even with thousands of entries.
    private const int HistoryPageSize = 100;
    private int _historyLimit = HistoryPageSize;

    /// <summary>Materialized window of <see cref="HistoryView"/> actually bound by the view.</summary>
    public ObservableCollection<DownloadHistoryEntry> HistoryRows { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMoreHistory))]
    private int _remainingHistoryCount;

    public bool HasMoreHistory => RemainingHistoryCount > 0;

    [RelayCommand]
    private void ShowMoreHistory()
    {
        _historyLimit += HistoryPageSize;
        RebuildHistoryRows();
    }

    private void RebuildHistoryRows()
    {
        HistoryRows.Clear();
        var total = 0;
        foreach (DownloadHistoryEntry e in HistoryView)
        {
            total++;
            if (HistoryRows.Count < _historyLimit) HistoryRows.Add(e);
        }
        RemainingHistoryCount = total - HistoryRows.Count;
    }

    [ObservableProperty]
    private string _historySearchText = "";

    partial void OnHistorySearchTextChanged(string value) => HistoryView.Refresh();

    /// <summary>DOW-006: history sort — newest first by default; toggled by the header button.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HistorySortLabel))]
    private bool _historyNewestFirst = true;

    public string HistorySortLabel => HistoryNewestFirst
        ? Resources.Strings.Downloads_Sort_Newest
        : Resources.Strings.Downloads_Sort_Oldest;

    [RelayCommand]
    private void ToggleHistorySort() => HistoryNewestFirst = !HistoryNewestFirst;

    partial void OnHistoryNewestFirstChanged(bool value)
    {
        HistoryView.SortDescriptions.Clear();
        HistoryView.SortDescriptions.Add(new System.ComponentModel.SortDescription(
            "Record.CompletedAtMs",
            value ? System.ComponentModel.ListSortDirection.Descending
                  : System.ComponentModel.ListSortDirection.Ascending));
    }

    private bool MatchesHistorySearch(DownloadHistoryEntry e)
    {
        var q = HistorySearchText.Trim();
        if (q.Length == 0) return true;
        return e.Title.Contains(q, StringComparison.OrdinalIgnoreCase)
            || e.SubTitle.Contains(q, StringComparison.OrdinalIgnoreCase)
            || e.StatusLabel.Contains(q, StringComparison.OrdinalIgnoreCase)
            || e.AppId.ToString(CultureInfo.InvariantCulture).Contains(q)
            || (e.Source?.Contains(q, StringComparison.OrdinalIgnoreCase) == true);
    }

    private bool MatchesFilter(DownloadItem i) => StatusFilter switch
    {
        "" => true,
        "Active" => i.IsActive,
        var f => string.Equals(i.Status.ToString(), f, StringComparison.OrdinalIgnoreCase),
    };

    /// <summary>UX-002: queue-level pause — new jobs stay Queued until resumed.</summary>
    public bool IsQueuePaused => !_queue.AcceptingNew;

    public string QueuePauseLabel => IsQueuePaused
        ? Resources.Strings.Downloads_Action_ResumeQueue
        : Resources.Strings.Downloads_Action_PauseQueue;

    /// <summary>Set by App: jump to the page that owns an item's pending confirmation.</summary>
    public Action<DownloadItem>? RevealItem { get; set; }

    /// <summary>Empty-state "go add something" link — wired in App to NavigateToAdd.</summary>
    public Action? NavigateToAdd { get; set; }

    [RelayCommand]
    private void OpenAdd() => NavigateToAdd?.Invoke();

    public bool HasItems => _queue.Items.Count > 0;
    public bool HasHistory => _queue.History.Count > 0;
    public bool IsEmpty => !HasItems;

    private void RaiseCounts()
    {
        OnPropertyChanged(nameof(HasItems));
        OnPropertyChanged(nameof(HasHistory));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(HasFailedItems));
        OnPropertyChanged(nameof(HasFinishedItems));
    }

    // ── Commands ─────────────────────────────────────────────────────

    /// <summary>
    /// Fetch SteamAutoCrack (and the .NET runtime it needs) and open it.
    /// </summary>
    /// <remarks>
    /// Goes through the queue rather than running inline: the first run pulls roughly 100 MB, which needs
    /// a progress row and a Cancel button rather than a frozen-looking window. The job's DedupeKey means
    /// repeated clicks join the running item instead of stacking up.
    /// </remarks>
    [RelayCommand]
    private async Task LaunchSteamAutoCrackAsync()
    {
        // Already installed and runnable → open it now. Going through the queue here would flash a
        // progress row for a launch that transfers nothing AND leave a permanent history entry beside
        // the user's real game downloads, which is the whole reason this fast path exists.
        if (await _sac.TryLaunchIfReadyAsync())
        {
            _ = CheckSteamAutoCrackUpdateAsync();
            return;
        }

        // First run, or the runtime is missing: real work, so it earns a queue row.
#pragma warning disable IDISP004 // returned DownloadItem is queue-owned and disposed by the queue
        _queue.Enqueue(_jobs.CreateSteamAutoCrackJob());
#pragma warning restore IDISP004
    }

    /// <summary>Throttled background update probe. Only queues anything if a newer build actually exists.</summary>
    private async Task CheckSteamAutoCrackUpdateAsync()
    {
        // Fire-and-forget off a UI command: an unobserved fault here must never reach the user.
        try
        {
            if (_queue.FindActive("tool:steamautocrack") is not null) return; // one already in flight
            if (await _sac.IsUpdateAvailableAsync())
#pragma warning disable IDISP004 // returned DownloadItem is queue-owned and disposed by the queue
                _queue.Enqueue(_jobs.CreateSteamAutoCrackJob(launchWhenDone: false));
#pragma warning restore IDISP004
        }
        catch { /* background nicety; never surfaces */ }
    }

    /// <summary>
    /// Cancel an item. A depot download that has already written to disk asks what to do with the files
    /// first — cancelling leaves them behind otherwise, and they are not small.
    /// </summary>
    /// <remarks>
    /// Only depot downloads prompt: they are the only kind that writes a folder rather than a staged file
    /// the queue already cleans up. And only when the downloader actually used that folder, which
    /// <see cref="DepotDownloaderService.HasDownloadedContent"/> establishes from its own marker — the
    /// output directory is user-chosen and may contain unrelated files.
    /// </remarks>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task CancelAsync(DownloadItem item)
    {
        string? outDir = item.Job.OutputPath;
        if (item.Job.Kind is not DownloadKind.Depot
            || !DepotDownloaderService.HasDownloadedContent(outDir))
        {
            _queue.Cancel(item);
            return;
        }

        // Yes = stop and delete, No = stop and keep, Cancel = keep downloading.
        // Escape lands on Cancel, so the accidental keypress is the harmless one.
        var choice = await _dialogs.ChooseAsync(
            Resources.Strings.Depot_Cancel_Title,
            string.Format(CultureInfo.CurrentCulture, Resources.Strings.Depot_Cancel_Body, ByteFormat.Size(item.BytesRead), outDir),
            Resources.Strings.Dialog_Yes, Resources.Strings.Dialog_No, Resources.Strings.Dialog_Cancel,
            isDestructive: true);

        if (choice == DialogChoice.Cancel) return; // leave the download running

        _queue.Cancel(item);
        if (choice != DialogChoice.Primary) return;

        // The kill is asynchronous and the downloader holds handles on everything it pre-allocated, so
        // deleting before the item settles would just fail on a locked file.
#pragma warning disable VSTHRD003 // Completion is a TCS settled by the queue pump — it never resumes
        await item.Completion;    // on a foreign context, so awaiting it here cannot deadlock.
#pragma warning restore VSTHRD003
        if (!DepotDownloaderService.TryDeleteCreatedFiles(outDir, item.CreatedFiles))
            _toast.ShowError(Resources.Strings.Depot_Cancel_Title,
                string.Format(Resources.Strings.Depot_Cancel_DeleteFailed, outDir));
    }

    [RelayCommand]
    private void Retry(DownloadItem item) => _queue.Retry(item);

    /// <summary>DOW-002: expand/collapse the per-row technical detail (kind, path, AppId).</summary>
    [RelayCommand]
    private void ToggleItemDetails(DownloadItem item) => item.IsExpanded = !item.IsExpanded;

    /// <summary>UX-002: pause/start the queue itself — parked items wait, running ones continue.</summary>
    [RelayCommand]
    private void ToggleQueuePause() => _queue.SetAcceptingNew(!_queue.AcceptingNew);

    /// <summary>UX-002: re-enqueue every failed/cancelled item in one click.</summary>
    [RelayCommand]
    private void RetryFailed()
    {
#pragma warning disable IDISP004 // items are queue-owned references, not created here
        foreach (var item in _queue.Items.Where(i => i.CanRetry).ToList())
            _queue.Retry(item);
#pragma warning restore IDISP004
    }

    /// <summary>UX-002: sweep terminal rows (done/failed/cancelled) out of the queue list.
    /// Active and awaiting-confirmation rows stay — removing a running job would cancel it.</summary>
    [RelayCommand]
    private void ClearFinished()
    {
        foreach (var item in _queue.Items.Where(i => i.CanRemove).ToList())
            _queue.Remove(item);
    }

    public bool HasFailedItems => _queue.Items.Any(i => i.CanRetry);
    public bool HasFinishedItems => _queue.Items.Any(i => i.CanRemove);

    /// <summary>Depot downloads only — see <see cref="DownloadItem.CanPause"/>.</summary>
    [RelayCommand]
    private void Pause(DownloadItem item) => _queue.Pause(item);

    [RelayCommand]
    private void Resume(DownloadItem item) => _queue.Resume(item);

    [RelayCommand]
    private void Remove(DownloadItem item) => _queue.Remove(item);

    // ── Row actions (right-click) ────────────────────────────────────
    // Two commands per action because RelayCommand is typed and the queue and the history list bind
    // different row types. Both funnel into the same pair of helpers so the behaviour can't diverge.

    [RelayCommand]
    private void CopyAppId(DownloadItem item) => CopyId(item.AppId);

    [RelayCommand]
    private void CopyHistoryAppId(DownloadHistoryEntry entry) => CopyId(entry.AppId);

    /// <summary>UX-002: the item id IS the correlation id stamped on every log line for it
    /// (OBS-001), so copying it lets support search structured logs for exactly this job.</summary>
    [RelayCommand]
    private void CopyCorrelation(DownloadItem item) => CopyCorrelationText(item.Id);

    [RelayCommand]
    private void CopyHistoryCorrelation(DownloadHistoryEntry entry) => CopyCorrelationText(entry.Id);

    private void CopyCorrelationText(string id)
    {
        if (!Services.Platform.ClipboardHelper.CopyToClipboard(id))
            _toast.Show(Resources.Strings.Common_CopyAppId, Resources.Strings.Err_ClipboardBusy, error: true);
    }

    [RelayCommand]
    private void ShowInFolder(DownloadItem item) => Show(item.RevealPath);

    [RelayCommand]
    private void ShowHistoryInFolder(DownloadHistoryEntry entry) => Show(entry.Record.RevealPath);

    private void CopyId(long appId)
    {
        if (!Services.Platform.ClipboardHelper.CopyToClipboard(appId.ToString(CultureInfo.InvariantCulture)))
            _toast.Show(Resources.Strings.Common_CopyAppId, Resources.Strings.Err_ClipboardBusy, error: true);
    }

    /// <summary>
    /// Open the install location. The path is recorded when the job finishes, so by the time a row can be
    /// right-clicked it is either real or absent — but the user can still have deleted it since.
    /// </summary>
    private void Show(string? path)
    {
        if (!SteamService.ShowInExplorer(path))
            _toast.Show(Resources.Strings.Common_ShowInFolder,
                string.Format(Resources.Strings.Err_PathMissing, path ?? ""), error: true);
    }

    [RelayCommand]
    private void MoveUp(DownloadItem item) => _queue.Move(item, -1);

    [RelayCommand]
    private void MoveDown(DownloadItem item) => _queue.Move(item, +1);

    [RelayCommand]
    private async Task ClearHistoryAsync()
    {
        if (!await _dialogs.ConfirmAsync(
                Resources.Strings.Downloads_Action_ClearHistory,
                string.Format(CultureInfo.CurrentCulture, Resources.Strings.Downloads_ClearHistory_Confirm, _queue.History.Count),
                Resources.Strings.Dialog_Yes, Resources.Strings.Dialog_No,
                isDestructive: true)) // Enter must not wipe the list
            return;

        _queue.ClearHistory();
    }

    /// <summary>
    /// Remove one history row. No confirmation: it deletes a record, not a download, and prompting per
    /// row would be tedious. The bulk Clear history above does confirm, because it cannot be undone.
    /// </summary>
    [RelayCommand]
    private void RemoveHistoryEntry(DownloadHistoryEntry entry) => _queue.RemoveHistory(entry);

    /// <summary>Jump to the page that can resolve this item (e.g. the pending overwrite confirmation).</summary>
    [RelayCommand]
    private void Review(DownloadItem item)
    {
        item.Job.OnReveal?.Invoke();
        RevealItem?.Invoke(item);
    }
}
