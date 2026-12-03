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

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HubcapStatsPending))]
    [NotifyPropertyChangedFor(nameof(HubcapStatsText))]
    private bool _isRefreshingHubcapStats;

    /// <summary>A stats fetch has been attempted for the saved key — distinguishes "still
    /// loading" from "fetch failed", so a dead host doesn't read as an endless load.</summary>
    private bool _hubcapStatsAttempted;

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

    /// <summary>Stats not yet loaded for a configured key AND a fetch hasn't failed → show the
    /// "Loading…" placeholder + indeterminate bar. Once a fetch has run and returned nothing the
    /// card shows the error line instead of pretending to still be loading.</summary>
    public bool HubcapStatsPending =>
        HubcapIsKeyConfigured && HubcapStats is null && (!_hubcapStatsAttempted || IsRefreshingHubcapStats);

    /// <summary>Placeholder text: "Loading…" while a fetch may still deliver stats, the key-error
    /// line once one has failed — never stuck on "Cargando…" after a dead-host timeout.</summary>
    public string HubcapStatsText =>
        HubcapStatsDisplay ?? (HubcapStatsPending
            ? Resources.Strings.Common_Loading
            : Resources.Strings.Settings_HubcapKeyError);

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
        InitApiKeySlots();
        // Select the saved language (or "System default") without firing the restart prompt.
        _suppressLanguagePrompt = true;
        _selectedLanguage = LanguageOptions.FirstOrDefault(o => string.Equals(o.Tag, settings.Language)) ?? LanguageOptions[0];
        _suppressLanguagePrompt = false;

        // Assign the backing field, not the property: going through the setter would fire the change
        // handler and write the default straight back to disk on first open.
        _selectedDnsMode = DnsModeOptions.FirstOrDefault(o => string.Equals(o.Tag, settings.DnsMode)) ?? DnsModeOptions[0];

        // Same backing-field init for the theme picker — the setter would fire
        // RequestThemeApply and re-apply the theme on every settings open.
        _selectedThemeMode = ThemeModeOptions.FirstOrDefault(o => string.Equals(o.Tag, settings.ThemeMode)) ?? ThemeModeOptions[0];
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
}
