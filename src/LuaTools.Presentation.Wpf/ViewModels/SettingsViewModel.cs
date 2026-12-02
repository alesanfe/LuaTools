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

public partial class SettingsViewModel : ObservableObject
{
    private readonly SettingsService _settings;
    private readonly AuthService _auth;
    private readonly SteamService _steam;
    private readonly HubcapService _hubcap;
    private readonly DiagnosticsService _diagnostics;
    private readonly LuaTools.Application.Abstractions.IVaultAdmin _vault;
    private readonly CacheRegistry _cacheRegistry;
    private readonly LuaTools.Application.Abstractions.IDialogService _dialogs;
    private readonly LuaTools.Application.Abstractions.IRegistryService _registry;
    private readonly LuaTools.Application.Abstractions.IFileSystem _fs;
    private readonly LuaTools.Application.Abstractions.IClock _clock;
    private readonly ConnectivityGate _net;
    private readonly SourcePackRegistry? _packs;
    private readonly Infrastructure.Network.ProviderRegistry? _providers;
    private readonly Infrastructure.Network.ProviderFeedMonitor? _feedMonitor;
    private readonly Infrastructure.Configuration.StoreHealthService? _storeHealth;

    [ObservableProperty] private string? _displayName;
    [ObservableProperty] private string? _email;
    [ObservableProperty] private string? _avatarUrl;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRealUser))]
    private bool _isGuest = true;

    public bool IsRealUser => !IsGuest;

    // ── Login-required redirect banner ─────────────────────────────
    /// <summary>Set by App when navigating here from a protected action. Null = banner hidden.</summary>
    [ObservableProperty] private string? _loginRequiredMessage;

    [RelayCommand]
    private void DismissLoginRequired() => LoginRequiredMessage = null;

    // ── Bot-provisioned account re-link banner ──────────────────────
    /// <summary>True when the signed-in session is a Discord bot placeholder (@bot.lua.tools).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowBotLinkBanner))]
    private bool _isBotProvisioned;

    /// <summary>Session-only. Resets next launch so the banner re-checks on every startup.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowBotLinkBanner))]
    private bool _botBannerDismissed;

#pragma warning disable S2325 // Bound in SettingsView.xaml (Visibility) — must stay an instance member.
    public bool ShowBotLinkBanner => IsBotProvisioned && !BotBannerDismissed;
#pragma warning restore S2325

    // ── Steam location ──────────────────────────────────────────────
    [ObservableProperty] private string _steamPath = "";
    [ObservableProperty] private bool _isSteamOverridden;
    [ObservableProperty] private string _steamSource = "";
    [ObservableProperty] private string? _steamWarning;

    // ── Install behavior ────────────────────────────────────────────
    /// <summary>Auto Update Apps (Don't Lock Manifests). Persisted via SettingsService.</summary>
    [ObservableProperty] private bool _autoUpdateApps;

    partial void OnAutoUpdateAppsChanged(bool value) => _settings.AutoUpdateApps = value;

    /// <summary>FastFetch: auto-download from the first available source. Same persisted setting the Add
    /// screen's toggle drives (both read/write SettingsService.FastFetch).</summary>
    [ObservableProperty] private bool _fastFetch;

    partial void OnFastFetchChanged(bool value) => _settings.FastFetch = value;

    /// <summary>Native SteamKit2 depot downloads (default ON; the engine falls back to
    /// DepotDownloaderMod automatically whenever it can't start). Persisted via SettingsService.</summary>
    [ObservableProperty] private bool _useSteamKitDepots;

    partial void OnUseSteamKitDepotsChanged(bool value) => _settings.UseSteamKitDepots = value;

    /// <summary>Donate spare Steam decryption keys to the community pool. Persisted via SettingsService.</summary>
    [ObservableProperty] private bool _donateKeys;

    partial void OnDonateKeysChanged(bool value) => _settings.DonateKeys = value;

    // ── Startup behavior ────────────────────────────────────────────
    private const string RunKeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "LuaTools";

    /// <summary>Launch the app on Windows sign-in (writes HKCU …\Run). Persisted via SettingsService.</summary>
    [ObservableProperty] private bool _startWithWindows;

    partial void OnStartWithWindowsChanged(bool value)
    {
        _settings.StartWithWindows = value;
        if (value)
            // --minimized: start silently in the tray on sign-in so it just serves the
            // local backend (127.0.0.1:6767) for the Steam plugin without stealing focus.
            _registry.SetValue(RegistryHive.CurrentUser, RegistryView.Default, RunKeyPath,
                RunValueName, $"\"{Environment.ProcessPath}\" --minimized");
        else
            _registry.DeleteValue(RegistryHive.CurrentUser, RegistryView.Default, RunKeyPath, RunValueName);
    }

    /// <summary>Minimize to the system tray instead of the taskbar. Persisted via SettingsService.</summary>
    [ObservableProperty] private bool _minimizeToTray;

    partial void OnMinimizeToTrayChanged(bool value)
    {
        _settings.MinimizeToTray = value;
        if (!value) RequestShowWindow?.Invoke(); // turning it off restores the window if it's hidden in the tray
    }

    /// <summary>Set by App: restore the main window from the tray (used when Minimize-to-tray is turned off).</summary>
    public Action? RequestShowWindow { get; set; }

    // ── Language ────────────────────────────────────────────────────
    /// <summary>Available UI languages (native endonyms, matching Steam's list). "System default"
    /// (null tag) follows Windows. Languages whose .resx isn't present fall back to English.</summary>
    public ObservableCollection<LanguageOption> LanguageOptions { get; } =
    [
        new(Resources.Strings.Settings_Language_SystemDefault, null),
        new("English", "en"),
        new("简体中文", "zh-Hans"),
        new("繁體中文", "zh-Hant"),
        new("日本語", "ja"),
        new("한국어", "ko"),
        new("Español (España)", "es"),
        new("Español (Latinoamérica)", "es-419"),
        new("Português (Brasil)", "pt-BR"),
        new("Português (Portugal)", "pt-PT"),
        new("Français", "fr"),
        new("Deutsch", "de"),
        new("Italiano", "it"),
        new("Nederlands", "nl"),
        new("Polski", "pl"),
        new("Русский", "ru"),
        new("Українська", "uk"),
        new("العربية", "ar"),
        new("Čeština", "cs"),
        new("Magyar", "hu"),
        new("Română", "ro"),
        new("Türkçe", "tr"),
        new("Ελληνικά", "el"),
        new("Български", "bg"),
        new("ไทย", "th"),
        new("Tiếng Việt", "vi"),
        new("Bahasa Indonesia", "id"),
        new("Dansk", "da"),
        new("Suomi", "fi"),
        new("Norsk", "nb"),
        new("Svenska", "sv"),
    ];

    [ObservableProperty] private LanguageOption _selectedLanguage = null!;

    // ── DNS ─────────────────────────────────────────────────────────
    /// <summary>How host names are resolved. See <see cref="AppHttp"/>.</summary>
    public ObservableCollection<DnsModeOption> DnsModeOptions { get; } =
    [
        new(Resources.Strings.Settings_Dns_Auto, "Auto"),
        new(Resources.Strings.Settings_Dns_Always, "Always"),
        new(Resources.Strings.Settings_Dns_Never, "Never"),
    ];

    [ObservableProperty] private DnsModeOption _selectedDnsMode = null!;

    // Takes effect on new connections; pooled ones turn over within AppHttp's connection lifetime, so
    // there is no restart prompt here (unlike the language switch, which is baked in at parse time).
    partial void OnSelectedDnsModeChanged(DnsModeOption value)
    {
        if (value is not null) _settings.DnsMode = value.Tag;
    }

    private bool _suppressLanguagePrompt; // true during ctor init so we don't prompt on first bind

    partial void OnSelectedLanguageChanged(LanguageOption value)
    {
        if (value is null || _suppressLanguagePrompt) return;
        _settings.Language = value.Tag; // null = follow system
        // The whole UI is built with parse-time x:Static resources, so a relaunch is needed to re-read it.
        RequestRestartPrompt?.Invoke();
    }

    // ── Hubcap API key ──────────────────────────────────────────────
    /// <summary>The key the user is typing/pasting. Starts blank. The saved key is never shown back.</summary>
    [ObservableProperty] private string _hubcapKeyInput = "";

    /// <summary>Status line under the key box (usage/expiry on success, or an error). Null = hidden.</summary>
    [ObservableProperty] private string? _hubcapKeyStatus;

    /// <summary>Color for the status line: red on error, green on success.</summary>
    [ObservableProperty] private string _hubcapKeyStatusColor = UiPalette.SuccessSolid;
    /// <summary>True when a key is saved in settings (drives the "Clear" button + "configured" label).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowHubcapStats))]
    [NotifyPropertyChangedFor(nameof(HubcapStatsPending))]
    [NotifyPropertyChangedFor(nameof(HubcapStatsText))]
    private bool _hubcapIsKeyConfigured;

    /// <summary>True while validating (disables the buttons via <see cref="CanEditHubcapKey"/>).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditHubcapKey))]
    private bool _isValidatingHubcapKey;

    public bool CanEditHubcapKey => !IsValidatingHubcapKey;

    [ObservableProperty] private bool _isRefreshingHubcapStats;

    /// <summary>Latest stats for the saved key. Null = not loaded / no key / error.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HubcapStatsDisplay))]
    [NotifyPropertyChangedFor(nameof(HubcapStatsText))]
    [NotifyPropertyChangedFor(nameof(HubcapStatsPending))]
    [NotifyPropertyChangedFor(nameof(HubcapUsagePercent))]
    [NotifyPropertyChangedFor(nameof(ShowHubcapStats))]
    private HubcapStats? _hubcapStats;

    /// <summary>"12 / 25 requests today" or "12 / 25 requests today · expires 2026-08-15".</summary>
    public string? HubcapStatsDisplay =>
        HubcapStats is not null ? FormatHubcapStats(HubcapStats) : null;

    /// <summary>Progress bar fill 0.0–1.0.</summary>
    public double HubcapUsagePercent =>
        HubcapStats is { DailyLimit: > 0 } ? (double)HubcapStats.DailyUsage / HubcapStats.DailyLimit : 0;

    /// <summary>Show the usage card whenever a key is configured. It renders a loading state until stats
    /// arrive (never blank), so the section can't look broken while the fetch is in flight or after a
    /// transient failure (the key input is collapsed once configured, so this card is the only content).</summary>
    public bool ShowHubcapStats => HubcapIsKeyConfigured;

    /// <summary>Stats not yet loaded for a configured key → show the "Loading…" placeholder + indeterminate bar.</summary>
    public bool HubcapStatsPending => HubcapIsKeyConfigured && HubcapStats is null;

    /// <summary>Placeholder text shown until real stats load.</summary>
    public string HubcapStatsText => HubcapStatsDisplay ?? Resources.Strings.Common_Loading;

    /// <summary>Set by App so the guest "Sign in" button can run the Discord flow.</summary>
    public Func<Task>? RequestSignIn { get; set; }

    /// <summary>Set by App: actually relaunch the app (used after a language change).</summary>
    public Action? RequestRestart { get; set; }

    /// <summary>Show the "language changed. Restart now?" toast. Wired here so the VM stays UI-agnostic;
    /// App provides the toast + restart action.</summary>
    public Action? RequestRestartPrompt { get; set; }

    public SettingsViewModel(SettingsService settings, AuthService auth, SteamService steam,
        HubcapService hubcap,
        DiagnosticsService diagnostics,
        LuaTools.Application.Abstractions.IVaultAdmin vault, CacheRegistry cacheRegistry,
        LuaTools.Application.Abstractions.IDialogService dialogs,
        LuaTools.Application.Abstractions.IRegistryService registry,
        LuaTools.Application.Abstractions.IFileSystem? fs = null,
        LuaTools.Application.Abstractions.IClock? clock = null,
        Infrastructure.Network.ConnectivityService? connectivity = null,
        LuaTools.Application.Abstractions.IUiMarshaller? ui = null,
        SourcePackRegistry? packs = null,
        Infrastructure.Network.ProviderRegistry? providers = null,
        Infrastructure.Network.ProviderFeedMonitor? feedMonitor = null,
        Infrastructure.Configuration.StoreHealthService? storeHealth = null)
    {
        _net = BuildConnectivityGate(connectivity, ui);
        _packs = packs;
        _providers = providers;
        _feedMonitor = feedMonitor;
        _storeHealth = storeHealth;
        _dialogs = dialogs;
        _registry = registry;
        _fs = fs ?? LuaTools.Infrastructure.FileSystem.PhysicalFileSystem.Instance;
        _clock = clock ?? LuaTools.Infrastructure.Time.SystemClock.Instance;
        _settings = settings;
        _auth = auth;
        _steam = steam;
        _hubcap = hubcap;
        _diagnostics = diagnostics;
        _vault = vault;
        _cacheRegistry = cacheRegistry;
        _auth.AuthStateChanged += (_, _) => RefreshAccount();
        RefreshAccount();
        RefreshSteam();
        _autoUpdateApps = settings.AutoUpdateApps; // init from saved value (default ON) without triggering Save
        _fastFetch = settings.FastFetch;
        _useSteamKitDepots = settings.UseSteamKitDepots;
        _donateKeys = settings.DonateKeys;
        _startWithWindows = settings.StartWithWindows; // default OFF. Init without triggering the registry write
        _minimizeToTray = settings.MinimizeToTray;
        _hubcapIsKeyConfigured = !string.IsNullOrEmpty(settings.HubcapApiKey);
        _ryuuIsKeyConfigured = !string.IsNullOrEmpty(settings.RyuuApiKey);
        _manifestDexIsKeyConfigured = !string.IsNullOrEmpty(settings.ManifestDexApiKey);
        _steamGridDbIsKeyConfigured = !string.IsNullOrEmpty(settings.SteamGridDbApiKey);
        _steamWebApiIsKeyConfigured = !string.IsNullOrEmpty(settings.SteamWebApiKey);
        // Select the saved language (or "System default") without firing the restart prompt.
        _suppressLanguagePrompt = true;
        _selectedLanguage = LanguageOptions.FirstOrDefault(o => string.Equals(o.Tag, settings.Language)) ?? LanguageOptions[0];
        _suppressLanguagePrompt = false;

        // Assign the backing field, not the property: going through the setter would fire the change
        // handler and write the default straight back to disk on first open.
        _selectedDnsMode = DnsModeOptions.FirstOrDefault(o => string.Equals(o.Tag, settings.DnsMode)) ?? DnsModeOptions[0];
    }

    private void RefreshSteam()
    {
        string? path = _steam.EffectivePath;
        IsSteamOverridden = _steam.IsOverridden;
        SteamPath = path ?? Resources.Strings.Settings_SteamNotFound;
        if (IsSteamOverridden)
            SteamSource = Resources.Strings.Settings_SteamSource_Custom;
        else
            SteamSource = path is null ? Resources.Strings.Settings_SteamSource_NotFound
                : Resources.Strings.Settings_SteamSource_Auto;
        SteamWarning = path is not null && !_steam.IsValid ? Resources.Strings.Settings_SteamWarning_NoExe : null;
    }

    public void RefreshAccount()
    {
        IsGuest = _auth.IsGuest;
        DisplayName = _auth.DisplayName;
        Email = _auth.Email;
        AvatarUrl = _auth.AvatarUrl;
        IsBotProvisioned = _auth.IsBotProvisioned;
        if (!IsGuest) LoginRequiredMessage = null;
    }

    /// <summary>Hide the re-link banner for this session (returns next launch if still a bot account).</summary>
    [RelayCommand]
    private void DismissBotBanner() => BotBannerDismissed = true;

    /// <summary>RES-004: sign-in (Discord OAuth) and hubcap key validation / stats hit
    /// third-party hosts — gate on connectivity, never on our own backend.</summary>
    private ConnectivityGate BuildConnectivityGate(
        Infrastructure.Network.ConnectivityService? connectivity,
        LuaTools.Application.Abstractions.IUiMarshaller? ui) =>
        new(connectivity, ui ?? new Services.Platform.WpfUiMarshaller(), () =>
        {
            OnPropertyChanged(nameof(ConnectivityHint));
            SignInCommand.NotifyCanExecuteChanged();
            SignInWithCodeCommand.NotifyCanExecuteChanged();
            RefreshHubcapStatsCommand.NotifyCanExecuteChanged();
            ValidateAndSaveHubcapKeyCommand.NotifyCanExecuteChanged();
        });

    /// <summary>RES-004: account/key actions hit third-party hosts — gated only by real
    /// connectivity loss; a lua.tools outage doesn't block Discord/Hubcap.</summary>
    public bool IsNetworkAvailable => _net.NetworkAvailable;

    /// <summary>RES-004: hint in the account section while offline.</summary>
    public string? ConnectivityHint => IsNetworkAvailable ? null : Resources.Strings.Settings_OfflineHint;

    [RelayCommand(CanExecute = nameof(IsNetworkAvailable))]
    private async Task SignInAsync()
    {
        if (RequestSignIn is not null) await RequestSignIn();
    }

    // ── Discord bot code sign-in ────────────────────────────────────

    /// <summary>The 6-char code the user typed from the Discord <c>/login</c> DM.</summary>
    [ObservableProperty] private string _codeInput = "";

    /// <summary>True while redeeming. Disables the Redeem button via <see cref="CanRedeemCode"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRedeemCode))]
    private bool _isRedeemingCode;

    /// <summary>Error shown under the code box (expired/invalid/server). Null = hidden.</summary>
    [ObservableProperty] private string? _codeError;

    public bool CanRedeemCode => !IsRedeemingCode;

    /// <summary>Redeem the Discord bot code for a session (no browser needed).</summary>
    [RelayCommand(CanExecute = nameof(IsNetworkAvailable))]
    private async Task SignInWithCodeAsync()
    {
        string code = CodeInput.Trim();
        if (code.Length != 6) return;

        IsRedeemingCode = true;
        CodeError = null;
        try
        {
            await _auth.SignInWithCodeAsync(code);
            CodeInput = "";
        }
        catch (Exception ex)
        {
            CodeError = ex.Message;
        }
        finally
        {
            IsRedeemingCode = false;
        }
    }

    [RelayCommand]
    private void OverrideSteamFolder()
    {
        var folder = _dialogs.PickFolder(Resources.Strings.Settings_ChooseSteamFolder,
            _steam.EffectivePath ?? "");
        if (folder is not null)
        {
            _settings.SteamPathOverride = folder;
            RefreshSteam();
        }
    }

    [RelayCommand]
    private void ClearSteamOverride()
    {
        _settings.SteamPathOverride = null;
        RefreshSteam();
    }

    [RelayCommand]
    private void OpenSteamFolder()
    {
        string? path = _steam.EffectivePath;
        if (path is not null && _fs.DirectoryExists(path))
            SteamService.ShowInExplorer(path);
    }

    [RelayCommand]
    private void OpenWebsite() =>
        SteamService.OpenUrl(AppConfig.ApiBaseUrl);

    [RelayCommand]
    private void OpenHubcap() =>
        SteamService.OpenUrl(AppConfig.HubcapBaseUrl);

    [RelayCommand]
    private void OpenManifestDex() =>
        SteamService.OpenUrl(AppConfig.ManifestDexSiteUrl);

    [RelayCommand]
    private void OpenRyuu() =>
        SteamService.OpenUrl(AppConfig.RyuuBaseUrl);

    [RelayCommand]
    private void SignOut() => _auth.SignOut();

    // ── Manifest source packs ────────────────────────────────────────
    /// <summary>One pack with its on/off switch. Off removes every source the pack declares from
    /// the fetch chain without touching the JSON — the built-in pack has no file to switch off,
    /// so its switch renders disabled.</summary>
    public sealed class SourcePackRow : CommunityToolkit.Mvvm.ComponentModel.ObservableObject
    {
        private readonly Action<string, bool> _changed;
        private bool _isEnabled;

        public SourcePackRow(string fileName, string displayName, string detail,
            bool canToggle, bool isEnabled, Action<string, bool> changed)
        {
            FileName = fileName;
            DisplayName = displayName;
            Detail = detail;
            CanToggle = canToggle;
            _isEnabled = isEnabled;
            _changed = changed;
        }

        public string FileName { get; }
        public string DisplayName { get; }
        public string Detail { get; }
        /// <summary>Pack + detail for the row label: "SteamTools Hub mirrors — 6 sources".</summary>
        public string Label => $"{DisplayName} — {Detail}";
        /// <summary>False for the built-in pack: there is no file to delete, so it cannot be off.</summary>
        public bool CanToggle { get; }

        public bool IsEnabled
        {
            get => _isEnabled;
            set { if (SetProperty(ref _isEnabled, value)) _changed(FileName, value); }
        }
    }

    /// <summary>One API-key slot a loaded source pack declares via its auth.keyId block —
    /// the UI write path for <see cref="SettingsService.SetProviderKey"/> that keyed packs
    /// never had (the read side already worked through IProviderSecrets.KeyFor).</summary>
    public sealed partial class ProviderKeyRow : ObservableObject
    {
        private readonly Action<string?> _persist;
        private readonly Func<bool> _isSet;

        public ProviderKeyRow(string keyId, Action<string?> persist, Func<bool> isSet)
        {
            KeyId = keyId;
            _persist = persist;
            _isSet = isSet;
        }

        /// <summary>The credential slot name the pack's auth block declares ("depotbox", …).</summary>
        public string KeyId { get; }

        [ObservableProperty] private string _keyInput = "";
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(StateText))]
        private bool _isConfigured;
        [ObservableProperty] private string? _status;

        /// <summary>Configured/missing caption shown next to the slot name.</summary>
        public string StateText => IsConfigured
            ? Resources.Strings.Settings_ProviderKey_Configured
            : Resources.Strings.Settings_ProviderKey_NotSet;

        public void RefreshConfigured() => IsConfigured = _isSet();

        [RelayCommand]
        private void SaveProviderKey()
        {
            string v = KeyInput.Trim();
            _persist(v.Length == 0 ? null : v);
            KeyInput = "";
            RefreshConfigured();
            Status = IsConfigured
                ? Resources.Strings.Settings_ProviderKey_Saved
                : Resources.Strings.Settings_ProviderKey_Cleared;
        }

        [RelayCommand]
        private void ClearProviderKey()
        {
            _persist(null);
            KeyInput = "";
            RefreshConfigured();
            Status = Resources.Strings.Settings_ProviderKey_Cleared;
        }

        [RelayCommand]
        private void PasteProviderKey()
        {
            try
            {
                if (Services.Platform.ClipboardHelper.TryGetText(out var clip))
                    KeyInput = clip.Trim();
            }
            catch { /* clipboard can be transiently unavailable */ }
        }
    }

    public System.Collections.ObjectModel.ObservableCollection<SourcePackRow> SourcePacks { get; } = [];
    public System.Collections.ObjectModel.ObservableCollection<ProviderKeyRow> ProviderKeys { get; } = [];

    public bool HasSourcePacks => SourcePacks.Count > 0;
    public bool HasProviderKeys => ProviderKeys.Count > 0;

    /// <summary>Rebuild the key rows from the auth.keyId slots the loaded packs declare —
    /// runs inside <see cref="RefreshSourcePacks"/> so toggling a pack updates both lists.</summary>
    public void RefreshProviderKeys()
    {
        ProviderKeys.Clear();
        if (_packs is not null)
        {
            foreach (string keyId in _packs.Sources
                .Select(s => s.Auth?.KeyId)
                .Where(k => !string.IsNullOrWhiteSpace(k))
                .Select(k => k!)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(k => k, StringComparer.Ordinal))
            {
                string id = keyId;
                var row = new ProviderKeyRow(id,
                    persist: v => _settings.SetProviderKey(id, v),
                    isSet: () => _settings.ConfiguredKeyNames.Contains(id, StringComparer.Ordinal));
                row.RefreshConfigured();
                ProviderKeys.Add(row);
            }
        }
        OnPropertyChanged(nameof(HasProviderKeys));
    }

    /// <summary>Re-read the source-pack folder. Called when the page is shown, so dropping a file in and
    /// coming back here is enough to see whether it was accepted — no restart, since a pack is only ever
    /// data.</summary>
    public void RefreshSourcePacks()
    {
        if (_packs is null) return;
        _packs.Reload(SourceMeta.All.Keys.ToList());
        SourcePacks.Clear();
        foreach (var pack in _packs.Packs)
        {
            string detail = pack.Error is not null
                ? pack.Error
                : string.Format(CultureInfo.CurrentCulture,
                    Resources.Strings.Settings_SourcePacks_Count, pack.Sources.Count);
            bool canToggle = !string.Equals(pack.FileName, SourcePackRegistry.BuiltinPackFileName,
                StringComparison.OrdinalIgnoreCase);
            SourcePacks.Add(new SourcePackRow(pack.FileName, pack.DisplayName, detail, canToggle,
                !_packs.IsDisabled(pack.FileName),
                (file, enabled) => _packs.SetDisabled(file, !enabled)));
        }
        RefreshProviderKeys();
        OnPropertyChanged(nameof(HasSourcePacks));
    }

    [RelayCommand]
    private void OpenSourcesFolder()
    {
        if (_packs is null) return;
        _fs.CreateDirectory(_packs.Root);
        SteamService.ShowInExplorer(_packs.Root);
    }

    // ── Hubcap key management ───────────────────────────────────────

    /// <summary>Section to scroll to when the view loads ("steam"/"account"); the view
    /// consumes and clears it. Set by cross-page "open settings" actions.</summary>
    public string? PendingSection { get; set; }

    /// <summary>Called by the View when loaded. Auto-refreshes stats if a key is saved.</summary>
    public void OnViewLoaded()
    {
        if (HubcapIsKeyConfigured)
            RefreshHubcapStatsCommand.Execute(null);
        // Re-sync FastFetch in case the Add screen's toggle changed it this session (both are singletons
        // that only read the setting at construction). No-op if unchanged; a real change writes back the
        // same value, so no feedback loop.
        FastFetch = _settings.FastFetch;
        // Re-read the source-pack folder every time the page is shown: dropping a file in and coming
        // back here is enough to see whether it was accepted — no restart, since a pack is only ever data.
        RefreshSourcePacks();
        RefreshProviderHealth();
        _ = RefreshSourceUpdatesAsync();
        _ = RefreshVaultStatsAsync();
        _ = RefreshCacheRowsAsync();
    }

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

    // ── Ryuu key management ─────────────────────────────────────────
    // Minimal by design: Ryuu exposes no stats endpoint worth validating against, so "save" just
    // stores the key — an invalid one surfaces at download time via Ryuu_Err_InvalidKey.

    [ObservableProperty] private string _ryuuKeyInput = "";
    [ObservableProperty] private bool _ryuuIsKeyConfigured;
    [ObservableProperty] private string? _ryuuKeyStatus;

    [ObservableProperty] private string _manifestDexKeyInput = "";
    [ObservableProperty] private bool _manifestDexIsKeyConfigured;
    [ObservableProperty] private string? _manifestDexKeyStatus;

    [ObservableProperty] private string _steamGridDbKeyInput = "";
    [ObservableProperty] private bool _steamGridDbIsKeyConfigured;
    [ObservableProperty] private string? _steamGridDbKeyStatus;

    /// <summary>Store the SteamGridDB key verbatim — the API has no free validation endpoint, so a
    /// bad key just means covers never resolve through it.</summary>
    [RelayCommand]
    private void SaveSteamGridDbKey()
    {
        string key = SteamGridDbKeyInput.Trim();
        if (key.Length == 0) return;
        _settings.SteamGridDbApiKey = key;
        SteamGridDbIsKeyConfigured = true;
        SteamGridDbKeyInput = "";
        SteamGridDbKeyStatus = Resources.Strings.Settings_SteamGridDbKeySaved;
    }

    /// <summary>Forget the saved key — covers go back to Steam CDN + appdetails only.</summary>
    [RelayCommand]
    private void ClearSteamGridDbKey()
    {
        _settings.SteamGridDbApiKey = null;
        SteamGridDbIsKeyConfigured = false;
        SteamGridDbKeyInput = "";
        SteamGridDbKeyStatus = null;
    }

    /// <summary>Paste without revealing — same pattern as the Hubcap input.</summary>
    [RelayCommand]
    private void PasteSteamGridDbKey()
    {
        try
        {
            if (Services.Platform.ClipboardHelper.TryGetText(out var _clip))
                SteamGridDbKeyInput = _clip.Trim();
        }
        catch { /* clipboard can be transiently unavailable */ }
    }

    [RelayCommand]
    private void OpenSteamGridDb() => SteamService.OpenUrl(AppConfig.SteamGridDbKeyPageUrl);

    // ── Steam Web API key ───────────────────────────────────────────
    // Optional enrichment for emulator applies (Goldberg schema + inventory providers). Same
    // verbatim-store pattern as SteamGridDB — a bad key just means those fetches miss.

    [ObservableProperty] private string _steamWebApiKeyInput = "";
    [ObservableProperty] private bool _steamWebApiIsKeyConfigured;
    [ObservableProperty] private string? _steamWebApiKeyStatus;

    [RelayCommand]
    private void SaveSteamWebApiKey()
    {
        string key = SteamWebApiKeyInput.Trim();
        if (key.Length == 0) return;
        _settings.SteamWebApiKey = key;
        SteamWebApiIsKeyConfigured = true;
        SteamWebApiKeyInput = "";
        SteamWebApiKeyStatus = Resources.Strings.Settings_SteamWebApiKeySaved;
    }

    [RelayCommand]
    private void ClearSteamWebApiKey()
    {
        _settings.SteamWebApiKey = null;
        SteamWebApiIsKeyConfigured = false;
        SteamWebApiKeyInput = "";
        SteamWebApiKeyStatus = null;
    }

    [RelayCommand]
    private void PasteSteamWebApiKey()
    {
        try
        {
            if (Services.Platform.ClipboardHelper.TryGetText(out var _clip))
                SteamWebApiKeyInput = _clip.Trim();
        }
        catch { /* clipboard can be transiently unavailable */ }
    }

    [RelayCommand]
    private void OpenSteamWebApi() => SteamService.OpenUrl(AppConfig.SteamWebApiKeyPageUrl);

    /// <summary>Store the ManifestDeX Pro key verbatim — no cheap validation endpoint.</summary>
    [RelayCommand]
    private void SaveManifestDexKey()
    {
        string key = ManifestDexKeyInput.Trim();
        if (key.Length == 0) return;
        _settings.ManifestDexApiKey = key;
        ManifestDexIsKeyConfigured = true;
        ManifestDexKeyInput = "";
        ManifestDexKeyStatus = Resources.Strings.Settings_ManifestDexKeySaved;
    }

    /// <summary>Forget the saved key — ManifestDeX rows leave the Fixes catalog.</summary>
    [RelayCommand]
    private void ClearManifestDexKey()
    {
        _settings.ManifestDexApiKey = null;
        ManifestDexIsKeyConfigured = false;
        ManifestDexKeyInput = "";
        ManifestDexKeyStatus = null;
    }

    /// <summary>Paste without revealing — same pattern as the Hubcap input.</summary>
    [RelayCommand]
    private void PasteManifestDexKey()
    {
        try
        {
            if (Services.Platform.ClipboardHelper.TryGetText(out var _clip))
                ManifestDexKeyInput = _clip.Trim();
        }
        catch { /* clipboard can be transiently unavailable */ }
    }

    /// <summary>Store the typed key verbatim — there is no cheap validation call for it.</summary>
    [RelayCommand]
    private void SaveRyuuKey()
    {
        string key = RyuuKeyInput.Trim();
        if (key.Length == 0) return;
        _settings.RyuuApiKey = key;
        RyuuIsKeyConfigured = true;
        RyuuKeyInput = "";
        RyuuKeyStatus = Resources.Strings.Settings_RyuuKeySaved;
    }

    /// <summary>Forget the saved key — Ryuu rows lock again and the API proxy fallback returns.</summary>
    [RelayCommand]
    private void ClearRyuuKey()
    {
        _settings.RyuuApiKey = null;
        RyuuIsKeyConfigured = false;
        RyuuKeyInput = "";
        RyuuKeyStatus = null;
    }

    /// <summary>Paste without revealing — same pattern as the Hubcap input.</summary>
    [RelayCommand]
    private void PasteRyuuKey()
    {
        try
        {
            if (Services.Platform.ClipboardHelper.TryGetText(out var _clip))
                RyuuKeyInput = _clip.Trim();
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

    // ── Reset preferences (SET-004) ─────────────────────────────────
    [ObservableProperty] private string? _resetPrefsStatus;

    /// <summary>Restore default preferences. Setup values (Steam path, mode, language, API keys)
    /// are intentionally kept — losing them would break the install, and the confirm text says so.</summary>
    [RelayCommand]
    private async Task ResetPreferencesAsync()
    {
        if (!await _dialogs.ConfirmAsync(
                Resources.Strings.Settings_ResetPrefs,
                Resources.Strings.Settings_ResetPrefs_Confirm,
                Resources.Strings.Dialog_Yes, Resources.Strings.Dialog_No,
                isDestructive: true))
            return;
        _settings.ResetPreferences();
        // Push the defaults through the property setters so side effects run: StartWithWindows=false
        // unregisters the Run key; MinimizeToTray=false restores a tray-hidden window.
        AutoUpdateApps = _settings.AutoUpdateApps;
        FastFetch = _settings.FastFetch;
        UseSteamKitDepots = _settings.UseSteamKitDepots;
        DonateKeys = _settings.DonateKeys;
        MinimizeToTray = _settings.MinimizeToTray;
        StartWithWindows = _settings.StartWithWindows;
        SelectedDnsMode = DnsModeOptions[0];
        ResetPrefsStatus = Resources.Strings.Settings_ResetPrefs_Done;
    }

    // ── SET-006: settings export / import (secrets never travel) ─────
    [ObservableProperty] private string? _transferStatus;

    [RelayCommand]
    private void ExportSettings()
    {
        var savePath = _dialogs.PickSaveFile(Resources.Strings.Settings_Export,
            "JSON (*.json)|*.json", $"luatools-settings-{_clock.Now:yyyyMMdd}.json");
        if (savePath is null) return;
        try
        {
            _fs.WriteAllText(savePath, _settings.ExportJson());
            TransferStatus = string.Format(Resources.Strings.Settings_Export_Done, savePath);
        }
        catch (Exception ex)
        {
            TransferStatus = ex.Message;
        }
    }

    [RelayCommand]
    private async Task ImportSettingsAsync()
    {
        var openPath = _dialogs.PickOpenFile(Resources.Strings.Settings_Import, "JSON (*.json)|*.json");
        if (openPath is null) return;
        string json;
        try { json = await _fs.ReadAllTextAsync(openPath); }
        catch (Exception ex) { TransferStatus = ex.Message; return; }
        if (!SettingsService.TryParseImport(json, out var parsed, out var applied, out _) || parsed is null)
        {
            TransferStatus = Resources.Strings.Settings_Import_Invalid;
            return;
        }
        // Preview before applying — the confirm text is explicit that keys are NOT imported.
        if (!await _dialogs.ConfirmAsync(
                Resources.Strings.Settings_Import,
                string.Format(CultureInfo.CurrentCulture, Resources.Strings.Settings_Import_Confirm, applied.Count),
                Resources.Strings.Dialog_Yes, Resources.Strings.Dialog_No,
                isDestructive: true))
            return;
        _settings.ApplyImport(parsed);
        // Push imported values through the property setters (same reason as ResetPreferences):
        // side effects like the Run-key registration and Steam-path refresh must see them.
        AutoUpdateApps = _settings.AutoUpdateApps;
        FastFetch = _settings.FastFetch;
        UseSteamKitDepots = _settings.UseSteamKitDepots;
        DonateKeys = _settings.DonateKeys;
        MinimizeToTray = _settings.MinimizeToTray;
        StartWithWindows = _settings.StartWithWindows;
        SelectedDnsMode = DnsModeOptions.FirstOrDefault(o => string.Equals(o.Tag, _settings.DnsMode)) ?? DnsModeOptions[0];
        RefreshSteam();
        TransferStatus = Resources.Strings.Settings_Import_Done;
    }

    /// <summary>"4/10 today". Appends "· expires yyyy-MM-dd" when the key has an expiry.</summary>
    private static string FormatHubcapStats(HubcapStats stats)
    {
        string usage = string.Format(CultureInfo.CurrentCulture, Resources.Strings.Settings_HubcapKeyOk, stats.DailyUsage, stats.DailyLimit);
        if (DateTimeOffset.TryParse(stats.ApiKeyExpiresAt, CultureInfo.InvariantCulture, DateTimeStyles.None, out var expiry))
            return string.Format(CultureInfo.CurrentCulture, Resources.Strings.Settings_HubcapKeyOkExpiry, stats.DailyUsage, stats.DailyLimit,
                expiry.ToString("yyyy-MM-dd", CultureInfo.CurrentCulture));
        return usage;
    }
}
