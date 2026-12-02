using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LuaTools.Domain;
using LuaTools.Presentation.Services;
using LuaTools.Infrastructure.Downloads;
using LuaTools.Infrastructure.FileSystem;
using LuaTools.Domain.Downloads;
using LuaTools.Infrastructure.Sources;
using LuaTools.Application.Abstractions;

using System.Globalization;
namespace LuaTools.Presentation.ViewModels;

public sealed partial class AddViewModel : ObservableObject, IDisposable
{
    private readonly LuaToolsApiClient _api;
    private readonly ManifestSourceSelector _selector;
    private readonly SettingsService _settings;
    private readonly AuthService _auth;
    private readonly ToastService _toast;
    private readonly LuaInstaller _installer;
    private readonly SteamAppListCache _appList;
    private readonly SteamAppInfoCache _appInfo;
    private readonly SteamDepotInfo _depotInfo;
    private readonly Infrastructure.Caching.LocalUsageService? _usage;

    // S6444: pasted URLs are arbitrary input — bound the matches.
    private static readonly Regex BareAppIdRegex = new(@"^\d{5,}$", RegexOptions.None, TimeSpan.FromMilliseconds(200));
    private static readonly Regex AppUrlRegex = new(@"/app/(?<appid>\d+)", RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(200));
    private readonly HardwareAppIdService _hardware;
    private readonly DownloadQueue _queue;
    private readonly ManifestJobFactory _jobs;
    private readonly DebounceGate _searchGate = new();
    private readonly DebounceGate _detailsGate = new();

    // Per-confirm steamcmd lookup: depot/DLC id → its real depot info (name/size/os/lang).
    private IReadOnlyDictionary<long, ContentDepot> _depotsById = new Dictionary<long, ContentDepot>();

    /// <summary>Set by App so a guest hitting "Download" can be sent through the Discord sign-in flow.</summary>
    public Func<Task>? RequestSignIn { get; set; }

    /// <summary>Set by App: navigate to Manage and open this appid's detail (the install banner's "Reveal").</summary>
    public Action<long>? NavigateToGame { get; set; }

    public ObservableCollection<SteamSearchResult> SearchResults { get; } = [];
    public ObservableCollection<SourceRowViewModel> Sources { get; } = [];
    public ObservableCollection<DlcDepot> DlcDepots { get; } = [];

    // ── Featured strips (Steam top-sellers / new-releases), shown when the page is idle ──
    public ObservableCollection<FeaturedItem> TopSellers { get; } = [];
    public ObservableCollection<FeaturedItem> NewReleases { get; } = [];

    // Per-row visibility so an empty category collapses (raised in LoadFeaturedAsync).
    public bool HasTopSellers => TopSellers.Count > 0;
    public bool HasNewReleases => NewReleases.Count > 0;

    /// <summary>Show the featured strips only when the user hasn't started anything, no text typed, no
    /// results open, no game loaded, no install banner. Once they search or pick a game, the strips hide.</summary>
    public bool ShowFeatured =>
        (TopSellers.Count > 0 || NewReleases.Count > 0)
        && string.IsNullOrWhiteSpace(SearchText)
        && !HasDetails && !HasSources && !HasInstallResult;

    /// <summary>ADD-002: thin loading/error strip shown where the featured rows will appear — without
    /// it the idle page looks empty (or silently broken) while Steam's featured feed loads.</summary>
    public bool ShowFeaturedStatus =>
        (IsFeaturedLoading || FeaturedFailed)
        && string.IsNullOrWhiteSpace(SearchText)
        && !HasDetails && !HasSources && !HasInstallResult;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowFeatured))]
    [NotifyPropertyChangedFor(nameof(ShowFeaturedStatus))]
    private string _searchText = "";
    [ObservableProperty] private bool _isSearching;
    [ObservableProperty] private bool _isResultsOpen;

    /// <summary>ADD-002: set when a real search completed with zero hits — the dropdown closes silently
    /// otherwise, which reads as "the app did nothing".</summary>
    [ObservableProperty] private bool _searchReturnedEmpty;
    [ObservableProperty] private string? _noResultsLabel;

    /// <summary>ADD-002: featured-strip loading/failure state. Failure used to be invisible.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowFeaturedStatus))]
    private bool _isFeaturedLoading;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowFeaturedStatus))]
    private bool _featuredFailed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDetails))]
    [NotifyPropertyChangedFor(nameof(ShowFeatured))]
    [NotifyPropertyChangedFor(nameof(ShowFeaturedStatus))]
    [NotifyCanExecuteChangedFor(nameof(FetchCommand))]
    private GameDetails? _details;

    public bool HasDetails => Details is not null;
    public string GenresText => Details is null ? "" : string.Join(", ", Details.Genres);

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(FetchCommand))]
    private bool _isChecking;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSources))]
    [NotifyPropertyChangedFor(nameof(ShowFeatured))]
    [NotifyPropertyChangedFor(nameof(ShowFeaturedStatus))]
    private bool _sourcesLoaded;

    public bool HasSources => SourcesLoaded && Sources.Count > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDlcInfo))]
    [NotifyPropertyChangedFor(nameof(DlcComplete))]
    [NotifyPropertyChangedFor(nameof(CanGenerateDlc))]
    private DlcInfo? _dlcInfo;

    public bool HasDlcInfo => DlcInfo is not null;
    public bool DlcComplete => DlcInfo?.MissingCount == 0;
    // haveCount > 0 → keys exist; missingCount == 0 → addappid alone suffices (mirrors the website rule)
    public bool CanGenerateDlc => DlcInfo is not null && (DlcInfo.HaveCount > 0 || DlcInfo.MissingCount == 0);

    /// <summary>True while the DLC job is queued or running (drives the button's spinner/disabled state).</summary>
    public bool IsGenerating => DlcQueueItem?.IsActive == true;
    [ObservableProperty] private string? _error;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLastDownload))]
    private DownloadedFile? _lastDownload;

    public bool HasLastDownload => LastDownload is not null;

    /// <summary>Drag-and-drop installer shown on the Add page.</summary>
    public DropInstallViewModel Drop { get; }

    // Set while a luatools://install/silent/<id> install runs so the download path skips the interactive
    // overwrite-confirm overlay (there's no surfaced window for the user to confirm it on).
    private bool _silentInstall;

    /// <summary>
    /// Called by the protocol handler for luatools://install/&lt;appid&gt;. Seeds the app, fetches details,
    /// enables FastFetch, and auto-fires the download. When <paramref name="onComplete"/> is supplied
    /// (the silent variant) the whole fetch→download→install chain runs headless and the final outcome
    /// is reported back via the callback (message, isError) so the caller can pop a tray notification.
    /// </summary>
    public async Task ProtocolInstallAsync(long appId, Action<string, bool>? onComplete = null)
    {
        _silentInstall = onComplete is not null;
        // Cleared so the completion await below can't latch onto a PREVIOUS protocol install's item and
        // report its stale outcome when this one enqueues nothing (no sources, or the fetch failed).
#pragma warning disable IDISP003 // queue-owned item reference; clearing does not leak it
        _lastEnqueued = null;
#pragma warning restore IDISP003
        FastFetch = true;
        _suppressSearch = true;
        SearchText = appId.ToString(CultureInfo.InvariantCulture);
        _suppressSearch = false;
        ResetResults();
        IsResultsOpen = false;

        try
        {
            Details = await _api.GetDetailsAsync(appId.ToString(CultureInfo.InvariantCulture), CancellationToken.None);
            OnPropertyChanged(nameof(GenresText));
        }
        catch
        {
            onComplete?.Invoke(Resources.Strings.Add_Err_Generic, true);
            _silentInstall = false;
            return;
        }

        if (HasDetails)
            await FetchCommand.ExecuteAsync(null);

        // The download is no longer inline: FetchAsync only ENQUEUES it. Wait for the queue item to
        // reach a terminal state before reporting, otherwise the caller's tray balloon fires early and
        // (on a cold silent launch) App's post-balloon shutdown timer can kill the app mid-download.
        if (onComplete is not null)
        {
            var item = _lastEnqueued;
#pragma warning disable VSTHRD003 // Completion is a TCS settled by the queue pump, not a task started
            if (item is not null) await item.Completion; // on another context — awaiting it cannot deadlock.
#pragma warning restore VSTHRD003

            if (InstallStatus is not null)
                onComplete(InstallStatus, InstallFailed);
            else
                onComplete(Error ?? Resources.Strings.Add_Err_Generic, true);
            _silentInstall = false;
        }
    }

    // The most recent item this view model queued. ProtocolInstall awaits it so the silent-install
    // callback reflects the real outcome rather than "the download started".
    // Ownership stays with DownloadQueue — it disposes items when they settle (see DownloadQueue ~318).
#pragma warning disable IDISP002, IDISP003 // queue-owned item reference, not ours to dispose
    private DownloadItem? _lastEnqueued;
#pragma warning restore IDISP002, IDISP003

    // ── Steam-plugin headless add (reflected over HTTP; no window) ────
    /// <summary>Headless add driven by the Steam store plugin. Seeds the appid and runs the SAME
    /// FetchAsync pipeline the app UI uses (dynamic sources + Hubcap synth + key-gating + usage +
    /// FastFetch auto-download). The plugin polls state via the HTTP server and, when FastFetch is
    /// off, picks a source with <see cref="DownloadSourceByNameAsync"/>. Unlike ProtocolInstall this
    /// does NOT force FastFetch. It respects the user's setting so the plugin popup matches the app.</summary>
    public async Task StartPluginAddAsync(long appId)
    {
        _silentInstall = true; // headless: no surfaced window to confirm an overwrite on
        _suppressSearch = true;
        SearchText = appId.ToString(CultureInfo.InvariantCulture);
        _suppressSearch = false;
        ResetResults();
        IsResultsOpen = false;
        InstallStatus = null;
        Error = null;
        try
        {
            Details = await _api.GetDetailsAsync(appId.ToString(CultureInfo.InvariantCulture), CancellationToken.None);
            OnPropertyChanged(nameof(GenresText));
        }
        catch
        {
            Error = Resources.Strings.Add_Err_Generic;
            return;
        }
        if (HasDetails) await FetchCommand.ExecuteAsync(null);
    }

    /// <summary>Plugin picked a source by name (FastFetch-off path). Download+install it headlessly.</summary>
    public Task DownloadSourceByNameAsync(string name)
    {
        _silentInstall = true;
        var row = Sources.FirstOrDefault(s =>
            string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase)
            || string.Equals(s.DisplayName, name, StringComparison.OrdinalIgnoreCase));
        return row is null ? Task.CompletedTask : DownloadFromSourceAsync(row);
    }

    // ── Install result banner ───────────────────────────────────────
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasInstallResult))]
    [NotifyPropertyChangedFor(nameof(ShowFeatured))]
    [NotifyPropertyChangedFor(nameof(ShowFeaturedStatus))]
    private string? _installStatus;

    [ObservableProperty] private bool _installFailed;
    public bool HasInstallResult => InstallStatus is not null;

    // The appid the banner's "Reveal" opens. Captured at install time so it survives the user clearing
    // the search box (which nulls Details) while the banner is still showing.
    private long? _installedAppId;

    // ── Overwrite confirm overlay (base game whose lua already exists) ──
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDiffAdded))]
    private List<DiffRow> _diffAdded = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDiffRemoved))]
    private List<DiffRow> _diffRemoved = [];

    [ObservableProperty] private bool _isConfirmingOverwrite;
    [ObservableProperty] private string _confirmTitle = "";
    [ObservableProperty] private string? _confirmNoChanges;

    public bool HasDiffAdded => DiffAdded.Count > 0;
    public bool HasDiffRemoved => DiffRemoved.Count > 0;

    // Set while an overwrite overlay is open; the confirm/cancel commands complete it, which unblocks
    // the queue job waiting in ConfirmOverwriteAsync.
    private TaskCompletionSource<bool>? _pendingConfirm;

    // Only one overlay can be shown at a time (there is a single set of overlay properties), so
    // simultaneous confirmations serialize here rather than overwriting each other's diff.
    private readonly SemaphoreSlim _confirmGate = new(1, 1);
    private readonly LuaTools.Application.Abstractions.IFileSystem _fs;
    private readonly LuaTools.Application.Abstractions.IUiMarshaller _ui;
    private readonly ConnectivityGate _net;

    /// <summary>The in-flight DLC generate, so the DLC button can disable itself while it runs.</summary>
#pragma warning disable IDISP002, IDISP003, IDISP005 // queue-owned item reference, not ours to dispose
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGenerating))]
    private DownloadItem? _dlcQueueItem;
#pragma warning restore IDISP002, IDISP003, IDISP005

    private bool _suppressSearch;
    private string? _fastFetchSource;

    [ObservableProperty] private bool _fastFetch;
    partial void OnFastFetchChanged(bool value) => _settings.FastFetch = value;

    /// <summary>Re-sync the FastFetch toggle from the saved setting when the Add view appears. The Settings
    /// page exposes the same toggle, and both VMs are singletons that otherwise only read it at startup.</summary>
    public void SyncFastFetch() => FastFetch = _settings.FastFetch;

    public AddViewModel(LuaToolsApiClient api, ManifestSourceSelector selector, SettingsService settings,
        AuthService auth, ToastService toast, LuaInstaller installer,
        SteamAppListCache appList, SteamAppInfoCache appInfo, SteamDepotInfo depotInfo,
        HardwareAppIdService hardware, DropInstallViewModel drop,
        DownloadQueue queue, ManifestJobFactory jobs,
        LuaTools.Application.Abstractions.IUiMarshaller? ui = null,
        LuaTools.Application.Abstractions.IFileSystem? fs = null,
        Infrastructure.Network.ConnectivityService? connectivity = null,
        Infrastructure.Caching.LocalUsageService? usage = null)
    {
        _ui = ui ?? new Services.Platform.WpfUiMarshaller();
        _fs = fs ?? LuaTools.Infrastructure.FileSystem.PhysicalFileSystem.Instance;
        _net = new ConnectivityGate(connectivity, _ui, () => { }); // search checks BackendReachable inline — no CanExecute to refresh
        _api = api;
        _selector = selector;
        _settings = settings;
        _auth = auth;
        _toast = toast;
        _installer = installer;
        _appList = appList;
        _appInfo = appInfo;
        _depotInfo = depotInfo;
        _hardware = hardware;
        _queue = queue;
        _jobs = jobs;
        _usage = usage;
        Drop = drop;
        _fastFetch = settings.FastFetch;
    }

    /// <summary>
    /// Pre-fill from the Manage page "Update" action and fetch the app's details directly. The appid
    /// is authoritative here, so resolve it straight away. Don't route through search (bare numbers
    /// are now treated as title queries, not appids, so the text path would search instead of resolve).
    /// </summary>
    public void SeedSearch(long appId)
    {
        _suppressSearch = true;
        SearchText = appId.ToString(CultureInfo.InvariantCulture);
        _suppressSearch = false;

        ResetResults();
        Details = null;
        IsResultsOpen = false;
        _ = FetchDetailsDebouncedAsync(appId.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>Guests can browse but must sign in for gated actions. Returns true if a sign-in was triggered.</summary>
    private async Task<bool> PromptSignInIfGuestAsync(string message)
    {
        if (!_auth.IsGuest) return false;
        Error = message;
        _toast.Show(Resources.Strings.Fixes_SignInRequired, message);
        if (RequestSignIn is not null) await RequestSignIn();
        return true;
    }

    // ── Search ──────────────────────────────────────────────────────

    partial void OnSearchTextChanged(string value)
    {
        if (_suppressSearch) return;

        ResetResults();
        Details = null;

        // Cleared the box → back to the idle/featured state: dismiss the leftover install banner
        // (ResetResults already cleared Error). Otherwise HasInstallResult keeps the featured strips hidden.
        if (string.IsNullOrWhiteSpace(value))
            InstallStatus = null;

        string? appid = ExtractAppId(value);
        if (appid is not null)
        {
            IsResultsOpen = false;
            _ = FetchDetailsDebouncedAsync(appid);
            return;
        }

        _ = SearchDebouncedAsync(value);
    }

    private async Task SearchDebouncedAsync(string query)
    {
        var cts = _searchGate.Reset();
        try
        {
            await Task.Delay(350, cts.Token);
            if (string.IsNullOrWhiteSpace(query) || query.Length > 100)
            {
                SearchResults.Clear();
                IsResultsOpen = false;
                return;
            }

            // RES-004: game search is a lua.tools-backend call — when it can't be reached,
            // say so instead of running a request that fails into the generic "no results"
            // label (which would blame the query, not the connectivity).
            if (!_net.BackendReachable)
            {
                SearchResults.Clear();
                IsResultsOpen = false;
                SearchReturnedEmpty = true;
                NoResultsLabel = Resources.Strings.Add_OfflineSearch;
                return;
            }

            IsSearching = true;
            var results = await _api.SearchAsync(query.Trim(), cts.Token);
            if (cts.Token.IsCancellationRequested) return;

            SearchResults.Clear();
            // ADD-003: dedupe by appid — the storefront search occasionally returns the same
            // app twice (name variants), and a duplicate pick-list just looks broken.
            var seen = new HashSet<long>();
            foreach (var r in results)
            {
                r.HighlightTerm = query.Trim(); // ADD-003: match highlighting in the dropdown rows
                if (seen.Add(r.AppId) && !_hardware.IsBlacklisted(r.AppId))
                    SearchResults.Add(r); // hide Steam hardware
            }
            IsResultsOpen = SearchResults.Count > 0;
            // ADD-002: an empty result set used to close the dropdown silently — surface it instead.
            SearchReturnedEmpty = SearchResults.Count == 0;
            NoResultsLabel = SearchReturnedEmpty
                ? string.Format(CultureInfo.CurrentCulture, Resources.Strings.Add_NoResults, query.Trim())
                : null;
        }
        catch (OperationCanceledException) { /* superseded by newer input */ }
        catch (ApiException ex) { Error = ex.Message; }
        catch { /* network hiccup during typing. Ignore */ }
        finally
        {
            if (_searchGate.Owns(cts)) IsSearching = false;
        }
    }

    private async Task FetchDetailsDebouncedAsync(string appid)
    {
        var cts = _detailsGate.Reset();
        try
        {
            await Task.Delay(400, cts.Token);
            Details = await _api.GetDetailsAsync(appid, cts.Token);
            OnPropertyChanged(nameof(GenresText));
        }
        catch (OperationCanceledException) { /* superseded by a newer selection */ }
        catch { Details = null; /* details are a cosmetic side-panel — a failed fetch just stays empty */ }
    }

    [RelayCommand]
    private async Task SelectResultAsync(SteamSearchResult result)
    {
        _suppressSearch = true;
        SearchText = result.Name;
        _suppressSearch = false;

        IsResultsOpen = false;
        ResetResults();

        var cts = _detailsGate.Reset();
        try
        {
            Details = await _api.GetDetailsAsync(result.AppId.ToString(CultureInfo.InvariantCulture), cts.Token);
            OnPropertyChanged(nameof(GenresText));
        }
        catch (OperationCanceledException) { /* superseded by a newer selection */ }
        catch { Details = null; /* details are a cosmetic side-panel — a failed fetch just stays empty */ }
    }

    /// <summary>Click a featured-strip card → load that game's details (same path as a search result).</summary>
    [RelayCommand]
    private async Task SelectFeaturedAsync(FeaturedItem item)
    {
        if (item is null) return;
        _suppressSearch = true;
        SearchText = item.Name;
        _suppressSearch = false;

        IsResultsOpen = false;
        ResetResults();

        var cts = _detailsGate.Reset();
        try
        {
            Details = await _api.GetDetailsAsync(item.AppId.ToString(CultureInfo.InvariantCulture), cts.Token);
            OnPropertyChanged(nameof(GenresText));
        }
        catch (OperationCanceledException) { /* superseded by a newer selection */ }
        catch { Details = null; /* details are a cosmetic side-panel — a failed fetch just stays empty */ }
    }

    /// <summary>Fetch the Steam featured strips once (top sellers + new releases). Best-effort: on failure
    /// the collections stay empty and the strips simply don't render. Steam hardware (Deck, Index, …) is
    /// filtered out via the hardware blacklist.</summary>
    public async Task LoadFeaturedAsync()
    {
        if (TopSellers.Count > 0 || NewReleases.Count > 0) return; // already loaded
        // ADD-002: track the load so the idle page can show progress + a retryable failure instead of
        // looking empty. Best-effort: a failure only empties the strips, it never blocks the page.
        IsFeaturedLoading = true;
        FeaturedFailed = false;
        try
        {
            await _hardware.EnsureFreshAsync(); // make sure the blacklist is current before filtering
            var (top, fresh) = await _api.GetFeaturedAsync(CancellationToken.None);
            foreach (var i in top.Where(i => !_hardware.IsBlacklisted(i.Id)))
                TopSellers.Add(new FeaturedItem(i.Id, i.Name, i.LargeCapsuleImage));
            foreach (var i in fresh.Where(i => !_hardware.IsBlacklisted(i.Id)))
                NewReleases.Add(new FeaturedItem(i.Id, i.Name, i.LargeCapsuleImage));
        }
        catch { FeaturedFailed = true; }
        finally
        {
            IsFeaturedLoading = false;
            OnPropertyChanged(nameof(HasTopSellers));
            OnPropertyChanged(nameof(HasNewReleases));
            OnPropertyChanged(nameof(ShowFeatured));
        }
    }

    /// <summary>ADD-002: single "Retry" affordance next to any error — re-runs whichever operation
    /// produced it (fetch when a game is loaded, the last search, or the featured strips).</summary>
    [RelayCommand]
    private void Retry()
    {
        Error = null;
        if (HasDetails) { _ = FetchCommand.ExecuteAsync(null); return; }
        if (!string.IsNullOrWhiteSpace(SearchText)) { OnSearchTextChanged(SearchText); return; }
        _ = LoadFeaturedAsync();
    }

    [RelayCommand]
    private void CloseResults() => IsResultsOpen = false;

    // ── Fetch (sources or DLC info, depending on app type) ─────────

    private bool CanFetch() => HasDetails && !IsChecking;

    // Non-DLC path: source selection rules live in ManifestSourceSelector (ARCH-002) — ordering,
    // synthesized Hubcap row, keyless lock and the FastFetch pick all come back typed.
    private async Task FetchSourcesAsync()
    {
        var details = Details!;
        var res = await _selector.ResolveAsync(details.AppId, CancellationToken.None);
        // PERF-003: the user may have picked another game while ResolveAsync was in flight —
        // the stale fetch must not repopulate Sources with the old app's rows.
        if (!ReferenceEquals(Details, details)) return;
        foreach (var c in res.Rows)
            Sources.Add(new SourceRowViewModel(this, c));

        await ApplyHubcapStateAsync();

        if (FastFetch)
        {
            var pick = await _selector.FastPickAsync(res, CancellationToken.None);
            var best = pick is null ? null : Sources.FirstOrDefault(s => string.Equals(s.Name, pick.Pick.Name));
            if (best is null || !best.CanDownload)
            {
                Error = Resources.Strings.Add_FastFetch_NoSource;
                return;
            }
            _fastFetchSource = best.DisplayName;
            await DownloadFromSourceAsync(best);
        }
        else
        {
            SourcesLoaded = true;
            await RefreshStandardUsageAsync();
        }
    }

    [RelayCommand(CanExecute = nameof(CanFetch))]
    private async Task FetchAsync()
    {
        if (Details is null) return;
        ResetResults();
        IsChecking = true;
        try
        {
            if (Details.IsDlc)
            {
                if (Details.BaseAppId is null)
                {
                    Error = Resources.Strings.Add_Err_BaseGame;
                    return;
                }
                var details = Details;
                string appid = details.AppId.ToString(CultureInfo.InvariantCulture);
                // Keyless first: steamcmd's public appinfo describes the DLC's depots for guests too.
                // The login-only API is just the fallback for when steamcmd can't describe either app.
                DlcInfo = await _api.GetDlcInfoLocalAsync(appid, details.BaseAppId, CancellationToken.None);
                if (DlcInfo is null && await PromptSignInIfGuestAsync(Resources.Strings.Add_SignIn_Dlc)) return;
                DlcInfo ??= await _api.GetDlcInfoAsync(appid, details.BaseAppId, CancellationToken.None);
                // PERF-003: same stale-write guard as FetchSourcesAsync — don't repopulate
                // after the user moved to another game.
                if (!ReferenceEquals(Details, details)) return;
                DlcDepots.Clear();
                // Included depots first, then missing: mirrors the website ordering
                foreach (var d in DlcInfo?.Depots.OrderByDescending(d => d.Included) ?? Enumerable.Empty<DlcDepot>())
                    DlcDepots.Add(d);
            }
            else
            {
                await FetchSourcesAsync();
            }
        }
        catch (ApiException ex)
        {
            Error = ex.Message;
        }
        catch (Exception)
        {
            Error = Resources.Strings.Add_Err_Generic;
        }
        finally
        {
            IsChecking = false;
        }
    }

    private async Task ApplyHubcapStateAsync()
    {
        var keyRows = Sources.Where(s => s.NeedsKey).ToList();
        if (keyRows.Count == 0) return;

        // Keyless rows came back locked from the selector already; with a key set the real lock
        // state comes from the Hubcap quota ("12/25" badge + out-of-quota lock).
        if (string.IsNullOrEmpty(_settings.HubcapApiKey)) return;
        var stats = await _selector.GetHubcapQuotaAsync(CancellationToken.None);
        foreach (var row in keyRows)
        {
            row.IsLocked = stats?.CanMakeRequests != true;
            if (stats is not null)
                row.StatsText = UsageBadge.Format(stats.DailyUsage, stats.DailyLimit);
        }
    }

    /// <summary>
    /// Refresh the standard "X/25" daily usage badge on every non-Hubcap source row (those count
    /// toward the lua.tools daily limit; Hubcap sources show their own X/800 instead). Signed-in only.
    /// </summary>
    public async Task RefreshStandardUsageAsync()
    {
        // Pack rows are excluded: they fetch straight from their declared url, never counting toward
        // the lua.tools daily limit this badge reports. Local-folder rows likewise — bytes already
        // on disk can't spend a quota.
        var standardRows = Sources.Where(s => !s.NeedsKey && !s.IsPack && !s.IsLocal).ToList();
        if (standardRows.Count == 0) return;
        if (_auth.IsGuest) return;

        var usageTask = _api.GetStandardUsageAsync(CancellationToken.None);
        var supporterTask = _api.GetSupporterStatusAsync(CancellationToken.None);
        // The server count spans devices and wins whenever it answers; the local counter — written
        // by the API client on every real manifest/denuvo download — is the fallback for a signed-in
        // user whose usage read failed (backend down, Supabase unreachable).
        var usage = await usageTask
            ?? (_usage is null ? null : new StandardUsage(_usage.TodayCount, AppConfig.DailyDownloadLimit));
        bool isSupporter = (await supporterTask)?.IsSupporter == true;

        foreach (var row in standardRows)
        {
            row.IsSupporter = isSupporter;
            if (usage is null) continue;
            row.StatsText = UsageBadge.Format(usage.Used, usage.Limit, isSupporter);
        }
    }

    // ── Downloads ───────────────────────────────────────────────────

    /// <summary>
    /// Base-game manifest zip. Builds a job and hands it to the shared queue; the download, the
    /// overwrite confirmation and the install all happen there.
    /// </summary>
    /// <remarks>
    /// Returns as soon as the item is queued, so several games can be added back to back. The old
    /// "one at a time" behaviour came from a <c>Sources.Any(s =&gt; s.IsDownloading)</c> gate; duplicate
    /// suppression is now the queue's DedupeKey, and the queue's concurrency cap (default 1) decides
    /// how many actually run at once.
    /// </remarks>
    public async Task<DownloadItem?> DownloadFromSourceAsync(SourceRowViewModel source)
    {
        if (Details is null) return null;

        // Hubcap downloads use the user's OWN key and never touch lua.tools, so a guest with a key
        // configured can download without signing in. Ryuu with the user's own auth key behaves the
        // same way — it goes direct to generator.ryuu.lol. A pack source is fetched straight from
        // the url its file names and never touches lua.tools either, so a lua.tools account has no
        // bearing on it. Every other source still needs a lua.tools account.
        bool ownKeySource =
            (source.NeedsKey && !string.IsNullOrEmpty(_settings.HubcapApiKey))
            || (string.Equals(source.Name, LuaTools.Infrastructure.Sources.RyuuService.SourceName, StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrEmpty(_settings.RyuuApiKey));
        if (!ownKeySource && !source.IsPack && !source.IsLocal
            && await PromptSignInIfGuestAsync(Resources.Strings.Add_SignIn_Download)) return null;

        Error = null;
        LastDownload = null;
        InstallStatus = null;

        // Captured now, not read from Details later: once the download is backgrounded the user can load
        // a different game before the confirmation appears, and the dialog must still name THIS one.
        long appId = Details.AppId;
        string gameName = Details.Name;
        bool needsKey = source.NeedsKey;

        var job = _jobs.CreateManifestJob(
            appId, gameName, source.Name, needsKey,
            // Silent/headless installs have no surfaced window to confirm on, so they skip the gate.
            confirm: _silentInstall ? null : (file, _, ct) => ConfirmOverwriteAsync(file, appId, gameName, ct),
            onFinished: (item, result) => OnManifestFinished(item, result, needsKey),
            onReveal: () => NavigateToGame?.Invoke(appId));

        var queued = _queue.Enqueue(job);
        source.QueueItem = queued;
#pragma warning disable IDISP003 // queue-owned item reference, not ours to dispose
        _lastEnqueued = queued;
#pragma warning restore IDISP003
        return queued;
    }

    /// <summary>DLC lua: download and install silently (it's just an unlock, no confirm).</summary>
    /// <remarks>No sign-in gate: the job builds the lua keylessly first (pack luaFile source or a
    /// minimal addappid), and only falls back to the account-gated API generator when those can't
    /// answer — a guest gets the local build rather than a sign-in wall.</remarks>
    [RelayCommand]
    private void GenerateDlc()
    {
        if (Details?.BaseAppId is null) return;

        Error = null;
        LastDownload = null;
        InstallStatus = null;

        long appId = Details.AppId;
        var job = _jobs.CreateDlcJob(
            appId, Details.BaseAppId, Details.Name,
            onFinished: (item, result) => OnManifestFinished(item, result, needsKey: false),
            onReveal: () => NavigateToGame?.Invoke(appId));

#pragma warning disable IDISP003 // queue-owned item references, not ours to dispose
        DlcQueueItem = _lastEnqueued = _queue.Enqueue(job);
#pragma warning restore IDISP003
    }

    /// <summary>
    /// Terminal callback for a manifest/DLC job: drive the install banner and refresh the usage badge.
    /// Runs on the dispatcher.
    /// </summary>
    private void OnManifestFinished(DownloadItem item, JobResult? result, bool needsKey)
    {
        _installedAppId = item.AppId; // the banner's "Reveal" target, even after the search is cleared

        if (result is null)
        {
            // Cancelled, or failed before the install phase. item.Message already holds the reason.
            if (item.Status == DownloadStatus.Failed) Error = item.Message;
            else { InstallStatus = item.Message; InstallFailed = false; }
        }
        else
        {
            InstallFailed = !result.Ok;
            InstallStatus = result.Message;
            if (result.Ok && _fastFetchSource is not null)
            {
                InstallStatus += " " + string.Format(Resources.Strings.Add_FastFetch_Via, _fastFetchSource);
                _fastFetchSource = null;
            }
        }

        // Usage just changed: Hubcap against the key's own quota, everything else against the 25/day.
        _ = needsKey ? ApplyHubcapStateAsync() : RefreshStandardUsageAsync();
    }

    // ── Install + overwrite confirm ─────────────────────────────────

    /// <summary>
    /// The queue's confirmation gate for a manifest whose lua is already installed: show the
    /// before/after diff overlay and block until the user answers. True installs, false discards.
    /// </summary>
    /// <remarks>
    /// <para>Called by <see cref="DownloadQueue"/> from a background thread, so everything here marshals
    /// to the dispatcher. While this is awaited the item has already released its concurrency slot, so
    /// an overlay the user ignores delays only its own install.</para>
    ///
    /// <para><paramref name="appId"/> and <paramref name="gameName"/> are passed in rather than read
    /// from <c>Details</c>: the user can load a different game while this download is in flight, and the
    /// overlay must describe the game that was actually downloaded.</para>
    ///
    /// <para>Only one overlay can be open at a time (there is a single set of overlay properties), so
    /// concurrent confirmations queue behind <c>_confirmGate</c>.</para>
    /// </remarks>
    private async Task<bool> ConfirmOverwriteAsync(
        DownloadedFile file, long appId, string gameName, CancellationToken ct)
    {
        // No existing lua → nothing to confirm against, install straight away.
        string? existing = _installer.ReadInstalledLua(appId);
        if (existing is null) return true;

        await _confirmGate.WaitAsync(ct);
        try
        {
            var oldLua = LuaFileParser.Parse(existing, appId);
            var newLua = ExtractLuaFromZip(_fs, file.FilePath, appId);
            if (newLua is null) return true; // can't diff (bare lua / unreadable zip) → just install

            var diff = LuaFileParser.Diff(oldLua, newLua);
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            await _ui.PostAsync(() => PresentOverwriteOverlayAsync(diff, appId, gameName, tcs));

            // Cancelling the download while the overlay is open closes it and declines.
            await using var reg = ct.Register(() => tcs.TrySetResult(false));
            bool answer = await tcs.Task;

            await _ui.PostAsync(() =>
            {
                if (ReferenceEquals(_pendingConfirm, tcs))
                {
                    _pendingConfirm = null;
                    IsConfirmingOverwrite = false;
                }
            });
            return answer;
        }
        finally
        {
            _confirmGate.Release();
        }
    }

    [RelayCommand]
    private void ConfirmOverwrite()
    {
        IsConfirmingOverwrite = false;
        _pendingConfirm?.TrySetResult(true);
    }

    // Populate the overlay on the UI thread: diff rows, caption, then lazily resolve any DLC rows
    // still showing a bare id via appdetails and rebuild the rows once names arrive.
    private async Task PresentOverwriteOverlayAsync(
        LuaDiff diff, long appId, string gameName, TaskCompletionSource<bool> tcs)
    {
        // Names from caches + one steamcmd call (cached per app) → real names, sizes, OS, language.
        await _appList.EnsureLoadedAsync();
        _depotsById = await BuildDepotLookupAsync(appId);
        DiffAdded = diff.Added.Select(ToDiffRow).ToList();
        DiffRemoved = diff.Removed.Select(ToDiffRow).ToList();
        ConfirmTitle = string.Format(Resources.Strings.Add_Confirm_Replace, gameName);
        ConfirmNoChanges = diff.HasChanges ? null : Resources.Strings.Add_Confirm_NoChanges;
        _pendingConfirm = tcs;
        IsConfirmingOverwrite = true;

        var unnamed = diff.Added.Concat(diff.Removed)
            .Where(e => DiffDisplayName(e) is null)
            .Select(e => e.Id).Distinct().ToList();
        if (unnamed.Count > 0)
        {
            await Parallel.ForEachAsync(unnamed, new ParallelOptions { MaxDegreeOfParallelism = 4 },
                async (id, _) => await _appInfo.ResolveAsync(id, CancellationToken.None));
            if (IsConfirmingOverwrite && ReferenceEquals(_pendingConfirm, tcs))
            {
                DiffAdded = diff.Added.Select(ToDiffRow).ToList();
                DiffRemoved = diff.Removed.Select(ToDiffRow).ToList();
            }
        }
    }

    [RelayCommand]
    private void CancelOverwrite()
    {
        IsConfirmingOverwrite = false;
        _pendingConfirm?.TrySetResult(false);
    }

    /// <summary>Fetch the app's depots from steamcmd (cached) and index by depot id + dlcappid.</summary>
    private async Task<IReadOnlyDictionary<long, ContentDepot>> BuildDepotLookupAsync(long appId)
    {
        var map = new Dictionary<long, ContentDepot>();
        var info = await _depotInfo.GetAsync(appId, CancellationToken.None);
        if (info is null) return map;
        foreach (var d in info.Depots)
        {
            map[d.Id] = d;
            if (d.DlcAppId is { } dlc) map[dlc] = d;
        }
        return map;
    }

    /// <summary>Real Steam name for a lua entry (DLC name from caches, or lua comment); null if unknown.</summary>
    private string? DiffDisplayName(LuaEntry e)
    {
        var d = _depotsById.GetValueOrDefault(e.Id);
        if (d?.DlcAppId is { } dlc)
        {
            string? steamName = _appList.GetName(dlc) ?? _appInfo.GetCached(dlc)?.Name;
            if (steamName is not null) return steamName;
        }
        return _appList.GetName(e.Id) ?? _appInfo.GetCached(e.Id)?.Name ?? e.Comment;
    }

    /// <summary>Enriched diff row: real name + "id · size · OS · lang" + DLC/SHARED chip + SteamDB link.</summary>
    private DiffRow ToDiffRow(LuaEntry e)
    {
        var d = _depotsById.GetValueOrDefault(e.Id);
        bool isDlc = d?.IsDlc ?? false;
        bool isShared = d?.IsShared ?? false;

        string fallback;
        if (isDlc)
            fallback = string.Format(Resources.Strings.Manage_DlcName, d!.DlcAppId);
        else if (isShared)
            fallback = Resources.Strings.Manage_SharedDepot;
        else
            fallback = e.HasKey
                ? Resources.Strings.Manage_Depot
                : string.Format(CultureInfo.CurrentCulture, Resources.Strings.Manage_DlcName, e.Id);
        string title = DiffDisplayName(e) ?? fallback;

        var meta = new List<string> { e.Id.ToString(CultureInfo.InvariantCulture) };
        if (d is { Size: > 0 }) meta.Add(FormatSize(d.Size));
        if (!string.IsNullOrWhiteSpace(d?.Os)) meta.Add(PrettyOs(d.Os));
        if (!string.IsNullOrWhiteSpace(d?.Language)) meta.Add(d.Language);

        string url = d?.DlcAppId is { } dlcId
            ? $"https://steamdb.info/app/{dlcId}/"
            : $"https://steamdb.info/depot/{e.Id}/";

        return new DiffRow(title, string.Join("  ·  ", meta), isDlc, isShared, url);
    }

    [RelayCommand]
    private static void OpenSteamDb(DiffRow row) => SteamService.OpenUrl(row.SteamDbUrl);

    private static string FormatSize(long bytes)
    {
        if (bytes <= 0) return "";
        double gb = bytes / 1024d / 1024d / 1024d;
        if (gb >= 1) return $"{gb:0.##} GB";
        return $"{bytes / 1024d / 1024d:0.#} MB";
    }

    private static string PrettyOs(string os) => os switch
    {
        "windows" => "Windows",
        "macos" or "macosx" => "macOS",
        "linux" => "Linux",
        _ => os
    };

    /// <summary>Extract the .lua from a manifest archive and parse it (without installing).
    /// A bare-lua download (no archive wrapper) is parsed directly so the overwrite-diff still
    /// works for those sources. Content-sniffed via ArchiveReader — .zip and .7z both work.</summary>
    private static LuaContents? ExtractLuaFromZip(IFileSystem fs, string filePath, long appId)
    {
        try
        {
            using var reader = ArchiveReader.Open(filePath);
            var luaEntry = reader.Entries.FirstOrDefault(e =>
                !e.IsDirectory && e.LeafName.EndsWith(".lua", StringComparison.OrdinalIgnoreCase));
            if (luaEntry is null) return null;

            string tmp = Path.Combine(Path.GetTempPath(), $"luatools_diff_{appId}_{Guid.NewGuid():N}.lua");
            try
            {
                using var dst = fs.CreateFile(tmp);
                ArchiveEntryIO.CopyBounded(luaEntry, dst, maxBytes: 32L * 1024 * 1024);
                return LuaFileParser.Parse(tmp, appId);
            }
            finally { try { fs.DeleteFile(tmp); } catch { /* temp cleanup best-effort */ } }
        }
        catch (ExtractionException)
        {
            // Not a readable archive — could be a bare .lua download; try parsing it directly.
            try { return LuaFileParser.Parse(filePath, appId); }
            catch { return null; }
        }
        catch { return null; }
    }

    /// <summary>The install banner's "Reveal" → open this game in the Manage detail view.</summary>
    [RelayCommand]
    private void RevealInstalled()
    {
        if ((_installedAppId ?? Details?.AppId) is { } appId) NavigateToGame?.Invoke(appId);
    }

    // ── Helpers ─────────────────────────────────────────────────────

    private void ResetResults()
    {
        Sources.Clear();
        SourcesLoaded = false;
        DlcInfo = null;
        DlcDepots.Clear();
        Error = null;
        LastDownload = null;
        _fastFetchSource = null;
        SearchReturnedEmpty = false;
        NoResultsLabel = null;
    }

    /// <summary>
    /// Extract an appid from a Steam/SteamDB store URL (…/app/&lt;id&gt;), or from a bare number of 5+
    /// digits. Short numbers go through normal title search instead. Game titles like "007", "500"
    /// or "1942" are numbers too. Tradeoff: very old games with short appids (e.g. 500 = Left 4 Dead)
    /// won't auto-resolve from a bare number and must be searched or pasted as a URL.
    /// </summary>
    private static string? ExtractAppId(string input)
    {
        string trimmed = input.Trim();
        if (BareAppIdRegex.IsMatch(trimmed)) return trimmed;
        var m = AppUrlRegex.Match(trimmed);
        return m.Success ? m.Groups["appid"].Value : null;
    }
    public void Dispose()
    {
        _searchGate.Dispose();
        _detailsGate.Dispose();
        _confirmGate.Dispose();
    }

}
