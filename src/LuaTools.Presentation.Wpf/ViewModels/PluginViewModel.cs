using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LuaTools.Presentation.Services;
using LuaTools.Domain;
using LuaTools.Application.Abstractions;
using LuaTools.Domain.Downloads;

namespace LuaTools.Presentation.ViewModels;

/// <summary>
/// "Plugin" page: the store-page plugin MANAGER. The app no longer bundles the frontend. It installs,
/// updates, and removes the LuaTools plugin (the "Add via LuaTools" button on Steam store pages) by
/// downloading it from GitHub releases via <see cref="PluginInstallerService"/>. One install path
/// (LuaLoader); if the Millennium mod is present it just coexists (and install disables Millennium's own
/// redundant luatools plugin).
/// </summary>
public partial class PluginViewModel : ObservableObject
{
    private readonly PluginInstallerService _installer;
    private readonly ToastService _toast;
    private readonly LuaTools.Application.Abstractions.IFileSystem _fs;
    private readonly LuaTools.Application.Abstractions.IDialogService _dialogs;
    private readonly ConnectivityGate _net;
    private readonly Infrastructure.Downloads.DownloadQueue? _queue;

    public PluginViewModel(PluginInstallerService installer, ToastService toast,
        LuaTools.Application.Abstractions.IFileSystem? fs = null,
        LuaTools.Application.Abstractions.IUiMarshaller? ui = null,
        Infrastructure.Network.ConnectivityService? connectivity = null,
        Infrastructure.Downloads.DownloadQueue? queue = null,
        LuaTools.Application.Abstractions.IDialogService? dialogs = null)
    {
        _installer = installer;
        _toast = toast;
        _fs = fs ?? LuaTools.Infrastructure.FileSystem.PhysicalFileSystem.Instance;
        _dialogs = dialogs ?? LuaTools.Application.Abstractions.NullDialogService.Instance;
        _queue = queue;
        // RES-004: install/update-check hit GitHub — gate them; uninstall is local-only, never gated.
        _net = new ConnectivityGate(connectivity, ui ?? new Services.Platform.WpfUiMarshaller(), () =>
        {
            InstallCommand.NotifyCanExecuteChanged();
            CheckForUpdatesCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(NetworkOfflineHint));
        });
        // PLG-001: the page's "recent activity" is the Source=="plugin" slice of the shared
        // history feed — singleton VM over a singleton queue, no unsubscribe needed.
        if (_queue is not null)
        {
            _queue.History.CollectionChanged += (_, _) => RebuildActivity();
            RebuildActivity();
        }
    }

    /// <summary>RES-004: plugin install + update check come from GitHub releases.</summary>
    public bool IsNetworkAvailable => _net.NetworkAvailable;

    /// <summary>RES-004: hint near the install/update buttons while offline.</summary>
    public string? NetworkOfflineHint => IsNetworkAvailable ? null : Resources.Strings.Plugin_OfflineHint;

    /// <summary>PLG-001: last 5 plugin lifecycle events from the shared history feed.</summary>
    public System.Collections.ObjectModel.ObservableCollection<Infrastructure.Downloads.DownloadHistoryEntry> RecentActivity { get; } = new();

    public bool HasActivity => RecentActivity.Count > 0;

    private void RebuildActivity()
    {
        RecentActivity.Clear();
        if (_queue is null) { OnPropertyChanged(nameof(HasActivity)); return; }
        foreach (var e in _queue.History)
        {
            if (!string.Equals(e.Source, "plugin", StringComparison.Ordinal)) continue;
            RecentActivity.Add(e);
            if (RecentActivity.Count >= 5) break;
        }
        OnPropertyChanged(nameof(HasActivity));
    }

    [ObservableProperty] private string _installedVersion = "—";
    [ObservableProperty] private string _latestVersion = "—";
    [ObservableProperty] private string _frontendStatus = Resources.Strings.Plugin_Checking;
    [ObservableProperty] private string _dllStatus = Resources.Strings.Plugin_Checking;

    // Per-component status flags: drive the colored status icons in the view (green check / amber
    // warning / grey dismiss). The *Status strings above stay the row label text.
    [ObservableProperty] private bool _frontendInstalled;
    [ObservableProperty] private bool _dllOk;
    [ObservableProperty] private bool _dllOutOfDate;
    [ObservableProperty] private bool _dllNotInstalled = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InstallButtonText))]
    [NotifyPropertyChangedFor(nameof(InstallIsPrimary))]
    [NotifyPropertyChangedFor(nameof(ShowUpToDate))]
    [NotifyPropertyChangedFor(nameof(CanUninstall))]
    [NotifyPropertyChangedFor(nameof(FeatureChipText))]
    [NotifyPropertyChangedFor(nameof(FeatureChipColor))]
    [NotifyPropertyChangedFor(nameof(UpdateChipText))]
    [NotifyPropertyChangedFor(nameof(UpdateChipColor))]
    private bool _isInstalled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InstallButtonText))]
    [NotifyPropertyChangedFor(nameof(InstallIsPrimary))]
    [NotifyPropertyChangedFor(nameof(ShowUpToDate))]
    [NotifyPropertyChangedFor(nameof(FeatureChipText))]
    [NotifyPropertyChangedFor(nameof(FeatureChipColor))]
    [NotifyPropertyChangedFor(nameof(UpdateChipText))]
    [NotifyPropertyChangedFor(nameof(UpdateChipColor))]
    private bool _updateAvailable;

    /// <summary>True when the install button should be the loud green primary CTA. Only when there's an
    /// actionable state (fresh install or an update). A healthy up-to-date "Reinstall" stays secondary.</summary>
    public bool InstallIsPrimary => !IsInstalled || UpdateAvailable;

    /// <summary>Green "Up to date" pill on the version line. Only when installed and nothing to update.</summary>
    public bool ShowUpToDate => IsInstalled && !UpdateAvailable;

    /// <summary>True when the Millennium mod is detected. Shown as a "coexisting" info line, not a card.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MillenniumChipText))]
    [NotifyPropertyChangedFor(nameof(MillenniumChipColor))]
    private bool _millenniumCoexisting;

    // ── PLG-002: feature cards carry a live status chip, not just prose ──────
    /// <summary>Chip on the "store button" feature row: green Active when installed,
    /// amber "requires install" when the feature can't work yet.</summary>
    public string FeatureChipText => IsInstalled
        ? Resources.Strings.Plugin_Chip_Active : Resources.Strings.Plugin_Chip_NeedsInstall;
    public string FeatureChipColor => IsInstalled ? UiPalette.SuccessLight : UiPalette.Warning;

    /// <summary>Chip on the auto-update feature row: requires install → update available → up to date.</summary>
    public string UpdateChipText
    {
        get
        {
            if (!IsInstalled) return Resources.Strings.Plugin_Chip_NeedsInstall;
            return UpdateAvailable ? Resources.Strings.Plugin_Chip_Update : Resources.Strings.Plugin_Chip_UpToDate;
        }
    }
    public string UpdateChipColor => !IsInstalled || UpdateAvailable ? UiPalette.Warning : UiPalette.SuccessLight;

    /// <summary>Chip on the Millennium feature row: detected → blue, not detected → muted.</summary>
    public string MillenniumChipText => MillenniumCoexisting
        ? Resources.Strings.Plugin_Chip_Detected : Resources.Strings.Plugin_Chip_NotDetected;
    public string MillenniumChipColor => MillenniumCoexisting ? UiPalette.InfoLight : UiPalette.Muted;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NotBusy))]
    [NotifyPropertyChangedFor(nameof(CanUninstall))]
    private bool _isBusy;
    public bool NotBusy => !IsBusy;
    public bool CanUninstall => IsInstalled && !IsBusy;

    [ObservableProperty] private double _progress;
    [ObservableProperty] private bool _isProgressIndeterminate;

    /// <summary>Non-null shows a small info/error line under the buttons (e.g. offline).</summary>
    [ObservableProperty] private string? _statusLine;

    /// <summary>PLG-003: toggles the "technical details" block (install paths, open-folder).</summary>
    [ObservableProperty] private bool _showDetails;
    [ObservableProperty] private string _frontendPath = "";
    [ObservableProperty] private string? _loaderPath;

    public string InstallButtonText
    {
        get
        {
            if (!IsInstalled) return Resources.Strings.Plugin_Btn_Install;
            return UpdateAvailable ? Resources.Strings.Plugin_Btn_Update : Resources.Strings.Plugin_Btn_Reinstall;
        }
    }

    public async Task LoadAsync() => await RefreshAsync(force: false);

    private async Task RefreshAsync(bool force)
    {
        var st = await _installer.GetStatusAsync(force);
        IsInstalled = st.FrontendInstalled && st.DllInstalled;
        InstalledVersion = st.InstalledTag ?? (IsInstalled ? Resources.Strings.Plugin_Version_Unknown : "—");
        LatestVersion = st.Offline ? Resources.Strings.Plugin_Version_Offline : (st.LatestTag ?? "—");
        FrontendInstalled = st.FrontendInstalled;
        FrontendStatus = st.FrontendInstalled ? Resources.Strings.Plugin_Status_Installed : Resources.Strings.Plugin_Status_NotInstalled;
        DllOk = st.DllInstalled && st.DllMatches;
        DllOutOfDate = st.DllInstalled && !st.DllMatches;
        DllNotInstalled = !st.DllInstalled;
        if (!st.DllInstalled)
            DllStatus = Resources.Strings.Plugin_Status_NotInstalled;
        else
            DllStatus = st.DllMatches ? Resources.Strings.Plugin_Status_UpToDate : Resources.Strings.Plugin_Status_OutOfDate;
        UpdateAvailable = st.UpdateAvailable;
        MillenniumCoexisting = st.MillenniumPresent;
        var paths = _installer.InstallPaths;
        FrontendPath = paths.Frontend;
        LoaderPath = paths.Loader;
        // Offline takes priority (it's the more actionable/common case); the port warning is secondary and
        // only worth surfacing once we actually know install state, not on every offline check.
        if (st.Offline)
            StatusLine = Resources.Strings.Plugin_Status_OfflineCheck;
        else
            StatusLine = st.Port8080Busy ? Resources.Strings.Plugin_Status_Port8080Busy : null;
    }

    private Task<bool> ConfirmSteamRestartAsync() => _dialogs.ConfirmAsync(
        Resources.Strings.Plugin_Confirm_RestartCaption,
        Resources.Strings.Plugin_Confirm_RestartBody,
        Resources.Strings.Dialog_Yes, Resources.Strings.Dialog_No,
        isDestructive: true);

    private IProgress<double?> MakeProgress() => new Progress<double?>(p =>
    {
        if (p is null) { IsProgressIndeterminate = true; }
        else { IsProgressIndeterminate = false; Progress = p.Value * 100; }
    });

    [RelayCommand(CanExecute = nameof(IsNetworkAvailable))]
    private async Task InstallAsync()
    {
        if (IsBusy) return;
        if (!await ConfirmSteamRestartAsync()) return;

        IsBusy = true;
        IsProgressIndeterminate = true;
        Progress = 0;
        try
        {
            var (ok, error) = await _installer.InstallAsync(MakeProgress());
            _queue?.RecordPluginAction(Resources.Strings.Plugin_Activity_Install, LatestVersion, ok, error);
            if (ok)
                _toast.Show(Resources.Strings.Plugin_Toast_Title, Resources.Strings.Plugin_Toast_Installed);
            else
                _toast.ShowError(Resources.Strings.Plugin_Toast_Title,
                    string.Format(Resources.Strings.Plugin_Toast_InstallFailed, error), error);
        }
        finally
        {
            IsBusy = false;
            await RefreshAsync(force: true);
        }
    }

    [RelayCommand]
    private async Task UninstallAsync()
    {
        if (IsBusy || !IsInstalled) return;
        // PLG-004: uninstall gets its own confirmation before the shared Steam-restart prompt.
        if (!await _dialogs.ConfirmAsync(
                Resources.Strings.Plugin_Confirm_UninstallCaption,
                Resources.Strings.Plugin_Confirm_UninstallBody,
                Resources.Strings.Dialog_Yes, Resources.Strings.Dialog_No,
                isDestructive: true))
            return;
        if (!await ConfirmSteamRestartAsync()) return;

        IsBusy = true;
        IsProgressIndeterminate = true;
        try
        {
            var (ok, error) = await _installer.UninstallAsync();
            _queue?.RecordPluginAction(Resources.Strings.Plugin_Activity_Uninstall, InstalledVersion, ok, error);
            if (ok)
                _toast.Show(Resources.Strings.Plugin_Toast_Title, Resources.Strings.Plugin_Toast_Removed);
            else
                _toast.ShowError(Resources.Strings.Plugin_Toast_Title,
                    string.Format(Resources.Strings.Plugin_Toast_UninstallFailed, error), error);
        }
        finally
        {
            IsBusy = false;
            await RefreshAsync(force: true);
        }
    }

    [RelayCommand]
    private void ToggleDetails() => ShowDetails = !ShowDetails;

    /// <summary>PLG-003: copies a plain-text diagnostic (versions, component states, paths) for
    /// support reports. Only non-secret facts — no keys, no machine identifiers.</summary>
    [RelayCommand]
    private void CopyDiagnostics()
    {
        var text = string.Join('\n',
            "LuaTools plugin diagnostics",
            $"installed version: {InstalledVersion}",
            $"latest version: {LatestVersion}",
            $"frontend: {FrontendStatus}",
            $"loader (winmm.dll): {DllStatus}",
            $"plugin folder: {FrontendPath}",
            $"loader path: {LoaderPath ?? "—"}",
            $"millennium coexisting: {MillenniumCoexisting}");
        if (!Services.Platform.ClipboardHelper.CopyToClipboard(text))
            _toast.Show(Resources.Strings.Plugin_Toast_Title, Resources.Strings.Err_ClipboardBusy, error: true);
    }

    [RelayCommand]
    private void OpenPluginFolder()
    {
        var dir = IsInstalled && !string.IsNullOrEmpty(FrontendPath) ? FrontendPath : null;
        if (dir is null || !_fs.DirectoryExists(dir)) return;
        SteamService.ShowInExplorer(dir);
    }

    /// <summary>PLG-002: the plugin's GitHub repo — the feature card's "docs" link.</summary>
#pragma warning disable S2325 // Bound in PluginView.xaml (CommandParameter) — must stay an instance member.
    public string PluginRepoUrl =>
        $"https://github.com/{AppConfig.PluginReleasesOwner}/{AppConfig.PluginReleasesRepo}";
#pragma warning restore S2325

    /// <summary>PLG-002: open a docs/repo URL in the default browser (feature-card links).</summary>
    [RelayCommand]
    private void OpenUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https")) return;
        SteamService.OpenUrl(uri.ToString());
    }

    [RelayCommand(CanExecute = nameof(IsNetworkAvailable))]
    private async Task CheckForUpdatesAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        IsProgressIndeterminate = true;
        try
        {
            await RefreshAsync(force: true);
            if (StatusLine is null)
                _toast.Show(Resources.Strings.Plugin_Toast_Title,
                    UpdateAvailable ? Resources.Strings.Plugin_Toast_UpdateAvailable : Resources.Strings.Plugin_Toast_UpToDate);
        }
        finally { IsBusy = false; }
    }
}
