using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LuaTools.Domain;
using LuaTools.Application.Abstractions;
using LuaTools.Domain.Downloads;
using LuaTools.Presentation.Services;

namespace LuaTools.Presentation.ViewModels;

/// <summary>
/// "Mode" page: OpenSteamTools / BetterSteamTools / Custom. Mutually exclusive, one active at a time.
/// Checks status on page open; each card installs/switches after a Steam-shutdown confirmation, then
/// relaunches Steam so the new mode takes effect.
/// </summary>
public partial class ModeViewModel : ObservableObject
{
    private readonly UnlockerService _unlocker;
    private readonly ToastService _toast;
    private readonly SteamService _steam;
    private readonly CloudRedirectService _cloudRedirect;
    private readonly Infrastructure.Network.AuthService _auth;
    private readonly Infrastructure.Network.LuaToolsApiClient _api;
    private readonly LuaTools.Application.Abstractions.IFileSystem _fs;

    public ObservableCollection<ModeCardViewModel> Cards { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NotBusy))]
    [NotifyPropertyChangedFor(nameof(CanUseCloudRedirect))]
    private bool _isBusy;
    public bool NotBusy => !IsBusy;

    [ObservableProperty] private double _progress;
    [ObservableProperty] private bool _isProgressIndeterminate;

    // ── Steam-shutdown confirmation overlay ──────────────────────────
    [ObservableProperty] private bool _isConfirming;
    [ObservableProperty] private string _confirmTitle = "";
    private ModeCardViewModel? _pendingCard;

    public ModeViewModel(UnlockerService unlocker, ToastService toast, SteamService steam,
        CloudRedirectService cloudRedirect, Infrastructure.Network.AuthService auth,
        Infrastructure.Network.LuaToolsApiClient api,
        LuaTools.Application.Abstractions.IFileSystem? fs = null,
        LuaTools.Application.Abstractions.IUiMarshaller? ui = null,
        Infrastructure.Network.ConnectivityService? connectivity = null)
    {
        _fs = fs ?? LuaTools.Infrastructure.FileSystem.PhysicalFileSystem.Instance;
        _unlocker = unlocker;
        _toast = toast;
        _steam = steam;
        _cloudRedirect = cloudRedirect;
        _auth = auth;
        _api = api;
        // RES-004: installs and update checks fetch payloads from GitHub release feeds.
        _net = new ConnectivityGate(connectivity, ui ?? new Services.Platform.WpfUiMarshaller(), () =>
        {
            OnPropertyChanged(nameof(NetworkOfflineHint));
            InstallCommand.NotifyCanExecuteChanged();
            ConfirmInstallCommand.NotifyCanExecuteChanged();
            ManageCloudRedirectCommand.NotifyCanExecuteChanged();
            ToggleCloudRedirectCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(CanToggleCloudRedirect));
            UpdateCloudRedirectCommand.NotifyCanExecuteChanged();
            CheckForUpdatesCommand.NotifyCanExecuteChanged();
        });
    }

    /// <summary>RES-004: unlocker installs + CloudRedirect + version checks all download from GitHub.</summary>
    public bool IsNetworkAvailable => _net.NetworkAvailable;

    /// <summary>RES-004: hint above the mode cards while offline.</summary>
    public string? NetworkOfflineHint => IsNetworkAvailable ? null : Resources.Strings.Mode_OfflineHint;

    private readonly ConnectivityGate _net;

    // ── LuaCloud popup: point CloudRedirect at LuaCloud (paste a key, or fetch it with the account) ──
    private const string LuaCloudTitle = "LuaCloud™"; // product name, not localized

    [ObservableProperty] private bool _isLuaCloudOpen;
    [ObservableProperty] private string _luaCloudKey = "";
    [ObservableProperty] private string _luaCloudStatus = "";
    [ObservableProperty] private bool _luaCloudError;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LuaCloudIdle))]
    private bool _luaCloudBusy;
    public bool LuaCloudIdle => !LuaCloudBusy;

    [RelayCommand]
    private void OpenLuaCloud()
    {
        LuaCloudKey = "";
        SetLuaCloudStatus(Infrastructure.Platform.LuaCloudSetup.CurrentUserId(Infrastructure.Platform.LuaCloudSetup.ConfigDir) is null
            ? Resources.Strings.LuaCloud_Status_NotSet
            : Resources.Strings.LuaCloud_Status_Connected, error: false);
        IsLuaCloudOpen = true;
    }

    [RelayCommand]
    private void CloseLuaCloud() => IsLuaCloudOpen = false;

    [RelayCommand]
    private void SaveLuaCloudKey()
    {
        if (!Infrastructure.Platform.LuaCloudSetup.TryDecode(LuaCloudKey, out _, out _, out _))
        {
            SetLuaCloudStatus(Resources.Strings.LuaCloud_InvalidKey, error: true);
            return;
        }
        ApplyLuaCloud(LuaCloudKey);
    }

    [RelayCommand]
    private async Task FetchLuaCloudKeyAsync()
    {
        if (!_auth.IsSignedIn)
        {
            SetLuaCloudStatus(Resources.Strings.LuaCloud_SignInFirst, error: true);
            return;
        }
        LuaCloudBusy = true;
        try { ApplyLuaCloud(await _api.GetLuaCloudKeyAsync()); }
        catch (System.Exception e) { SetLuaCloudStatus(e.Message, error: true); }
        finally { LuaCloudBusy = false; }
    }

    [RelayCommand]
    private void ManageLuaCloud() => SteamService.OpenUrl(Infrastructure.Configuration.AppConfig.LuaCloudUrl);

    private void ApplyLuaCloud(string token)
    {
        try { Infrastructure.Platform.LuaCloudSetup.Apply(Infrastructure.Platform.LuaCloudSetup.ConfigDir, token); }
        catch (System.ArgumentException)
        {
            SetLuaCloudStatus(Resources.Strings.LuaCloud_InvalidKey, error: true);
            return;
        }
        catch (System.Exception e)
        {
            SetLuaCloudStatus(e.Message, error: true);
            return;
        }
        IsLuaCloudOpen = false;
        LuaCloudKey = "";
        _toast.Show(LuaCloudTitle, Resources.Strings.LuaCloud_Saved);
    }

    private void SetLuaCloudStatus(string text, bool error)
    {
        LuaCloudStatus = text;
        LuaCloudError = error;
    }

    /// <summary>CloudRedirect "Manage" (add-on panel): download (cache) the CloudRedirect GUI and launch it.</summary>
    [RelayCommand(CanExecute = nameof(IsNetworkAvailable))]
    private async Task ManageCloudRedirectAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        IsProgressIndeterminate = true;
        Progress = 0;
        try
        {
            var prog = new Progress<double?>(p =>
            {
                IsProgressIndeterminate = p is null;
                if (p is not null) Progress = p.Value * 100;
            });

            bool ok = await _cloudRedirect.LaunchAsync(prog);
            if (!ok)
                _toast.ShowError(Resources.Strings.Mode_CloudRedirect_Manage,
                    Resources.Strings.Mode_CloudRedirect_LaunchFailed);
        }
        finally
        {
            IsBusy = false;
            IsProgressIndeterminate = false;
        }
    }

    // ── CloudRedirect add-on (bottom panel; usable when either OST or BST is active) ───
    private const string CloudRedirectTitle = "CloudRedirect"; // product name, not localized

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowCloudRedirectManage))]
    [NotifyPropertyChangedFor(nameof(ShowCloudRedirectUpdate))]
    [NotifyPropertyChangedFor(nameof(CanUseCloudRedirect))]
    private bool _cloudRedirectUnlocked;

    /// <summary>Buttons on the add-on panel are usable only when unlocked (Nightly active) and idle.</summary>
    public bool CanUseCloudRedirect => CloudRedirectUnlocked && !IsBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CloudRedirectToggleText))]
    [NotifyPropertyChangedFor(nameof(ShowCloudRedirectManage))]
    [NotifyPropertyChangedFor(nameof(CanToggleCloudRedirect))]
    [NotifyCanExecuteChangedFor(nameof(ToggleCloudRedirectCommand))]
    private bool _cloudRedirectEnabled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowCloudRedirectUpdate))]
    private bool _cloudRedirectUpdateAvailable;

    [ObservableProperty] private string _cloudRedirectStatusText = "";

    public string CloudRedirectToggleText => CloudRedirectEnabled
        ? Resources.Strings.Mode_CloudRedirect_Disable
        : Resources.Strings.Mode_CloudRedirect_Enable;
    public bool ShowCloudRedirectUpdate => CloudRedirectUnlocked && CloudRedirectUpdateAvailable;
    public bool ShowCloudRedirectManage => CloudRedirectUnlocked && CloudRedirectEnabled;

    /// <summary>Refresh the add-on panel state. Reads dll/toml from disk (cheap); checks GitHub for an
    /// update only when unlocked (Nightly active), respecting forceRefresh.</summary>
    private async Task RefreshCloudRedirectAsync(bool forceRefresh)
    {
        CloudRedirectUnlocked = _unlocker.SelectedMode is UnlockerMode.Bst;
        var s = await _unlocker.GetCloudRedirectStateAsync(checkUpdate: CloudRedirectUnlocked, forceRefresh);
        CloudRedirectEnabled = s.Enabled;
        CloudRedirectUpdateAvailable = s.UpdateAvailable;

        if (!CloudRedirectUnlocked)
            CloudRedirectStatusText = Resources.Strings.Mode_CloudRedirect_Locked;
        else if (!s.Installed)
            CloudRedirectStatusText = Resources.Strings.Mode_CloudRedirect_Status_NotInstalled;
        else if (s.UpdateAvailable)
            CloudRedirectStatusText = Resources.Strings.Mode_CloudRedirect_Status_UpdateAvailable;
        else
            CloudRedirectStatusText = s.Enabled
                ? Resources.Strings.Mode_CloudRedirect_Status_Enabled
                : Resources.Strings.Mode_CloudRedirect_Status_Disabled;
    }

    /// <summary>Enable/disable the add-on (edits opensteamtool.toml; first enable also downloads the dll).
    /// Lightweight, no Steam close; the change applies on the next Steam launch.</summary>
    /// <remarks>RES-004 nuance: <b>disabling</b> only edits a local toml — never gate that direction.</remarks>
    public bool CanToggleCloudRedirect => IsNetworkAvailable || CloudRedirectEnabled;

    [RelayCommand(CanExecute = nameof(CanToggleCloudRedirect))]
    private async Task ToggleCloudRedirectAsync()
    {
        if (IsBusy || !CloudRedirectUnlocked) return;
        bool enabling = !CloudRedirectEnabled;
        IsBusy = true;
        IsProgressIndeterminate = true;
        Progress = 0;
        try
        {
            var prog = new Progress<double?>(p =>
            {
                IsProgressIndeterminate = p is null;
                if (p is not null) Progress = p.Value * 100;
            });

            var result = enabling
                ? await _unlocker.EnableCloudRedirectAsync(prog)
                : _unlocker.DisableCloudRedirect();

            if (result.Success)
                _toast.Show(CloudRedirectTitle, enabling
                    ? Resources.Strings.Mode_CloudRedirect_Toast_Enabled
                    : Resources.Strings.Mode_CloudRedirect_Toast_Disabled);
            else
                _toast.ShowError(CloudRedirectTitle, result.Error ?? "");

            await LoadAsync();
        }
        finally
        {
            IsBusy = false;
            IsProgressIndeterminate = false;
        }
    }

    /// <summary>Replace cloud_redirect.dll with the latest. Reports "close Steam" if it's locked.</summary>
    [RelayCommand(CanExecute = nameof(IsNetworkAvailable))]
    private async Task UpdateCloudRedirectAsync()
    {
        if (IsBusy || !CloudRedirectUnlocked) return;
        IsBusy = true;
        IsProgressIndeterminate = true;
        Progress = 0;
        try
        {
            var prog = new Progress<double?>(p =>
            {
                IsProgressIndeterminate = p is null;
                if (p is not null) Progress = p.Value * 100;
            });

            var result = await _unlocker.UpdateCloudRedirectAsync(prog);
            if (result.Success)
                _toast.Show(CloudRedirectTitle, Resources.Strings.Mode_CloudRedirect_Toast_Updated);
            else
                _toast.ShowError(CloudRedirectTitle, result.Error ?? "");

            await LoadAsync();
        }
        finally
        {
            IsBusy = false;
            IsProgressIndeterminate = false;
        }
    }

    /// <summary>True if a hidden mode should be shown: its reveal-file exists, or it's the active mode.</summary>
    private bool IsModeVisible(ModeDefinition def)
    {
        if (def.HiddenUnlessFile is null) return true;          // always-visible mode
        if (_unlocker.SelectedMode == def.Mode) return true;    // active → keep visible even if file gone
        string? root = _steam.EffectivePath;
        return root is not null && _fs.FileExists(Path.Combine(root, def.HiddenUnlessFile));
    }

    /// <summary>Rebuild the visible card list (hidden modes appear only when revealed). Preserves
    /// existing cards so their bound state isn't reset; adds/removes as visibility changes.</summary>
    private void SyncCards()
    {
        var visible = _unlocker.Modes
            .Where(IsModeVisible)
            .ToList();

        // Remove cards no longer visible.
        for (int i = Cards.Count - 1; i >= 0; i--)
            if (!visible.Any(d => d.Mode == Cards[i].Mode))
                Cards.RemoveAt(i);

        // Add newly-visible cards in definition order.
        foreach (var def in visible.Where(def => !Cards.Any(c => c.Mode == def.Mode)))
        {
            int idx = visible.IndexOf(def);
            idx = Math.Min(idx, Cards.Count);
            Cards.Insert(idx, new ModeCardViewModel(def.Mode, def.DisplayName, def.Description));
        }
    }

    /// <summary>
    /// Page open / refresh. Only the ACTIVE mode is checked against GitHub (inactive cards just show
    /// "Switch to this": switching re-fetches anyway, so pinging for them is wasted, and their hash
    /// check would be misleading since modes share filenames). Active check is cached briefly.
    /// </summary>
    private bool _detectionAttempted;

    public async Task LoadAsync(bool forceRefresh = false)
    {
        // Render visible cards immediately so the page never shows a blank body while
        // detection/refresh below runs.
        SyncCards();

        // First time with no mode selected: try to auto-detect an existing install by hashing the
        // on-disk DLLs against published releases, and adopt the match as active.
        if (!_detectionAttempted && _unlocker.SelectedMode is null)
        {
            _detectionAttempted = true;
            await _unlocker.DetectActiveModeAsync();
            SyncCards();
        }

        var active = _unlocker.SelectedMode;
        foreach (var card in Cards)
        {
            if (card.Mode == active)
            {
                card.StatusText = Resources.Strings.Mode_Checking;
                Apply(card, await _unlocker.GetStateAsync(card.Mode, forceRefresh));
            }
            else
            {
                // No network for inactive modes.
                Apply(card, new ModeState(card.Mode, ModeStatus.NotInstalled, IsActive: false, null));
            }
        }

        // Bottom CloudRedirect add-on panel (locked unless Nightly BST is the active mode).
        await RefreshCloudRedirectAsync(forceRefresh);
        OnPropertyChanged(nameof(DetectionFailed));
    }

    /// <summary>G-03: detection ran and found no mode — the page explains it instead of
    /// leaving every card at "unavailable" with no hint why.</summary>
    public bool DetectionFailed => _detectionAttempted && _unlocker.SelectedMode is null && !IsBusy;

    /// <summary>G-03: retry mode detection (e.g. after Steam finished installing).</summary>
    [RelayCommand]
    private async Task RedetectAsync()
    {
        _detectionAttempted = false;
        await LoadAsync();
        OnPropertyChanged(nameof(DetectionFailed));
    }

    private DateTime _lastCheck;

    [RelayCommand(CanExecute = nameof(IsNetworkAvailable))]
    private async Task CheckForUpdatesAsync()
    {
        // 30s cooldown: a forced refresh hits GitHub, and the unauthenticated API allows only 60/hr.
        if (IsBusy || DateTime.UtcNow - _lastCheck < TimeSpan.FromSeconds(30)) return;
        _lastCheck = DateTime.UtcNow;
        await LoadAsync(forceRefresh: true);
    }

    /// <summary>internal for unit tests — the status projection is the G-03 contract under test.</summary>
    internal static void Apply(ModeCardViewModel card, ModeState s)
    {
        // Only the ACTIVE mode shows real install/update status. Inactive modes share filenames with
        // the active one (different contents), so their hash check is meaningless. Show them simply
        // as the switch target instead of a misleading "Update available".
        if (s.Status == ModeStatus.UserManaged)
            // Custom: there's nothing to be up to date WITH, so the status never varies and the only
            // action is switching to it. Checked before IsActive so it never reads "Not active".
            card.StatusText = Resources.Strings.Mode_UserManaged;
        else if (s.Status == ModeStatus.Unknown)
            card.StatusText = Resources.Strings.Mode_StatusUnavailable;
        else if (!s.IsActive)
            card.StatusText = Resources.Strings.Mode_NotActive;
        else
            card.StatusText = s.Status switch
            {
                ModeStatus.NotInstalled => Resources.Strings.Mode_NotInstalled,
                ModeStatus.UpToDate => Resources.Strings.Mode_UpToDate,
                ModeStatus.UpdateAvailable => Resources.Strings.Mode_UpdateAvailable,
                ModeStatus.Incompatible => Resources.Strings.Mode_Status_Incompatible,
                _ => Resources.Strings.Mode_StatusUnavailable,
            };

        card.ButtonText = (s.IsActive, s.Status) switch
        {
            // Never rendered: ShowActionButton hides the button in this exact case. Mapped anyway so
            // a regression in that binding surfaces a harmless "Switch to this" rather than falling
            // through to "Install" on a mode that installs nothing.
            (true, ModeStatus.UserManaged) => Resources.Strings.Mode_Btn_Switch,
            (true, ModeStatus.UpToDate) => Resources.Strings.Mode_Btn_Reinstall,
            (true, ModeStatus.UpdateAvailable) => Resources.Strings.Mode_Btn_Update,
            (true, _) => Resources.Strings.Mode_Btn_Install,
            (false, _) => Resources.Strings.Mode_Btn_Switch,
        };
        card.IsActive = s.IsActive;
    }

    // ── Install with confirmation ────────────────────────────────────

    /// <summary>Card button → ask the user to confirm (Steam will be closed) before doing anything.</summary>
    [RelayCommand(CanExecute = nameof(IsNetworkAvailable))]
    private void Install(ModeCardViewModel card)
    {
        if (IsBusy) return;
        _pendingCard = card;
        ConfirmTitle = card.IsActive
            ? string.Format(Resources.Strings.Mode_Confirm_Reinstall, card.Title)
            : string.Format(Resources.Strings.Mode_Confirm_Switch, card.Title);
        IsConfirming = true;
    }

    [RelayCommand]
    private void CancelConfirm()
    {
        IsConfirming = false;
        _pendingCard = null;
    }

    [RelayCommand(CanExecute = nameof(IsNetworkAvailable))]
    private async Task ConfirmInstallAsync()
    {
        IsConfirming = false;
        var card = _pendingCard;
        _pendingCard = null;
        if (card is null) return;

        await RunInstallAsync(card.Mode);
    }

    private async Task RunInstallAsync(UnlockerMode mode)
    {
        if (IsBusy) return;
        IsBusy = true;
        IsProgressIndeterminate = true;
        Progress = 0;
        try
        {
            var prog = new Progress<double?>(p =>
            {
                IsProgressIndeterminate = p is null;
                if (p is not null) Progress = p.Value * 100;
            });

            // Correct order: kill Steam → write the files → relaunch Steam.
            // (Files can't be overwritten while Steam holds them open. CloudRedirect's CLI also closes
            //  Steam itself, but stopping first is harmless and keeps all modes consistent.)
            await Task.Run(SteamService.StopSteam);

            var result = await _unlocker.InstallAsync(mode, prog);

            if (result.Success)
            {
                bool started = await Task.Run(_steam.StartSteam);
                _toast.Show(Resources.Strings.Mode_Toast_Updated, started
                    ? string.Format(Resources.Strings.Mode_Toast_Updated_Restarting, mode)
                    : string.Format(Resources.Strings.Mode_Toast_Updated_Start, mode));
            }
            else
            {
                // Install failed: bring Steam back up anyway so the user isn't left without it.
                await Task.Run(_steam.StartSteam);
                _toast.ShowError(Resources.Strings.Mode_Toast_InstallFailed, Resources.Strings.Mode_Toast_InstallFailed_Body, result.Error);
            }

            await LoadAsync();
        }
        finally
        {
            IsBusy = false;
            IsProgressIndeterminate = false;
        }
    }
    // ── Revert to vanilla Steam (PR49+#48) ───────────────────────────
    // Single toast owner for the whole flow (PR48 pattern): only ConfirmRevertAsync emits
    // revert feedback, so the user never sees doubled or contradictory toasts.

    [ObservableProperty] private bool _isConfirmingRevert;
    [ObservableProperty] private bool _revertCleanLuas;
    [ObservableProperty] private bool _revertCleanManifests;

    /// <summary>Status line for the revert card: which path applies (backup restore vs payload
    /// deletion) and what the backup covers. Refreshed on page load.</summary>
    public string RevertBackupInfo
    {
        get
        {
            var info = _unlocker.Backup.GetInfo();
            return info.HasBackup
                ? string.Format(CultureInfo.CurrentCulture, Resources.Strings.Mode_Revert_BackupInfo,
                    info.CreatedAtUtc!.Value.LocalDateTime.ToString("g", CultureInfo.CurrentCulture), info.FileCount)
                : Resources.Strings.Mode_Revert_NoBackupInfo;
        }
    }

    [RelayCommand]
    private void RevertToVanilla() => IsConfirmingRevert = true;

    [RelayCommand]
    private void CancelRevert() => IsConfirmingRevert = false;

    [RelayCommand]
    private async Task ConfirmRevertAsync()
    {
        IsConfirmingRevert = false;
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            bool cleanLuas = RevertCleanLuas, cleanManifests = RevertCleanManifests;
            var result = await Task.Run(() => _unlocker.RevertToVanilla(cleanLuas, cleanManifests));
            if (result.Success)
            {
                _toast.Show(Resources.Strings.Mode_Revert_Toast_Title,
                    string.Format(CultureInfo.CurrentCulture, Resources.Strings.Mode_Revert_Toast_Ok,
                        result.RestoredFiles.Count, result.RemovedFiles.Count));
            }
            else
            {
                var bad = result.FailedFiles.Concat(result.HashMismatchFiles).ToList();
                _toast.ShowError(Resources.Strings.Mode_Revert_Toast_Title,
                    string.Format(CultureInfo.CurrentCulture, Resources.Strings.Mode_Revert_Toast_Partial,
                        bad.Count, string.Join(", ", bad)));
            }
            await LoadAsync();
            OnPropertyChanged(nameof(RevertBackupInfo));
        }
        finally
        {
            IsBusy = false;
        }
    }
}

