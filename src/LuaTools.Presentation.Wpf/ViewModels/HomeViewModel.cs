using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LuaTools.Presentation.Services;
using LuaTools.Domain;
using LuaTools.Application.Abstractions;
using LuaTools.Domain.Downloads;

using System.Globalization;
namespace LuaTools.Presentation.ViewModels;

/// <summary>
/// Home dashboard: library stats, a "recently added" cover strip, and Steam/account status.
/// Reuses the same stplug-in scan + name/cover caches as the Manage page.
/// </summary>
public partial class HomeViewModel : ObservableObject
{
    /// <summary>Set by App: navigate to Manage and open this appid's detail (Home "recently added" click).</summary>
    public Action<long>? NavigateToGame { get; set; }

    // Section-navigation hooks wired by App (each → MainWindow.NavigateToXxx). Fire the matching command
    // from the clickable dashboard cells.
    public Action? NavigateToPlugin { get; set; }
    public Action? NavigateToManage { get; set; }
    /// <summary>Set by App: navigate to Settings, optionally scrolled to a named section
    /// ("steam", "account", …) via SettingsViewModel.PendingSection.</summary>
    public Action<string?>? NavigateToSettings { get; set; }
    public Action? NavigateToMode { get; set; }
    /// <summary>Set by App: navigate to Downloads applying a queue filter first (DownloadsViewModel
    /// .StatusFilterIndex). The alert row passes the index matching what it currently reports.</summary>
    public Action<int>? NavigateToDownloads { get; set; }

    private readonly SteamService _steam;
    private readonly AuthService _auth;
    private readonly SteamAppListCache _appList;
    private readonly SteamAppInfoCache _appInfo;
    private readonly CoverCache _covers;
    private readonly UnlockerService _unlocker;
    private readonly PluginInstallerService _plugin;
    private readonly ToastService _toast;

    /// <summary>Drag-and-drop installer shown on the page; refreshes the library after a drop.</summary>
    public DropInstallViewModel Drop { get; }

    // ── Library stats ───────────────────────────────────────────────
    [ObservableProperty] private int _gameCount;
    /// <summary>HOME-003: "Updated 14:32" under the stat tiles — refreshed with the library scan.</summary>
    [ObservableProperty] private string? _updatedLabel;

    // ── Store-page plugin status (at-a-glance on the dashboard) ─────
    [ObservableProperty] private string _pluginStatusText = Resources.Strings.Plugin_Checking;
    [ObservableProperty] private string _pluginStatusColor = UiPalette.Muted;
    /// <summary>Not installed → show the tile's inline Install button.</summary>
    [ObservableProperty] private bool _showPluginInstall;
    /// <summary>Install in progress → disable the button (via <see cref="NotInstallingPlugin"/>).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NotInstallingPlugin))]
    [NotifyPropertyChangedFor(nameof(CanInstallPluginNow))]
    private bool _isInstallingPlugin;
    public bool NotInstallingPlugin => !IsInstallingPlugin;

    /// <summary>RES-004: the explicit IsEnabled binding shadows the command's CanExecute,
    /// so the button binds this combined predicate instead.</summary>
    public bool CanInstallPluginNow => NotInstallingPlugin && IsNetworkAvailable;

    // ── Recently added strip ────────────────────────────────────────
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRecent))]
    private ObservableCollection<LuaTileViewModel> _recent = [];

    public bool HasRecent => Recent.Count > 0;

    // ── Steam + account status ──────────────────────────────────────
    [ObservableProperty] private bool _steamFound;
    [ObservableProperty] private string _steamStatus = Resources.Strings.Home_CheckingSteam;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGuest))]
    private bool _isSignedIn;

    public bool IsGuest => !IsSignedIn;
    [ObservableProperty] private string _accountStatus = Resources.Strings.Home_BrowsingAsGuest;

    // ── Active unlocker mode ────────────────────────────────────────
    [ObservableProperty] private string _modeStatus = Resources.Strings.Home_NoModeSelected;
    [ObservableProperty] private string _modeGlyph = "Warning24";
    [ObservableProperty] private string _modeColor = UiPalette.Warning;

    // ── HOME-001/005: downloads alert row — failed count (red) else active count (blue);
    // hidden when there's nothing worth acting on. Clicking opens Downloads. ──────────
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDownloadAlert))]
    private string? _downloadAlertText;
    [ObservableProperty] private string _downloadAlertGlyph = "ArrowDownload24";
    [ObservableProperty] private string _downloadAlertColor = UiPalette.Info;
    public bool HasDownloadAlert => DownloadAlertText is not null;

    private readonly LuaTools.Infrastructure.Downloads.DownloadQueue _queue;
    private readonly LuaTools.Application.Abstractions.IFileSystem _fs;
    private readonly LuaTools.Application.Abstractions.IDialogService _dialogs;
    private readonly ConnectivityGate _net;

    public HomeViewModel(SteamService steam, AuthService auth,
        SteamAppListCache appList, SteamAppInfoCache appInfo, CoverCache covers, DropInstallViewModel drop,
        UnlockerService unlocker, PluginInstallerService plugin, ToastService toast,
        LuaTools.Infrastructure.Downloads.DownloadQueue queue,
        LuaTools.Application.Abstractions.IFileSystem? fs = null,
        LuaTools.Application.Abstractions.IUiMarshaller? ui = null,
        Infrastructure.Network.ConnectivityService? connectivity = null,
        LuaTools.Application.Abstractions.IDialogService? dialogs = null)
    {
        _dialogs = dialogs ?? LuaTools.Application.Abstractions.NullDialogService.Instance;
        // RES-004: the Home plugin tile downloads from GitHub, so it follows connectivity.
        _net = new ConnectivityGate(connectivity, ui ?? new Services.Platform.WpfUiMarshaller(), () =>
        {
            InstallPluginCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(PluginOfflineHint));
            OnPropertyChanged(nameof(CanInstallPluginNow));
        });
        _fs = fs ?? LuaTools.Infrastructure.FileSystem.PhysicalFileSystem.Instance;
        _steam = steam;
        _auth = auth;
        _appList = appList;
        _appInfo = appInfo;
        _covers = covers;
        _unlocker = unlocker;
        _plugin = plugin;
        _toast = toast;
        _queue = queue;
        Drop = drop;
        _queue.Items.CollectionChanged += (_, _) => RefreshDownloadAlert();
        _queue.History.CollectionChanged += (_, _) => RefreshDownloadAlert();
        _auth.AuthStateChanged += (_, _) => RefreshAccount();
        // Library refresh on any install (drag-drop, plugin, Add page, Fixes) is driven by
        // LuaInstaller.Installed, wired in App → RefreshLibraryAsync.
    }

    /// <summary>Open a recently-added game in the Manage detail view.</summary>
    [RelayCommand]
    private void OpenGame(LuaTileViewModel tile) => NavigateToGame?.Invoke(tile.AppId);

    // Clickable dashboard cells → section navigation.
    [RelayCommand] private void OpenPlugin() => NavigateToPlugin?.Invoke();
    [RelayCommand] private void OpenManage() => NavigateToManage?.Invoke();
    [RelayCommand] private void OpenSettings() => NavigateToSettings?.Invoke("account");
    /// <summary>Steam-status row → the Steam install section (HOME-001), not the generic top.</summary>
    [RelayCommand] private void OpenSteamSettings() => NavigateToSettings?.Invoke("steam");
    [RelayCommand] private void OpenMode() => NavigateToMode?.Invoke();
    /// <summary>HOME-001: the alert row lands on Downloads already filtered — failed (6) when that's
    /// what the row reports, active downloads (1) otherwise.</summary>
    [RelayCommand]
    private void OpenDownloads() => NavigateToDownloads?.Invoke(
        _queue.History.Any(h => h.Failed) ? 6 : 1);

    /// <summary>RES-004: the plugin tile downloads from GitHub.</summary>
    public bool IsNetworkAvailable => _net.NetworkAvailable;

    /// <summary>RES-004: hint on the plugin tile while offline.</summary>
    public string? PluginOfflineHint => IsNetworkAvailable ? null : Resources.Strings.Plugin_OfflineHint;

    /// <summary>Inline install of the store-page plugin from the Home tile (mirrors PluginViewModel.Install):
    /// confirm the Steam restart, install, toast the outcome, then refresh the tile.</summary>
    [RelayCommand(CanExecute = nameof(IsNetworkAvailable))]
    private async Task InstallPluginAsync()
    {
        if (IsInstallingPlugin) return;
        if (!await _dialogs.ConfirmAsync(
                Resources.Strings.Plugin_Confirm_RestartCaption,
                Resources.Strings.Plugin_Confirm_RestartBody,
                Resources.Strings.Dialog_Yes, Resources.Strings.Dialog_No,
                isDestructive: true))
            return;

        IsInstallingPlugin = true;
        PluginStatusText = Resources.Strings.Plugin_Checking;
        PluginStatusColor = UiPalette.Muted;
        try
        {
            var (ok, error) = await _plugin.InstallAsync(progress: null);
            _toast.Show(Resources.Strings.Plugin_Toast_Title, ok
                ? Resources.Strings.Plugin_Toast_Installed
                : string.Format(Resources.Strings.Plugin_Toast_InstallFailed, error), error: !ok);
        }
        finally
        {
            IsInstallingPlugin = false;
            await RefreshPluginStatusAsync();
        }
    }

    /// <summary>Called when the page is shown. Refresh everything.</summary>
    public async Task LoadAsync()
    {
        RefreshSteam();
        RefreshAccount();
        RefreshMode();
        RefreshDownloadAlert();
        _ = RefreshPluginStatusAsync(); // fire-and-forget: may hit GitHub, must not delay the page
        await RefreshLibraryAsync();
    }

    /// <summary>HOME-001/005: surface failed downloads first (actionable), else in-flight count.
    /// Row collapses when neither applies — the dashboard only shows problems worth a click.</summary>
    private void RefreshDownloadAlert()
    {
        int failed = _queue.History.Count(h => h.Failed);
        int active = _queue.Items.Count(i => i.IsActive);
        if (failed > 0)
        {
            (DownloadAlertText, DownloadAlertGlyph, DownloadAlertColor) =
                (string.Format(CultureInfo.CurrentCulture, Resources.Strings.Home_DownloadsFailed, failed), "DismissCircle24", UiPalette.Danger);
        }
        else if (active > 0)
        {
            (DownloadAlertText, DownloadAlertGlyph, DownloadAlertColor) =
                (string.Format(CultureInfo.CurrentCulture, Resources.Strings.Home_DownloadsActive, active), "ArrowDownload24", UiPalette.Info);
        }
        else
        {
            DownloadAlertText = null;
        }
    }

    /// <summary>Populate the "Plugin Status" dashboard tile from the same source the Plugin page uses.</summary>
    private async Task RefreshPluginStatusAsync()
    {
        try
        {
            var st = await _plugin.GetStatusAsync(force: false);
            bool installed = st.FrontendInstalled && st.DllInstalled;
            ShowPluginInstall = !installed;
            if (!installed)
            {
                PluginStatusText = Resources.Strings.Plugin_Status_NotInstalled;
                PluginStatusColor = UiPalette.Muted;
            }
            else if (st.UpdateAvailable)
            {
                PluginStatusText = Resources.Strings.Plugin_Badge_UpdateAvailable;
                PluginStatusColor = UiPalette.Warning;
            }
            else
            {
                PluginStatusText = st.InstalledTag is { } tag
                    ? $"{Resources.Strings.Plugin_Status_Installed} · {tag}"
                    : Resources.Strings.Plugin_Status_Installed;
                PluginStatusColor = UiPalette.Success;
            }
        }
        catch { /* leave the prior value (e.g. "Checking…") on any failure */ }
    }


    // HOME: an unset mode is an incomplete setup, not a neutral state — warn (amber +
    // warning glyph) so the row reads as actionable, same as the other alert rows.
    private void RefreshMode()
    {
        bool hasMode = _unlocker.SelectedModeDisplayName is not null;
        ModeStatus = hasMode
            ? string.Format(Resources.Strings.Home_ModeIs, _unlocker.SelectedModeDisplayName)
            : Resources.Strings.Home_NoModeSelected;
        (ModeGlyph, ModeColor) = hasMode ? ("Options24", UiPalette.Accent) : ("Warning24", UiPalette.Warning);
    }

    private void RefreshSteam()
    {
        SteamFound = _steam.IsValid;
        SteamStatus = SteamFound
            ? string.Format(Resources.Strings.Home_SteamDetected, _steam.EffectivePath)
            : Resources.Strings.Home_SteamNotFound;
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
            UpdatedLabel = string.Format(CultureInfo.CurrentCulture, Resources.Strings.Home_UpdatedAt, DateTime.Now.ToString("HH:mm", CultureInfo.CurrentCulture));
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
        UpdatedLabel = string.Format(CultureInfo.CurrentCulture, Resources.Strings.Home_UpdatedAt, DateTime.Now.ToString("HH:mm", CultureInfo.CurrentCulture));
    }

    private void RefreshAccount()
    {
        IsSignedIn = _auth.IsSignedIn;
        if (!IsSignedIn)
            AccountStatus = Resources.Strings.Home_BrowsingAsGuest;
        else
            AccountStatus = _auth.DisplayName is { } n
                ? string.Format(Resources.Strings.Home_SignedInAs, n)
                : Resources.Strings.Home_SignedIn;
    }
}
