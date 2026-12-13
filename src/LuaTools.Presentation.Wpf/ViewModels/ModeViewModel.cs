using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LuaTools.Domain;
using LuaTools.Application.Abstractions;
using LuaTools.Domain.Downloads;
using LuaTools.Infrastructure.Operations;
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
    private readonly Infrastructure.Downloads.ManifestJobFactory? _fixJobs;
    private readonly Infrastructure.Platform.InstallStateRepairService? _installRepair;
    private readonly LuaTools.Application.Abstractions.IFileSystem _fs;

    public ObservableCollection<ModeCardViewModel> Cards { get; } = [];

    /// <summary>DEBT-004: interrupted operations found by the post-crash journal scan. Newest first.</summary>
    public ObservableCollection<OperationRecord> InterruptedOperations { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasInterruptedOperations))]
    [NotifyPropertyChangedFor(nameof(InterruptedOperationsBanner))]
    private int _interruptedOperationsCount;

    public bool HasInterruptedOperations => InterruptedOperationsCount > 0;
    public string InterruptedOperationsBanner => string.Format(CultureInfo.CurrentCulture,
        Resources.Strings.Recovery_Banner_Body, InterruptedOperationsCount);

    [ObservableProperty] private bool _isRecoveryOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RecoveryKindText))]
    [NotifyPropertyChangedFor(nameof(RecoveryDetailsText))]
    [NotifyPropertyChangedFor(nameof(CanResumeInterruptedOperation))]
    [NotifyPropertyChangedFor(nameof(CanRevertInterruptedOperation))]
    private OperationRecord? _selectedInterruptedOperation;

    public string RecoveryKindText => SelectedInterruptedOperation is { } rec
        ? rec.Kind switch
        {
            "install-mode" => string.Format(CultureInfo.CurrentCulture, Resources.Strings.Recovery_Kind_InstallMode, rec.Target),
            "revert-vanilla" => Resources.Strings.Recovery_Kind_RevertVanilla,
            "apply-fix" => string.Format(CultureInfo.CurrentCulture, Resources.Strings.Recovery_Kind_ApplyFix, rec.Target),
            "revert-fix" => string.Format(CultureInfo.CurrentCulture, Resources.Strings.Recovery_Kind_RevertFix, rec.Target),
            "repair-install" => string.Format(CultureInfo.CurrentCulture, Resources.Strings.Recovery_Kind_RepairInstall, rec.Target),
            _ => string.Format(CultureInfo.CurrentCulture, Resources.Strings.Recovery_Kind_Unknown, rec.Kind),
        }
        : "";

    public string RecoveryDetailsText
    {
        get
        {
            if (SelectedInterruptedOperation is not { } rec) return "";
            int done = rec.Steps.Count(s => string.Equals(s.State, "done", StringComparison.Ordinal));
            int failed = rec.Steps.Count(s => string.Equals(s.State, "failed", StringComparison.Ordinal));
            string next = rec.Steps.FirstOrDefault(s => string.Equals(s.State, "pending", StringComparison.Ordinal))?.Name
                ?? Resources.Strings.Recovery_NoPendingStep;
            return string.Format(CultureInfo.CurrentCulture, Resources.Strings.Recovery_Details,
                FormatStarted(rec.StartedUtc), done, rec.Steps.Count, failed, next);
        }
    }

    public bool CanResumeInterruptedOperation => SelectedInterruptedOperation is { } rec
        && !IsBusy && CanResumeRecord(rec);

    public bool CanRevertInterruptedOperation => SelectedInterruptedOperation is { } rec
        && !IsBusy && CanRevertRecord(rec);

    private bool CanResumeRecord(OperationRecord rec) => rec.Kind switch
    {
        "revert-vanilla" => true,
        "install-mode" => IsNetworkAvailable && TryGetInstallTarget(rec, out _),
        "revert-fix" => _fixJobs is not null && TryGetFixTarget(rec, out _, out _, out _),
        "repair-install" => _installRepair is not null && TryGetAppIdTarget(rec, out _),
        _ => false,
    };

    private bool CanRevertRecord(OperationRecord rec) => rec.Kind switch
    {
        "install-mode" => true,
        "apply-fix" => _fixJobs is not null && TryGetFixTarget(rec, out _, out _, out _),
        _ => false,
    };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NotBusy))]
    [NotifyPropertyChangedFor(nameof(CanUseCloudRedirect))]
    [NotifyPropertyChangedFor(nameof(CanResumeInterruptedOperation))]
    [NotifyPropertyChangedFor(nameof(CanRevertInterruptedOperation))]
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
        Infrastructure.Network.ConnectivityService? connectivity = null,
        Infrastructure.Downloads.ManifestJobFactory? fixJobs = null,
        Infrastructure.Platform.InstallStateRepairService? installRepair = null)
    {
        _fs = fs ?? LuaTools.Infrastructure.FileSystem.PhysicalFileSystem.Instance;
        _unlocker = unlocker;
        _toast = toast;
        _steam = steam;
        _cloudRedirect = cloudRedirect;
        _auth = auth;
        _api = api;
        _fixJobs = fixJobs;
        _installRepair = installRepair;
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
            OnPropertyChanged(nameof(CanResumeInterruptedOperation));
        });
    }

    /// <summary>RES-004: unlocker installs + CloudRedirect + version checks all download from GitHub.</summary>
    public bool IsNetworkAvailable => _net.NetworkAvailable;

    /// <summary>RES-004: hint above the mode cards while offline.</summary>
    public string? NetworkOfflineHint => IsNetworkAvailable ? null : Resources.Strings.Mode_OfflineHint;

    private readonly ConnectivityGate _net;

    // ── DEBT-004: interrupted-operation recovery ─────────────────────

    /// <summary>Re-scan the journal directory. The store excludes operations live in this process,
    /// so navigating away/back during an install cannot mislabel that install as interrupted.</summary>
    public void RefreshInterruptedOperations()
    {
        string? selectedId = SelectedInterruptedOperation?.Id;
        var records = _unlocker.ScanInterruptedOperations();
        InterruptedOperations.Clear();
        foreach (var rec in records) InterruptedOperations.Add(rec);
        InterruptedOperationsCount = records.Count;

        if (records.Count == 0)
        {
            SelectedInterruptedOperation = null;
            IsRecoveryOpen = false;
        }
        else if (selectedId is null || records.All(r => !string.Equals(r.Id, selectedId, StringComparison.Ordinal)))
        {
            SelectedInterruptedOperation = records[0];
        }
    }

    /// <summary>Startup toast entry point: navigate lands on Mode, then this opens the guided overlay.</summary>
    public void OpenRecoveryOverlay()
    {
        RefreshInterruptedOperations();
        if (InterruptedOperations.Count > 0) IsRecoveryOpen = true;
    }

    [RelayCommand]
    private void OpenRecovery() => OpenRecoveryOverlay();

    [RelayCommand]
    private void CloseRecovery() => IsRecoveryOpen = false; // "not now" leaves the journal visible for the next startup

    internal static bool TryGetInstallTarget(OperationRecord rec, out UnlockerMode mode)
    {
        mode = default;
        return string.Equals(rec.Kind, "install-mode", StringComparison.Ordinal)
            && Enum.TryParse(rec.Target, out mode)
            && Enum.IsDefined(mode);
    }

    internal static (bool CleanLuas, bool CleanManifests, bool RestartWhenDone) GetRevertOptions(OperationRecord rec)
    {
        static bool IsTrue(OperationRecord r, string key) =>
            r.Options is not null
            && r.Options.TryGetValue(key, out string? value)
            && string.Equals(value, "true", StringComparison.Ordinal);

        return (IsTrue(rec, "clean-luas"), IsTrue(rec, "clean-manifests"),
            IsTrue(rec, "restart-when-done") || IsTrue(rec, "steam-was-running"));
    }

    internal static bool TryGetFixTarget(OperationRecord rec,
        out long appId, out string fixId, out string gameName)
    {
        appId = 0;
        fixId = "";
        gameName = "";
        if (rec.Options is null
            || !rec.Options.TryGetValue("app-id", out string? appText)
            || !long.TryParse(appText, NumberStyles.Integer, CultureInfo.InvariantCulture, out appId)
            || appId <= 0
            || !rec.Options.TryGetValue("fix-id", out string? id)
            || string.IsNullOrWhiteSpace(id))
        {
            appId = 0;
            return false;
        }

        fixId = id;
        gameName = rec.Options.TryGetValue("game-name", out string? name) && !string.IsNullOrWhiteSpace(name)
            ? name
            : appId.ToString(CultureInfo.InvariantCulture);
        return true;
    }

    internal static bool TryGetAppIdTarget(OperationRecord rec, out long appId) =>
        long.TryParse(rec.Target, NumberStyles.Integer, CultureInfo.InvariantCulture, out appId) && appId > 0;

    private static string FormatStarted(string startedUtc) =>
        DateTimeOffset.TryParse(startedUtc, CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.RoundtripKind, out var parsed)
            ? parsed.LocalDateTime.ToString("g", CultureInfo.CurrentCulture)
            : startedUtc;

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
        RefreshInterruptedOperations();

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

    private async Task RunInstallAsync(UnlockerMode mode, string? recoveryOf = null)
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

            var result = await _unlocker.InstallAsync(mode, prog, recoveryOf: recoveryOf);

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

    // ── Guided recovery for interrupted operations (DEBT-004) ────────

    [RelayCommand]
    private async Task ResumeRecoveryAsync()
    {
        var rec = SelectedInterruptedOperation;
        if (rec is null || !CanResumeInterruptedOperation) return;
        IsRecoveryOpen = false;

        if (string.Equals(rec.Kind, "install-mode", StringComparison.Ordinal) && TryGetInstallTarget(rec, out var mode))
        {
            await RunInstallAsync(mode, rec.Id);
        }
        else if (string.Equals(rec.Kind, "revert-vanilla", StringComparison.Ordinal))
        {
            var options = GetRevertOptions(rec);
            await RunRevertAsync(options.CleanLuas, options.CleanManifests,
                recoveryOf: rec.Id, restartWhenDone: options.RestartWhenDone, recoveryAction: "resume");
        }
        else if (string.Equals(rec.Kind, "revert-fix", StringComparison.Ordinal)
            && TryGetFixTarget(rec, out long revertAppId, out string revertFixId, out string revertGameName))
        {
            await RunFixRevertRecoveryAsync(revertAppId, revertFixId, revertGameName, rec.Id);
        }
        else if (string.Equals(rec.Kind, "repair-install", StringComparison.Ordinal)
            && TryGetAppIdTarget(rec, out long repairAppId))
        {
            await RunRepairRecoveryAsync(repairAppId, rec.Id);
        }
    }

    /// <summary>Recovery exit ramp for an interrupted install: abandon the install and put Steam back
    /// to vanilla. User content (luas/manifests) is never swept as a side effect of crash recovery.</summary>
    [RelayCommand]
    private async Task RevertRecoveryAsync()
    {
        var rec = SelectedInterruptedOperation;
        if (rec is null || !CanRevertInterruptedOperation) return;
        IsRecoveryOpen = false;
        if (string.Equals(rec.Kind, "install-mode", StringComparison.Ordinal))
        {
            await RunRevertAsync(cleanLuas: false, cleanManifests: false,
                recoveryOf: rec.Id, restartWhenDone: false, recoveryAction: "revert");
        }
        else if (string.Equals(rec.Kind, "apply-fix", StringComparison.Ordinal)
            && TryGetFixTarget(rec, out long appId, out string fixId, out string gameName))
        {
            await RunFixRevertRecoveryAsync(appId, fixId, gameName, rec.Id, recoveryAction: "revert");
        }
    }

    private async Task RunFixRevertRecoveryAsync(long appId, string fixId, string gameName,
        string recoveryOf, string recoveryAction = "resume")
    {
        if (_fixJobs is null || IsBusy) return;
        IsBusy = true;
        try
        {
            await Task.Run(() => _fixJobs.RevertDenuvoFix(appId, fixId, gameName,
                recoveryOf: recoveryOf, recoveryAction: recoveryAction));
            await LoadAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task RunRepairRecoveryAsync(long appId, string recoveryOf)
    {
        if (_installRepair is null || IsBusy) return;
        IsBusy = true;
        IsProgressIndeterminate = true;
        try
        {
            var result = await _installRepair.RepairAsync(appId,
                recoveryOf: recoveryOf, recoveryAction: "resume");
            if (result.Repaired)
            {
                _toast.Show(Resources.Strings.Recovery_Title,
                    string.Format(CultureInfo.CurrentCulture, Resources.Strings.Recovery_Repair_Ok, appId));
            }
            else
            {
                _toast.ShowError(Resources.Strings.Recovery_Title,
                    string.Format(CultureInfo.CurrentCulture, Resources.Strings.Recovery_Repair_Failed, result.Reason));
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
        await RunRevertAsync(RevertCleanLuas, RevertCleanManifests);
    }

    private async Task RunRevertAsync(bool cleanLuas, bool cleanManifests,
        string? recoveryOf = null, bool restartWhenDone = false, string recoveryAction = "revert")
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            var result = await Task.Run(() => _unlocker.RevertToVanilla(cleanLuas, cleanManifests,
                recoveryOf: recoveryOf, recoveryAction: recoveryAction, restartWhenDone: restartWhenDone));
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

