using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LuaTools.Presentation.Services;
using LuaTools.Domain;
using LuaTools.Application.Abstractions;
using LuaTools.Domain.Health;

using System.Globalization;
namespace LuaTools.Presentation.ViewModels;

/// <summary>
/// LT-UI-001/DEBT-001: Home is the health dashboard — one unified snapshot of subsystem state,
/// in-flight/interrupted operations, recent errors, updates, and the next recommended action.
/// The cover strip and drop installer stay here, but every health decision comes from
/// <see cref="LuaTools.Infrastructure.Health.HealthService"/> rather than being re-derived in the page.
/// </summary>
public partial class HomeViewModel : ObservableObject
{
    /// <summary>Set by App: navigate to Manage and open this appid's detail (Home "recently added" click).</summary>
    public Action<long>? NavigateToGame { get; set; }

    // Section-navigation hooks wired by App (each → MainWindow.NavigateToXxx).
    public Action? NavigateToPlugin { get; set; }
    public Action? NavigateToManage { get; set; }
    /// <summary>Set by App: navigate to Settings, optionally scrolled to a named section
    /// ("steam", "account", …) via SettingsViewModel.PendingSection.</summary>
    public Action<string?>? NavigateToSettings { get; set; }
    public Action? NavigateToMode { get; set; }
    /// <summary>Set by App: navigate to Downloads applying a queue filter first.</summary>
    public Action<int>? NavigateToDownloads { get; set; }
    public Action? NavigateToAdd { get; set; }
    public Action? NavigateToNotifications { get; set; }

    private readonly SteamService _steam;
    private readonly AuthService _auth;
    private readonly SteamAppListCache _appList;
    private readonly SteamAppInfoCache _appInfo;
    private readonly CoverCache _covers;
    private readonly LuaTools.Infrastructure.Downloads.DownloadQueue _queue;
    private readonly LuaTools.Infrastructure.Health.HealthService _health;
    private readonly LuaTools.Application.Abstractions.IFileSystem _fs;
    private readonly IUiMarshaller _ui;
    private readonly DebounceGate _healthDebounce = new();
    private readonly SemaphoreSlim _captureGate = new(1, 1);

    /// <summary>Drag-and-drop installer shown on the page; refreshes the library after a drop.</summary>
    public DropInstallViewModel Drop { get; }

    // ── Library stats / recently added ─────────────────────────────
    [ObservableProperty] private int _gameCount;
    [ObservableProperty] private string? _updatedLabel;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRecent))]
    private ObservableCollection<LuaTileViewModel> _recent = [];

    public bool HasRecent => Recent.Count > 0;

    // ── Unified health snapshot ────────────────────────────────────
    [ObservableProperty] private bool _isHealthLoading = true;
    [ObservableProperty] private string _overallText = Resources.Strings.Home_Overall_Unknown;
    [ObservableProperty] private string _overallColor = UiPalette.Muted;
    [ObservableProperty] private string _overallGlyph = "QuestionCircle24";
    [ObservableProperty] private string? _recommendationText;
    [ObservableProperty] private string _recommendationColor = UiPalette.Info;
    [ObservableProperty] private string? _recommendationActionId;
    [ObservableProperty] private bool _hasRecommendationAction;

    [ObservableProperty] private ObservableCollection<HealthRowVm> _healthRows = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOperations))]
    private ObservableCollection<HealthOperationVm> _operationRows = [];
    public bool HasOperations => OperationRows.Count > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasErrors))]
    private ObservableCollection<HealthErrorVm> _errorRows = [];
    public bool HasErrors => ErrorRows.Count > 0;

    [ObservableProperty] private ObservableCollection<HealthUpdateVm> _updateRows = [];

    public HomeViewModel(SteamService steam, AuthService auth,
        SteamAppListCache appList, SteamAppInfoCache appInfo, CoverCache covers, DropInstallViewModel drop,
        LuaTools.Infrastructure.Downloads.DownloadQueue queue,
        LuaTools.Infrastructure.Health.HealthService health,
        LuaTools.Application.Abstractions.IFileSystem? fs = null,
        IUiMarshaller? ui = null,
        Infrastructure.Network.ConnectivityService? connectivity = null,
        NotificationCenter? notifications = null,
        Infrastructure.Network.UpdateService? updates = null,
        Infrastructure.Operations.OperationJournalStore? journal = null)
    {
        _fs = fs ?? LuaTools.Infrastructure.FileSystem.PhysicalFileSystem.Instance;
        _ui = ui ?? new Services.Platform.WpfUiMarshaller();
        _steam = steam;
        _auth = auth;
        _appList = appList;
        _appInfo = appInfo;
        _covers = covers;
        _queue = queue;
        _health = health;
        Drop = drop;

        // Event-driven refresh is local-only and debounced: queue/connectivity/notification events
        // can fire in bursts, while plugin/mode remote probes remain cached inside HealthService.
        _queue.StateChanged += (_, _) => ScheduleHealthRefresh();
        _auth.AuthStateChanged += (_, _) => ScheduleHealthRefresh();
        if (connectivity is not null) connectivity.StatusChanged += (_, _) => ScheduleHealthRefresh();
        if (notifications is not null) notifications.Items.CollectionChanged += (_, _) => ScheduleHealthRefresh();
        if (updates is not null) updates.UpdateStateChanged += (_, _) => ScheduleHealthRefresh();
        if (journal is not null) journal.Changed += (_, _) => ScheduleHealthRefresh();
    }

    /// <summary>Open a recently-added game in the Manage detail view.</summary>
    [RelayCommand]
    private void OpenGame(LuaTileViewModel tile) => NavigateToGame?.Invoke(tile.AppId);

    [RelayCommand] private void OpenManage() => NavigateToManage?.Invoke();
    [RelayCommand] private void OpenNotifications() => NavigateToNotifications?.Invoke();

    [RelayCommand]
    private void RefreshHealth() => _ = RefreshHealthAsync(includeRemote: true, CancellationToken.None);

    [RelayCommand]
    private void OpenSubsystem(HealthRowVm row)
    {
        switch (row.Subsystem)
        {
            case HealthSubsystem.Steam: NavigateToSettings?.Invoke("steam"); break;
            case HealthSubsystem.Account: NavigateToSettings?.Invoke("account"); break;
            case HealthSubsystem.Network: NavigateToSettings?.Invoke("diagnostics"); break;
            case HealthSubsystem.UnlockerMode: NavigateToMode?.Invoke(); break;
            case HealthSubsystem.Plugin: NavigateToPlugin?.Invoke(); break;
            case HealthSubsystem.Downloads: NavigateToDownloads?.Invoke(0); break;
            case HealthSubsystem.Operations: NavigateToMode?.Invoke(); break;
            case HealthSubsystem.DataStores: NavigateToSettings?.Invoke("diagnostics"); break;
            case HealthSubsystem.Updates: NavigateToSettings?.Invoke("general"); break;
        }
    }

    [RelayCommand]
    private void OpenUpdate(HealthUpdateVm row)
    {
        switch (row.Component)
        {
            case "plugin": NavigateToPlugin?.Invoke(); break;
            case "mode": NavigateToMode?.Invoke(); break;
            default: NavigateToSettings?.Invoke("general"); break;
        }
    }

    [RelayCommand]
    private void OpenRecommendation()
    {
        switch (RecommendationActionId)
        {
            case "open-mode-recovery":
            case "open-mode": NavigateToMode?.Invoke(); break;
            case "open-steam-settings": NavigateToSettings?.Invoke("steam"); break;
            case "open-store-settings": NavigateToSettings?.Invoke("diagnostics"); break;
            case "open-downloads-action": NavigateToDownloads?.Invoke(1); break;
            case "open-downloads-failed": NavigateToDownloads?.Invoke(6); break;
            case "open-downloads-active": NavigateToDownloads?.Invoke(1); break;
            case "open-plugin": NavigateToPlugin?.Invoke(); break;
            case "open-add": NavigateToAdd?.Invoke(); break;
        }
    }

    /// <summary>Called when the page is shown. Refresh the library immediately; remote health probes
    /// continue in the background so GitHub latency never holds the page hostage.</summary>
    public async Task LoadAsync()
    {
        _ = RefreshHealthAsync(includeRemote: true, CancellationToken.None);
        await RefreshLibraryAsync();
    }

    private void ScheduleHealthRefresh()
    {
        // Some sources (connectivity timers, journal writes) raise on worker threads. The debounce
        // gate and the ObservableCollections it ultimately updates are UI-owned, so marshal first.
        if (!_ui.CheckAccess)
        {
            _ui.Post(ScheduleHealthRefresh);
            return;
        }
        var cts = _healthDebounce.Reset();
        _ = RefreshHealthDebouncedAsync(cts);
    }

    private async Task RefreshHealthDebouncedAsync(CancellationTokenSource cts)
    {
        try
        {
            await Task.Delay(200, cts.Token);
            if (!_healthDebounce.Owns(cts)) return;
            await RefreshHealthAsync(includeRemote: false, cts.Token);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            // A newer event superseded this refresh.
        }
    }

    private async Task RefreshHealthAsync(bool includeRemote, CancellationToken ct)
    {
        try
        {
            await _captureGate.WaitAsync(ct);
            try
            {
                await _ui.PostAsync(() => IsHealthLoading = includeRemote);
                var snapshot = await _health.CaptureAsync(includeRemote, ct);
                await _ui.PostAsync(() => ApplySnapshot(snapshot));
            }
            finally
            {
                _captureGate.Release();
                await _ui.PostAsync(() => IsHealthLoading = false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Superseded by a newer refresh.
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Home] health refresh failed: {ex}");
            await _ui.PostAsync(() =>
            {
                OverallText = Resources.Strings.Home_Overall_Unknown;
                OverallColor = UiPalette.Muted;
                OverallGlyph = "QuestionCircle24";
                IsHealthLoading = false;
            });
        }
    }

    private void ApplySnapshot(AppHealthSnapshot snapshot)
    {
        (OverallText, OverallColor, OverallGlyph) = snapshot.OverallSeverity switch
        {
            HealthSeverity.Error or HealthSeverity.Warning =>
                (Format(Resources.Strings.Home_Overall_Attention, snapshot.AttentionCount),
                    SeverityToken(snapshot.OverallSeverity), SeverityGlyph(snapshot.OverallSeverity)),
            HealthSeverity.Unknown =>
                (Resources.Strings.Home_Overall_Unknown, UiPalette.Muted, "QuestionCircle24"),
            _ => (Resources.Strings.Home_Overall_Healthy, UiPalette.Success, "CheckmarkCircle24"),
        };
        UpdatedLabel = Format(Resources.Strings.Home_UpdatedAt,
            snapshot.CapturedAt.LocalDateTime.ToString("HH:mm", CultureInfo.CurrentCulture));

        HealthRows = new ObservableCollection<HealthRowVm>(snapshot.Subsystems.Select(row =>
            new HealthRowVm(row.Subsystem, SubsystemName(row.Subsystem), StateText(row),
                row.Severity, SeverityLabel(row.Severity), SeverityToken(row.Severity), SeverityGlyph(row.Severity))));

        OperationRows = new ObservableCollection<HealthOperationVm>(snapshot.Operations.Select(op =>
        {
            string state = op.Interrupted ? Resources.Strings.Home_Operation_Interrupted : Resources.Strings.Home_Operation_Running;
            string? progress = op.Percent is { } p
                ? Format(Resources.Strings.Home_Operation_Progress, p)
                : null;
            return new HealthOperationVm(
                op.Title,
                OperationKindText(op),
                state,
                progress,
                Format(Resources.Strings.Home_Operation_Started,
                    op.StartedAt.LocalDateTime.ToString("g", CultureInfo.CurrentCulture)),
                op.Percent ?? 0,
                op.Percent is not null,
                op.Interrupted ? UiPalette.Danger : UiPalette.Info);
        }));

        ErrorRows = new ObservableCollection<HealthErrorVm>(snapshot.RecentErrors.Select(e =>
            new HealthErrorVm(e.Title, e.Message, ErrorSourceText(e.Source),
                e.At.LocalDateTime.ToString("g", CultureInfo.CurrentCulture))));

        UpdateRows = new ObservableCollection<HealthUpdateVm>(snapshot.Updates.Select(u =>
            new HealthUpdateVm(u.Component, UpdateComponentName(u.Component), UpdateText(u),
                u.Severity, SeverityLabel(u.Severity), SeverityToken(u.Severity))));

        var rec = snapshot.Recommendation;
        RecommendationText = FormatRecommendationText(rec);
        RecommendationColor = SeverityToken(rec.Severity);
        RecommendationActionId = rec.ActionId;
        HasRecommendationAction = !string.Equals(rec.ActionId, "none", StringComparison.Ordinal);
    }

    /// <summary>Rebuild the library count + "Recently added" strip (and warm the recent covers). Public
    /// so App can call it from LuaInstaller.Installed to refresh live after any add.</summary>
    public async Task RefreshLibraryAsync()
    {
        string? dir = _steam.StPlugInDir;
        if (dir is null || !_fs.DirectoryExists(dir))
        {
            GameCount = 0;
            Recent = [];
            return;
        }

        // Don't await the bulk name list: when its disk cache is stale this is a ~10 MB download
        // that would hold the whole page. Tiles build with whatever names are already cached and
        // each visible tile resolves its own name via appdetails (LuaTileViewModel).
        _ = _appList.EnsureLoadedAsync();

        var tiles = await Task.Run(() =>
            Directory.EnumerateFiles(dir, "*.lua")
                .Select(path => (path, name: Path.GetFileNameWithoutExtension(path)))
                .Where(f => long.TryParse(f.name, CultureInfo.InvariantCulture, out _))
                .Select(f =>
                {
                    long appid = long.Parse(f.name, CultureInfo.InvariantCulture);
                    var info = new FileInfo(f.path);
                    string? name = _appList.GetName(appid) ?? _appInfo.GetCached(appid)?.Name;
                    // Base = when added to the folder; if edited since (LastWrite later), use that. Newer is more relevant.
                    var added = info.LastWriteTime > info.CreationTime ? info.LastWriteTime : info.CreationTime;
                    return new LuaTileViewModel(appid, f.path, added, name ?? string.Format(CultureInfo.CurrentCulture, Resources.Strings.Common_AppFallback, appid), name is null);
                })
                .OrderByDescending(t => t.AddedAt)
                .ToList());

        GameCount = tiles.Count;

        var recent = tiles.Take(4).ToList();
        Recent = new ObservableCollection<LuaTileViewModel>(recent);
        foreach (var t in recent) _ = t.EnsureResolvedAsync(_appInfo, _covers); // warm covers
    }

    private static string Format(string format, params object?[] args) =>
        string.Format(CultureInfo.CurrentCulture, format, args);

    private static string? Fact(SubsystemHealth row, string key) =>
        row.Facts is not null && row.Facts.TryGetValue(key, out var value) ? value : null;

    private static string FactOrDash(SubsystemHealth row, string key) => Fact(row, key) ?? "—";

    private static int CountFact(SubsystemHealth row, string key) =>
        int.TryParse(Fact(row, key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : 0;

    private static string StateText(SubsystemHealth row) => row.Code switch
    {
        "steam.detected" => Format(Resources.Strings.Home_SteamDetected, FactOrDash(row, "path")),
        "steam.not-found" => Resources.Strings.Home_SteamNotFound,
        "network.online" => Resources.Strings.Home_State_NetworkOnline,
        "network.backend-unavailable" => Resources.Strings.Home_State_NetworkBackendUnavailable,
        "network.offline" => Resources.Strings.Home_State_NetworkOffline,
        "network.unknown" => Resources.Strings.Home_State_NetworkUnknown,
        "account.signed-in" => Fact(row, "name") is { } name
            ? Format(Resources.Strings.Home_SignedInAs, name)
            : Resources.Strings.Home_SignedIn,
        "account.guest" => Resources.Strings.Home_BrowsingAsGuest,
        "mode.up-to-date" => Format(Resources.Strings.Home_State_ModeUpToDate, FactOrDash(row, "name")),
        "mode.update-available" => Format(Resources.Strings.Home_State_ModeUpdateAvailable, FactOrDash(row, "name"), FactOrDash(row, "latest")),
        "mode.not-installed" => Format(Resources.Strings.Home_State_ModeNotInstalled, FactOrDash(row, "name")),
        "mode.incompatible" => Format(Resources.Strings.Home_State_ModeIncompatible, FactOrDash(row, "name")),
        "mode.custom" => Format(Resources.Strings.Home_State_ModeCustom, FactOrDash(row, "name")),
        "mode.unknown" => Format(Resources.Strings.Home_State_ModeUnknown, FactOrDash(row, "name")),
        "mode.none" => Resources.Strings.Home_NoModeSelected,
        "plugin.installed" => Format(Resources.Strings.Home_State_PluginInstalled, FactOrDash(row, "installed")),
        "plugin.update-available" => Format(Resources.Strings.Home_State_PluginUpdateAvailable, FactOrDash(row, "latest")),
        "plugin.not-installed" => Resources.Strings.Home_State_PluginNotInstalled,
        "plugin.partial" => Resources.Strings.Home_State_PluginPartial,
        "plugin.port-busy" => Resources.Strings.Home_State_PluginPortBusy,
        "plugin.installed-offline" => Resources.Strings.Home_State_PluginOffline,
        "plugin.unknown" => Resources.Strings.Home_State_PluginUnknown,
        "downloads.idle" => Resources.Strings.Home_State_DownloadsIdle,
        "downloads.active" => Format(Resources.Strings.Home_State_DownloadsActive, CountFact(row, "active")),
        "downloads.action-required" => Format(Resources.Strings.Home_State_DownloadsActionRequired, CountFact(row, "actionRequired")),
        "downloads.failed-recently" => Format(Resources.Strings.Home_State_DownloadsFailedRecently, CountFact(row, "failed")),
        "operations.idle" => Resources.Strings.Home_State_OperationsIdle,
        "operations.running" => Format(Resources.Strings.Home_State_OperationsRunning, CountFact(row, "active")),
        "operations.interrupted" => Format(Resources.Strings.Home_State_OperationsInterrupted, CountFact(row, "interrupted")),
        "stores.ok" => Resources.Strings.Home_State_StoresOk,
        "stores.corrupt" => Format(Resources.Strings.Home_State_StoresCorrupt, CountFact(row, "corrupt")),
        "stores.too-new" => Format(Resources.Strings.Home_State_StoresTooNew, CountFact(row, "tooNew")),
        "stores.legacy" => Format(Resources.Strings.Home_State_StoresLegacy, CountFact(row, "legacy")),
        "updates.available" => Format(Resources.Strings.Home_State_UpdatesAvailable, CountFact(row, "count")),
        "updates.none" => Resources.Strings.Home_State_UpdatesNone,
        "updates.unknown" => Resources.Strings.Home_State_UpdatesUnknown,
        _ => row.Code,
    };

    private static string SubsystemName(HealthSubsystem subsystem) => subsystem switch
    {
        HealthSubsystem.Steam => Resources.Strings.Home_Subsystem_Steam,
        HealthSubsystem.Network => Resources.Strings.Home_Subsystem_Network,
        HealthSubsystem.Account => Resources.Strings.Home_Subsystem_Account,
        HealthSubsystem.UnlockerMode => Resources.Strings.Home_Subsystem_UnlockerMode,
        HealthSubsystem.Plugin => Resources.Strings.Home_Subsystem_Plugin,
        HealthSubsystem.Downloads => Resources.Strings.Home_Subsystem_Downloads,
        HealthSubsystem.Operations => Resources.Strings.Home_Subsystem_Operations,
        HealthSubsystem.DataStores => Resources.Strings.Home_Subsystem_DataStores,
        HealthSubsystem.Updates => Resources.Strings.Home_Subsystem_Updates,
        _ => subsystem.ToString(),
    };

    private static string UpdateComponentName(string component) => component switch
    {
        "app" => Resources.Strings.Home_Update_Component_App,
        "plugin" => Resources.Strings.Home_Update_Component_Plugin,
        "mode" => Resources.Strings.Home_Update_Component_Mode,
        _ => component,
    };

    private static string UpdateText(HealthUpdate update)
    {
        string latest = update.LatestVersion ?? "—";
        string current = update.CurrentVersion ?? "—";
        return update.Code switch
        {
            "update.app-staged" => Format(Resources.Strings.Home_Update_AppStaged, latest),
            "update.app-up-to-date" => Resources.Strings.Home_Update_AppUpToDate,
            "update.app-check-failed" => Resources.Strings.Home_Update_AppCheckFailed,
            "update.app-unmanaged" => Resources.Strings.Home_Update_AppUnmanaged,
            "update.app-not-checked" => Resources.Strings.Home_Update_AppNotChecked,
            "update.plugin-available" => Format(Resources.Strings.Home_Update_PluginAvailable, latest, current),
            "update.plugin-up-to-date" => Format(Resources.Strings.Home_Update_PluginUpToDate, current),
            "update.plugin-unknown" => Resources.Strings.Home_Update_PluginUnknown,
            "update.plugin-not-installed" => Resources.Strings.Home_Update_PluginNotInstalled,
            "update.mode-available" => Format(Resources.Strings.Home_Update_ModeAvailable, latest),
            "update.mode-incompatible" => Resources.Strings.Home_Update_ModeIncompatible,
            "update.mode-up-to-date" => Resources.Strings.Home_Update_ModeUpToDate,
            "update.mode-not-installed" => Resources.Strings.Home_Update_ModeNotInstalled,
            "update.mode-unknown" => Resources.Strings.Home_Update_ModeUnknown,
            "update.mode-none" => Resources.Strings.Home_Update_ModeNone,
            "update.mode-custom" => Resources.Strings.Home_Update_ModeCustom,
            _ => update.Code,
        };
    }

    private static string FormatRecommendationText(HealthRecommendation rec)
    {
        string Count(string key) =>
            rec.Facts is not null && rec.Facts.TryGetValue(key, out var value) ? value : "0";
        string version = rec.Facts is not null && rec.Facts.TryGetValue("version", out var value) ? value : "—";
        return rec.Code switch
        {
            "recommendation.recover-operations" => Format(Resources.Strings.Home_Recommendation_RecoverOperations, Count("count")),
            "recommendation.configure-steam" => Resources.Strings.Home_Recommendation_ConfigureSteam,
            "recommendation.repair-stores" => Format(Resources.Strings.Home_Recommendation_RepairStores, Count("count")),
            "recommendation.resolve-downloads" => Format(Resources.Strings.Home_Recommendation_ResolveDownloads, Count("count")),
            "recommendation.review-downloads" => Format(Resources.Strings.Home_Recommendation_ReviewDownloads, Count("count")),
            "recommendation.restore-network" => Resources.Strings.Home_Recommendation_RestoreNetwork,
            "recommendation.repair-mode" => Resources.Strings.Home_Recommendation_RepairMode,
            "recommendation.choose-mode" => Resources.Strings.Home_Recommendation_ChooseMode,
            "recommendation.repair-plugin" => Resources.Strings.Home_Recommendation_RepairPlugin,
            "recommendation.install-plugin" => Resources.Strings.Home_Recommendation_InstallPlugin,
            "recommendation.review-plugin-port" => Resources.Strings.Home_Recommendation_ReviewPluginPort,
            "recommendation.update-plugin" => Resources.Strings.Home_Recommendation_UpdatePlugin,
            "recommendation.update-mode" => Resources.Strings.Home_Recommendation_UpdateMode,
            "recommendation.apply-app-update" => Format(Resources.Strings.Home_Recommendation_ApplyAppUpdate, version),
            "recommendation.watch-operations" => Format(Resources.Strings.Home_Recommendation_WatchOperations, Count("count")),
            "recommendation.browse-add" => Resources.Strings.Home_Recommendation_BrowseAdd,
            _ => rec.Code,
        };
    }

    private static string OperationKindText(HealthOperation operation)
    {
        if (operation.Family is HealthOperationFamily.Download)
            return Resources.Strings.Home_OpKind_Download;
        return operation.Kind switch
        {
            "install-mode" => Resources.Strings.Home_OpKind_InstallMode,
            "revert-vanilla" => Resources.Strings.Home_OpKind_RevertVanilla,
            "apply-fix" => Resources.Strings.Home_OpKind_ApplyFix,
            "revert-fix" => Resources.Strings.Home_OpKind_RevertFix,
            "repair-install" => Resources.Strings.Home_OpKind_RepairInstall,
            _ => Resources.Strings.Home_OpKind_Operation,
        };
    }

    private static string ErrorSourceText(string source) => source switch
    {
        "download" => Resources.Strings.Home_ErrorSource_Download,
        "notification" => Resources.Strings.Home_ErrorSource_Notification,
        _ => source,
    };

    private static string SeverityToken(HealthSeverity severity) => severity switch
    {
        HealthSeverity.Ok => UiPalette.Success,
        HealthSeverity.Info => UiPalette.Info,
        HealthSeverity.Warning => UiPalette.Warning,
        HealthSeverity.Error => UiPalette.Danger,
        _ => UiPalette.Muted,
    };

    private static string SeverityLabel(HealthSeverity severity) => severity switch
    {
        HealthSeverity.Ok => Resources.Strings.Home_Severity_Ok,
        HealthSeverity.Info => Resources.Strings.Home_Severity_Info,
        HealthSeverity.Warning => Resources.Strings.Home_Severity_Warning,
        HealthSeverity.Error => Resources.Strings.Home_Severity_Error,
        _ => Resources.Strings.Home_Severity_Unknown,
    };

    private static string SeverityGlyph(HealthSeverity severity) => severity switch
    {
        HealthSeverity.Ok => "CheckmarkCircle24",
        HealthSeverity.Info => "Info24",
        HealthSeverity.Warning => "Warning24",
        HealthSeverity.Error => "ErrorCircle24",
        _ => "QuestionCircle24",
    };

    public sealed record HealthRowVm(
        HealthSubsystem Subsystem,
        string Name,
        string StatusText,
        HealthSeverity Severity,
        string SeverityText,
        string Color,
        string Glyph);

    public sealed record HealthOperationVm(
        string Title,
        string Kind,
        string State,
        string? ProgressText,
        string StartedText,
        double Percent,
        bool HasPercent,
        string Color);

    public sealed record HealthErrorVm(string Title, string Message, string Source, string When);

    public sealed record HealthUpdateVm(
        string Component,
        string ComponentName,
        string StatusText,
        HealthSeverity Severity,
        string SeverityText,
        string Color);
}
