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
    // ── Featured strips (Steam top-sellers / new-releases), shown when the page is idle ──
    public ObservableCollection<FeaturedItem> TopSellers { get; } = [];
    public ObservableCollection<FeaturedItem> NewReleases { get; } = [];

    /// <summary>"Your games not yet added" — owned minus installed, powered by the user's own
    /// steam-webapi key (GetOwnedGames). Empty until a key + steamid64 resolve, or after a
    /// failed fetch — the strip just doesn't render then.</summary>
    public ObservableCollection<FeaturedItem> LibraryMissing { get; } = [];

    // Per-row visibility so an empty category collapses (raised in LoadFeaturedAsync).
    public bool HasTopSellers => TopSellers.Count > 0;
    public bool HasNewReleases => NewReleases.Count > 0;
    public bool HasLibraryMissing => LibraryMissing.Count > 0;
    private bool _libraryMissingTried; // once per session — no re-fetch on every idle visit

    /// <summary>Non-game manifests that ship with (nearly) every Steam library — always noise in the
    /// "your games" strip. 228980 = Steamworks Common Redistributables (pulled in by most games).</summary>
    private static readonly HashSet<long> NonGameAppIds = [228980];

    /// <summary>Show the featured strips only when the user hasn't started anything, no text typed, no
    /// results open, no game loaded, no install banner. Once they search or pick a game, the strips hide.</summary>
    public bool ShowFeatured =>
        (TopSellers.Count > 0 || NewReleases.Count > 0 || LibraryMissing.Count > 0)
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

    /// <summary>"Larian Studios" or "dev / publisher" when they differ. Null when neither —
    /// the card's visibility binding collapses it.</summary>
    public string? StudiosText
    {
        get
        {
            if (Details is null) return null;
            var devs = string.Join(", ", Details.Developers);
            var pubs = string.Join(", ", Details.Publishers);
            if (devs.Length == 0) return pubs.Length == 0 ? null : pubs;
            if (pubs.Length == 0 || string.Equals(pubs, devs, StringComparison.Ordinal)) return devs;
            return $"{devs} / {pubs}";
        }
    }

    /// <summary>"Larian Studios · Lanzado el Aug 3, 2023" — one meta line, either piece dropped
    /// when absent. Null when neither exists so the row collapses.</summary>
    public string? MetaText
    {
        get
        {
            if (Details is null) return null;
            var parts = new List<string>(2);
            if (StudiosText is { } s) parts.Add(s);
            if (Details.ReleaseDate is { } rd)
                parts.Add(string.Format(CultureInfo.CurrentCulture, Resources.Strings.Add_Released, rd));
            return parts.Count == 0 ? null : string.Join(" · ", parts);
        }
    }

    /// <summary>Live "playing now" count for the card's game — the same keyless endpoint the
    /// Fixes flyout uses. Null until the probe lands (or if it fails) — the row stays hidden.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPlayersNow))]
    private long? _playersNow;

    public bool HasPlayersNow => PlayersNow is not null;

    /// <summary>A lua for this appid already sits in stplug-in — the card warns before the user
    /// re-downloads something they have (the overwrite confirm only fires at install time).</summary>
    [ObservableProperty] private bool _luaAlreadyInstalled;

    public bool HasDiscount => Details?.DiscountPercent > 0;
    public bool HasScreenshots => Details?.Screenshots.Count > 0;
    public bool HasDlcCount => Details?.DlcCount > 0;

    /// <summary>Percentage of positive Steam reviews (store endpoint, keyless). Null until the
    /// probe lands — the stats row cell stays hidden meanwhile.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReviewPercent))]
    private long? _reviewPercentPositive;

    public bool HasReviewPercent => ReviewPercentPositive is not null;

    /// <summary>Latest Steam news for the card's game (title + date, clickable). Empty until the
    /// keyless probe lands — the section just doesn't render.</summary>
    public ObservableCollection<NewsRow> News { get; } = [];
    public bool HasNews => News.Count > 0;

    /// <summary>One news headline as the card renders it — date preformatted, culture-aware.</summary>
    public sealed record NewsRow(string Title, string? Url, string DateText);

    /// <summary>Gameplay modes as localized chips, from Steam's English category descriptions —
    /// unknown/niche ones are dropped rather than shown in English. Rebuilt in OnDetailsChanged.</summary>
    public IReadOnlyList<string> CategoryList => _categoryList;
    private IReadOnlyList<string> _categoryList = [];

    public bool HasCategories => CategoryList.Count > 0;

    /// <summary>The stat tiles under the description — number over caption, rebuilt as each probe
    /// lands so they pop in progressively instead of waiting for the slowest.</summary>
    public ObservableCollection<StatTile> StatTiles { get; } = [];
    public bool HasStatTiles => StatTiles.Count > 0;

    /// <summary>One stat tile: big number, micro caption ("21.432" / "jugando ahora").</summary>
    public sealed record StatTile(string Number, string Caption);

    private void RebuildStatTiles()
    {
        StatTiles.Clear();
        if (PlayersNow is { } p)
            StatTiles.Add(new StatTile(p.ToString("N0", CultureInfo.CurrentCulture), Resources.Strings.Add_Stat_Playing));
        if (ReviewPercentPositive is { } pct)
            StatTiles.Add(new StatTile(pct.ToString(CultureInfo.CurrentCulture) + "%", Resources.Strings.Add_Stat_Positive));
        if (Details?.RecommendationsTotal is { } r)
            StatTiles.Add(new StatTile(r.ToString("N0", CultureInfo.CurrentCulture), Resources.Strings.Add_Stat_Reviews));
        if (Details?.Metacritic is { } mc)
            StatTiles.Add(new StatTile(mc.ToString(CultureInfo.CurrentCulture), Resources.Strings.Add_Stat_Metacritic));
        if (Details?.DlcCount > 0)
            StatTiles.Add(new StatTile(Details.DlcCount.ToString(CultureInfo.CurrentCulture), "DLC"));
        OnPropertyChanged(nameof(HasStatTiles));
    }

    private static string? LocalizeCategory(string en) => en switch
    {
        "Single-player" => Resources.Strings.GameMode_SinglePlayer,
        "Multi-player" => Resources.Strings.GameMode_Multiplayer,
        "Co-op" => Resources.Strings.GameMode_Coop,
        "Online Co-op" => Resources.Strings.GameMode_OnlineCoop,
        "Shared/Split Screen" or "Shared/Split Screen Co-op" => Resources.Strings.GameMode_SharedSplit,
        "PvP" => Resources.Strings.GameMode_PvP,
        "Online PvP" => Resources.Strings.GameMode_OnlinePvP,
        "Cross-Platform Multiplayer" => Resources.Strings.GameMode_CrossPlatform,
        "MMO" or "Massively Multiplayer" => Resources.Strings.GameMode_MMO,
        _ => null,
    };

    /// <summary>Generated-property hook: whenever a different game lands on the card, refresh the
    /// derived texts, fire the keyless probes (players / reviews / news) and re-check the
    /// lua-on-disk state. Null clears everything.</summary>
    partial void OnDetailsChanged(GameDetails? value)
    {
        PlayersNow = null;
        ReviewPercentPositive = null;
        LuaAlreadyInstalled = false;
        News.Clear();
        _categoryList = value?.Categories.Select(LocalizeCategory)
            .OfType<string>().Distinct(StringComparer.Ordinal).ToList() ?? [];
        OnPropertyChanged(nameof(GenresText));
        OnPropertyChanged(nameof(StudiosText));
        OnPropertyChanged(nameof(MetaText));
        OnPropertyChanged(nameof(HasDiscount));
        OnPropertyChanged(nameof(HasScreenshots));
        OnPropertyChanged(nameof(HasDlcCount));
        OnPropertyChanged(nameof(CategoryList));
        OnPropertyChanged(nameof(HasCategories));
        OnPropertyChanged(nameof(HasNews));
        RebuildStatTiles();
        if (value is null) return;
        LuaAlreadyInstalled = CheckLuaInstalled(value.AppId);
        if (_steamApi is not null)
        {
            _ = LoadPlayersNowAsync(value.AppId);
            _ = LoadReviewSummaryAsync(value.AppId);
            _ = LoadNewsAsync(value.AppId);
        }
    }

    private bool CheckLuaInstalled(long appId)
    {
        try
        {
            var dir = _steam?.StPlugInDir;
            return dir is not null
                && _fs.FileExists(System.IO.Path.Combine(dir,
                    appId.ToString(CultureInfo.InvariantCulture) + ".lua"));
        }
        catch { return false; }
    }

    private async Task LoadPlayersNowAsync(long appId)
    {
        try
        {
            var players = await _steamApi!.GetCurrentPlayersAsync(appId);
            if (Details?.AppId != appId) return; // user may have moved on mid-fetch
            PlayersNow = players;
            RebuildStatTiles();
        }
        catch { /* the live count is a nicety — the row just stays hidden */ }
    }

    private async Task LoadReviewSummaryAsync(long appId)
    {
        try
        {
            var summary = await _steamApi!.GetReviewSummaryAsync(appId);
            if (Details?.AppId != appId || summary?.PercentPositive is not { } pct) return;
            ReviewPercentPositive = pct;
            RebuildStatTiles();
        }
        catch { /* same — optional stats cell */ }
    }

    private async Task LoadNewsAsync(long appId)
    {
        try
        {
            // Over-fetch: GetNewsForApp mixes every regional fan feed into one stream (a Russian
            // fan group alone can fill the top slots for a Spanish user), and there is no server
            // language filter — so foreign-script titles are dropped client-side instead.
            var items = await _steamApi!.GetNewsAsync(appId, 8);
            if (Details?.AppId != appId || items is null) return;
            foreach (var n in items.Where(n => !IsForeignScript(n.Title)).Take(3))
                News.Add(new NewsRow(n.Title, n.Url,
                    DateTimeOffset.FromUnixTimeSeconds(n.Date).LocalDateTime.ToString(
                        "d MMM yyyy", CultureInfo.CurrentCulture)));
            OnPropertyChanged(nameof(HasNews));
        }
        catch { /* news is a nicety — the section just stays hidden */ }
    }

    /// <summary>True when the title is written in a script the UI culture doesn't use — Cyrillic
    /// for a Spanish/English user, CJK outside zh/ja/ko, etc. Crude but honest: steam feeds are
    /// per-language fan groups, so a script mismatch is always a language mismatch.</summary>
    private static bool IsForeignScript(string title)
    {
        bool cyrillic = false, cjk = false;
        foreach (var c in title)
        {
            if (c is >= 'Ѐ' and <= 'ӿ') cyrillic = true;
            else if (c is >= '一' and <= '鿿' or >= '぀' and <= 'ヿ' or >= '가' and <= '힯') cjk = true;
        }
        var culture = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        return (cyrillic && culture is not ("ru" or "uk" or "bg" or "be" or "sr" or "mk"))
            || (cjk && culture is not ("zh" or "ja" or "ko"));
    }

    /// <summary>Open a news item's Steam page in the browser — links never render in-app.</summary>
    [RelayCommand]
    private static void OpenNews(NewsRow? item)
    {
        if (item?.Url is { Length: > 0 } url) Infrastructure.Platform.SteamService.OpenUrl(url);
    }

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
        Infrastructure.Caching.LocalUsageService? usage = null,
        Infrastructure.Network.SteamPublicApi? steamApi = null,
        Infrastructure.Platform.SteamService? steam = null,
        Infrastructure.Platform.SteamLibraryService? lib = null,
        Infrastructure.Network.DenuvoCatalogService? catalog = null)
    {
        _steamApi = steamApi;
        _steam = steam;
        _lib = lib;
        _catalog = catalog;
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

    private readonly Infrastructure.Network.SteamPublicApi? _steamApi;
    private readonly Infrastructure.Platform.SteamService? _steam;
    private readonly Infrastructure.Platform.SteamLibraryService? _lib;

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
}
