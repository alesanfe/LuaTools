using System.Globalization;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LuaTools.Presentation.Services;
using LuaTools.Domain;
using LuaTools.Domain.Health;
using LuaTools.Application.Abstractions;
using LuaTools.Domain.Downloads;
using Microsoft.Win32;

namespace LuaTools.Presentation.ViewModels;

public partial class SettingsViewModel : ObservableObject {
    // ── Provider health dashboard ─────────────────────────────────────
    public System.Collections.ObjectModel.ObservableCollection<ProviderHealth> Providers { get; } = [];
    public bool HasProviders => Providers.Count > 0;

    /// <summary>Snapshot of provider states + scores, worst-first. Called on view load — the
    /// registry is a live singleton so this is a read, not a fetch.</summary>
    public void RefreshProviderHealth()
    {
        Providers.Clear();
        if (_providers is null) { OnPropertyChanged(nameof(HasProviders)); return; }
        foreach (var h in _providers.Snapshot()) Providers.Add(h);
        OnPropertyChanged(nameof(HasProviders));
    }

    // ── Source updates (upstream release feeds) ─────────────────────
    public System.Collections.ObjectModel.ObservableCollection<Infrastructure.Network.ProviderFeedMonitor.SourceUpdate> SourceUpdates { get; } = [];
    public bool HasSourceUpdates => SourceUpdates.Count > 0;

    /// <summary>Latest upstream release per watched repo — conditional-GET Atom feeds, so a repeat
    /// view costs almost nothing. Called on view load, fire-and-forget.</summary>
    private async Task RefreshSourceUpdatesAsync()
    {
        if (_feedMonitor is null) return;
        var updates = await _feedMonitor.RefreshAsync().ConfigureAwait(false);
        SourceUpdates.Clear();
        foreach (var u in updates) SourceUpdates.Add(u);
        OnPropertyChanged(nameof(HasSourceUpdates));
    }

    [RelayCommand]
    private void OpenSourceUpdateLink(Infrastructure.Network.ProviderFeedMonitor.SourceUpdate? update)
    {
        if (update?.Link is not null) SteamService.OpenUrl(update.Link);
    }

    /// <summary>Re-fetch usage stats for the saved key. Silent no-op if no key is saved.</summary>
    [RelayCommand(CanExecute = nameof(IsNetworkAvailable))]
    private async Task RefreshHubcapStatsAsync()
    {
        string? key = _settings.HubcapApiKey;
        if (string.IsNullOrEmpty(key)) return;

        IsRefreshingHubcapStats = true;
        try
        {
            HubcapStats = await _hubcap.GetStatsAsync(key);
        }
        catch
        {
            HubcapStats = null;
        }
        finally
        {
            _hubcapStatsAttempted = true;
            IsRefreshingHubcapStats = false;
        }
    }

    /// <summary>Validate the typed key (format first, then a live stats call) and, if good, save it.</summary>
    [RelayCommand(CanExecute = nameof(IsNetworkAvailable))]
    private async Task ValidateAndSaveHubcapKeyAsync()
    {
        string key = HubcapKeyInput.Trim();

        if (!HubcapService.IsValidKeyFormat(key))
        {
            ShowHubcapStatus(Resources.Strings.Settings_HubcapKeyBad, isError: true);
            return;
        }

        IsValidatingHubcapKey = true;
        try
        {
            var stats = await _hubcap.GetStatsAsync(key);
            if (stats is null)
            {
                // Could be a bad/expired key (401), or a network problem. Both surface as null.
                ShowHubcapStatus(Resources.Strings.Settings_HubcapKeyError, isError: true);
                return;
            }

            _settings.HubcapApiKey = key;
            HubcapIsKeyConfigured = true;
            HubcapKeyInput = "";
            HubcapKeyStatus = null;
            HubcapStats = stats;
        }
        finally
        {
            IsValidatingHubcapKey = false;
        }
    }

    /// <summary>Forget the saved key and reset the status line.</summary>
    [RelayCommand]
    private void ClearHubcapKey()
    {
        _settings.HubcapApiKey = null;
        HubcapIsKeyConfigured = false;
        HubcapKeyInput = "";
        HubcapKeyStatus = null;
        HubcapStats = null;
    }

    private void ShowHubcapStatus(string text, bool isError)
    {
        HubcapKeyStatus = text;
        HubcapKeyStatusColor = isError ? UiPalette.Danger : UiPalette.SuccessSolid;
    }

    /// <summary>SET-003: paste from the clipboard without revealing the key (the input stays masked).</summary>
    [RelayCommand]
    private void PasteHubcapKey()
    {
        try
        {
            if (Services.Platform.ClipboardHelper.TryGetText(out var _clip))
                HubcapKeyInput = _clip.Trim();
        }
        catch { /* clipboard can be transiently unavailable */ }
    }

    // ── Diagnostic package (OBS-002) ─────────────────────────────────
    [ObservableProperty] private bool _isExportingDiagnostics;
    [ObservableProperty] private string? _diagnosticsStatus;
    /// <summary>Last successfully exported zip — enables the "show in folder" affordance.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasExportedZip))]
    private string? _exportedZipPath;
    public bool HasExportedZip => ExportedZipPath is not null;

    // ── In-app diagnostic summary — the same CollectAsync the zip uses, readable on screen ──
    [ObservableProperty] private string? _diagnosticsSummary;
    [ObservableProperty] private bool _isCollectingSummary;

    /// <summary>Toggle the on-screen diagnostic panel: environment, service health, queue,
    /// caches, top metrics and preflight findings — without exporting a zip.</summary>
    [RelayCommand]
    private async Task ToggleDiagnosticsSummaryAsync()
    {
        if (DiagnosticsSummary is not null) { DiagnosticsSummary = null; return; }
        IsCollectingSummary = true;
        try
        {
            var r = await _diagnostics.CollectAsync();
            var sb = new System.Text.StringBuilder();
            sb.AppendLine($"{r.Environment.OsVersion} · {r.Environment.Architecture} · .NET {r.Environment.ClrVersion}");
            sb.AppendLine($"LuaTools {r.Versions.GuiVersion} · DLL {r.Versions.DllVersion}");
            foreach (var (name, status) in r.Services)
                sb.AppendLine($"{name}: {status}");
            var q = r.Queue;
            sb.AppendLine(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"queue: {q.Total} total · {q.Running} running · {q.Paused} paused · {q.Failed} failed"));
            sb.AppendLine(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"LuaVault {r.Caches.LuaVaultFiles} files · DepotCache {r.Caches.DepotCacheFiles} files"));
            if (r.Metrics is { } m)
                foreach (var (key, count) in m.Counters.OrderByDescending(kv => kv.Value).Take(10))
                    sb.AppendLine(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{key}: {count}"));
            if (r.Circuits is { } circuits)
                foreach (var (host, state) in circuits)
                    sb.AppendLine($"circuit {host}: {state}");
            if (r.Compat is { } compat)
                foreach (var finding in compat)
                    sb.AppendLine(finding);
            DiagnosticsSummary = sb.ToString();
        }
        finally { IsCollectingSummary = false; }
    }

    /// <summary>Open Explorer with the exported diagnostics zip selected.</summary>
    [RelayCommand]
    private void RevealDiagnosticsExport()
    {
        if (ExportedZipPath is not null) SteamService.RevealInExplorer(ExportedZipPath);
    }

    /// <summary>Builds the package after showing the user exactly what it contains.</summary>
    [RelayCommand]
    private async Task ExportDiagnosticsAsync()
    {
        string contents = string.Join('\n', DiagnosticsService.DescribeContents());
        if (!await _dialogs.ConfirmAsync(
                Resources.Strings.Settings_Diag_Title,
                string.Format(Resources.Strings.Settings_Diag_Preview, contents),
                Resources.Strings.Dialog_OK, Resources.Strings.Dialog_Cancel))
            return;

        var savePath = _dialogs.PickSaveFile(Resources.Strings.Settings_Diag_Title,
            "ZIP (*.zip)|*.zip", $"luatools-diagnostics-{_clock.Now:yyyyMMdd-HHmmss}.zip");
        if (savePath is null) return;

        IsExportingDiagnostics = true;
        DiagnosticsStatus = null;
        try
        {
            await _diagnostics.ExportAsync(savePath);
            DiagnosticsStatus = string.Format(Resources.Strings.Settings_Diag_Done, savePath);
            ExportedZipPath = savePath;
        }
        catch (Exception ex)
        {
            DiagnosticsStatus = string.Format(Resources.Strings.Settings_Diag_Failed, ex.Message);
        }
        finally
        {
            IsExportingDiagnostics = false;
        }
    }

    // ── LuaVault storage (CACHE-002) ────────────────────────────────
    [ObservableProperty] private string? _vaultStatsText;
    [ObservableProperty] private bool _isCleaningVault;
    [ObservableProperty] private string? _vaultCleanupStatus;

    /// <summary>Refresh the "used / recoverable" line. Called by the View when the section loads.</summary>
    public async Task RefreshVaultStatsAsync()
    {
        var stats = await Task.Run(() => _vault.CollectStats());
        VaultStatsText = string.Format(CultureInfo.CurrentCulture, Resources.Strings.Settings_Vault_Stats,
            FormatBytes(stats.TotalBytes), FormatBytes(stats.RecoverableBytes));
    }

    /// <summary>Run the groom now (orphans, corrupt quarantine, LRU) under the configured cap.</summary>
    [RelayCommand]
    private async Task CleanupVaultAsync()
    {
        IsCleaningVault = true;
        VaultCleanupStatus = null;
        try
        {
            var (result, stats) = await Task.Run(() =>
                (_vault.Groom(_settings.LuaVaultMaxBytes), _vault.CollectStats()));
            VaultCleanupStatus = string.Format(CultureInfo.CurrentCulture, Resources.Strings.Settings_Vault_Cleaned,
                FormatBytes(result.BytesFreed));
            VaultStatsText = string.Format(CultureInfo.CurrentCulture, Resources.Strings.Settings_Vault_Stats,
                FormatBytes(stats.TotalBytes), FormatBytes(stats.RecoverableBytes));
        }
        catch (Exception ex)
        {
            VaultCleanupStatus = ex.Message;
        }
        finally
        {
            IsCleaningVault = false;
        }
    }

    private static string FormatBytes(long b) => b switch
    {
        >= 1L << 30 => $"{b / (double)(1L << 30):0.0} GB",
        >= 1L << 20 => $"{b / (double)(1L << 20):0.0} MB",
        >= 1L << 10 => $"{b / (double)(1L << 10):0.0} KB",
        _ => $"{b} B",
    };

    // ── Per-cache management (CACHE-001) ────────────────────────────
    public sealed partial class CacheRow : ObservableObject
    {
        public required ICacheAdmin Cache { get; init; }
        [ObservableProperty] private string _statsText = "";
        [ObservableProperty] private string? _clearedNote;
    }

    public ObservableCollection<CacheRow> CacheRows { get; } = [];

    private async Task RefreshCacheRowsAsync()
    {
        if (CacheRows.Count == 0)
            foreach (var c in _cacheRegistry.Caches)
                CacheRows.Add(new CacheRow { Cache = c });
        foreach (var row in CacheRows)
        {
            var cache = row.Cache;
            var stats = await Task.Run(() => cache.GetStats());
            row.StatsText = string.Format(CultureInfo.CurrentCulture, Resources.Strings.Settings_Cache_Row,
                stats.Entries, FormatBytes(stats.Bytes));
            row.ClearedNote = null;
        }
    }

    [RelayCommand]
    private async Task ClearCacheAsync(CacheRow row)
    {
        if (!row.Cache.CanClear) return;
        await Task.Run(() => row.Cache.Clear());
        row.ClearedNote = Resources.Strings.Settings_Cache_Cleared;
        var stats = await Task.Run(() => row.Cache.GetStats());
        row.StatsText = string.Format(CultureInfo.CurrentCulture, Resources.Strings.Settings_Cache_Row,
            stats.Entries, FormatBytes(stats.Bytes));
    }

    // ── Data stores health (LT-DATA-002/003) — same audit the `stores` CLI verb runs ──
    [ObservableProperty] private string? _storesSummary;
    [ObservableProperty] private string? _storesStatus;
    [ObservableProperty] private bool _isCheckingStores;
    [ObservableProperty] private bool _hasCorruptStores;
    private IReadOnlyList<StoreHealthReport>? _lastStoreReports;

    /// <summary>Audit every versioned JSON store and show the per-file verdicts.</summary>
    [RelayCommand]
    private async Task CheckStoresAsync()
    {
        if (_storeHealth is null) return;
        IsCheckingStores = true;
        StoresStatus = null;
        try
        {
            var reports = await Task.Run(() => _storeHealth.AuditAll());
            _lastStoreReports = reports;
            var sb = new System.Text.StringBuilder();
            int corrupt = 0;
            foreach (var r in reports)
            {
                sb.Append(r.ProbeName).Append(": ").Append(r.Status);
                if (r.Detail is not null) sb.Append(" — ").Append(r.Detail);
                sb.AppendLine();
                if (r.Status == StoreHealthStatus.Corrupt) corrupt++;
            }
            StoresSummary = sb.ToString().TrimEnd();
            HasCorruptStores = corrupt > 0;
            StoresStatus = corrupt > 0
                ? string.Format(CultureInfo.CurrentCulture, Resources.Strings.Settings_Stores_CorruptFound, corrupt)
                : Resources.Strings.Settings_Stores_AllOk;
        }
        finally { IsCheckingStores = false; }
    }

    /// <summary>Quarantine the Corrupt files the last audit found, then re-audit.</summary>
    [RelayCommand]
    private async Task RepairStoresAsync()
    {
        if (_storeHealth is null || _lastStoreReports is null) return;
        if (Infrastructure.Platform.ReadOnlySession.Enabled)
        {
            StoresStatus = Resources.Strings.Settings_Stores_ReadOnly;
            return;
        }
        int corrupt = _lastStoreReports.Count(r => r.Reparable);
        if (corrupt == 0) return;
        if (!await _dialogs.ConfirmAsync(
                Resources.Strings.Settings_Stores_RepairConfirm_Title,
                string.Format(CultureInfo.CurrentCulture, Resources.Strings.Settings_Stores_RepairConfirm_Body, corrupt),
                Resources.Strings.Dialog_Yes, Resources.Strings.Dialog_No,
                isDestructive: true))
            return;

        var moved = await Task.Run(() => _storeHealth.Repair(_lastStoreReports));
        await CheckStoresAsync(); // refresh the verdicts first — it owns StoresStatus
        StoresStatus = moved.Count > 0
            ? string.Format(CultureInfo.CurrentCulture, Resources.Strings.Settings_Stores_Repaired, moved.Count)
            : Resources.Strings.Settings_Stores_NothingToRepair;
    }
}
