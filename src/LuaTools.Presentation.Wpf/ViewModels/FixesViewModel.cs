using System.Globalization;
using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LuaTools.Domain;
using LuaTools.Application.Abstractions;
using LuaTools.Presentation.Services;
using LuaTools.Infrastructure.Downloads;
using LuaTools.Domain.Downloads;

namespace LuaTools.Presentation.ViewModels;

/// <summary>
/// "Fixes" page: browse games with Denuvo fixes (grid + search + tag filter), open a game to see its
/// fixes, and download a fix's manifest (force-locked lua install) or fix zip (extract into the game
/// folder if installed). Downloads are auth-gated and count toward the 25/day limit (server-side).
/// </summary>
public partial class FixesViewModel : PagedListViewModel<FixGameCardVm>
{
    private readonly LuaToolsApiClient api;
    private readonly Infrastructure.Network.DenuvoCatalogService? _catalog;
    private readonly ConnectivityGate _net;
    private readonly LuaTools.Application.Abstractions.IUiMarshaller _ui;
    private readonly AuthService auth;
    private readonly CoverCache covers;
    private readonly ToastService toast;
    private readonly SettingsService settings;
    private readonly DownloadQueue queue;
    private readonly ManifestJobFactory jobs;
    private readonly SteamLibraryService library;
    private readonly SteamService steam;
    private readonly LuaTools.Application.Abstractions.IFileSystem _fs;
    private readonly LuaTools.Application.Abstractions.IDialogService? _dialogs;
    private readonly Infrastructure.Sources.ManifestDexService? _manifestDex;
    private readonly InstallStateRepairService? _installRepair;

    /// <summary>The game-info block inside the flyout (Steam public data, PCGW compat, local
    /// tools). Null when the optional services aren't wired (tests).</summary>
    public GameInfoVm? GameInfo { get; }

    public FixesViewModel(
        LuaToolsApiClient api, AuthService auth, CoverCache covers, ToastService toast,
        SettingsService settings, DownloadQueue queue, ManifestJobFactory jobs,
        SteamLibraryService library, SteamService steam,
        LuaTools.Application.Abstractions.IFileSystem? fs = null,
        Infrastructure.Network.ConnectivityService? connectivity = null,
        LuaTools.Application.Abstractions.IUiMarshaller? ui = null,
        Infrastructure.Network.DenuvoCatalogService? catalog = null,
        LuaTools.Application.Abstractions.IDialogService? dialogs = null,
        Infrastructure.Sources.ManifestDexService? manifestDex = null,
        GameInfoVm? gameInfo = null,
        InstallStateRepairService? installRepair = null)
    {
        _catalog = catalog;
        _dialogs = dialogs;
        _manifestDex = manifestDex;
        _installRepair = installRepair;
        GameInfo = gameInfo;
        _fs = fs ?? LuaTools.Infrastructure.FileSystem.PhysicalFileSystem.Instance;
        _ui = ui ?? new Services.Platform.WpfUiMarshaller();
        // RES-004: re-evaluate backend-gated actions on reachability flips (marshalled via _ui).
        _net = new ConnectivityGate(connectivity, _ui, () =>
        {
            OnPropertyChanged(nameof(ListingOfflineHint));
            RefreshCommand.NotifyCanExecuteChanged();
            OpenGameCommand.NotifyCanExecuteChanged();
        });
        this.api = api;
        this.auth = auth;
        this.covers = covers;
        this.toast = toast;
        this.settings = settings;
        this.queue = queue;
        this.jobs = jobs;
        this.library = library;
        this.steam = steam;
        InitPageSize(settings.FixesPageSize);
    }

    /// <summary>Set by App so a guest hitting a download is sent through the Discord sign-in flow.</summary>
    public Func<Task>? RequestSignIn { get; set; }

    /// <summary>PAT-004: placeholder cards for the loading skeleton — enough to fill one screen
    /// row-wise so the grid's layout doesn't jump when real cards arrive.</summary>
    public IReadOnlyList<int> SkeletonTiles { get; } = Enumerable.Range(0, 8).ToArray();

    // The master list; the displayed page slice lives in the base's Items collection.
    private List<FixGameCardVm> _allGames = [];

    public ObservableCollection<TagPillVm> Tags { get; } = [];

    // IsLoading, EmptyMessage and the IsEmpty gating are inherited from PagedListViewModel<FixGameCardVm>.
    // Page size persists via SavePageSizeSetting below.
    protected override void SavePageSizeSetting(int size) => settings.FixesPageSize = size;

    /// <summary>Warm the cover images for just the freshly-shown page (idempotent, off-UI).</summary>
    protected override void OnPageSliced(IReadOnlyList<FixGameCardVm> slice)
    {
        foreach (var g in slice) _ = g.EnsureCoverAsync(covers);
    }

    [ObservableProperty] private string _searchText = "";
    partial void OnSearchTextChanged(string value) => ApplyFilter();

    [ObservableProperty] private string? _selectedTagId; // null = "All"

    // Appids with a lua in Steam's config/stplug-in ("my games"), so the page can filter the fix
    // listing down to games the user actually owns. Empty when Steam isn't set up / no luas installed.
    private HashSet<long> _installedAppIds = [];

    /// <summary>True once the listing has been fetched (set at the end of LoadAsync).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanFilter))]
    private bool _loaded;

    /// <summary>Gates the filter pills ("my games" + tags) behind a finished, non-empty listing.</summary>
    public bool CanFilter => Loaded && _allGames.Count > 0;

    /// <summary>Only show fix games the user has added (a lua in stplug-in). Mirrors Manage's "my games".</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MyGamesHint))]
    private bool _myGamesOnly;

    /// <summary>
    /// How many of the user's added games actually appear in the fix listing.
    /// </summary>
    /// <remarks>
    /// The count must be the INTERSECTION, not <c>_installedAppIds.Count</c>. The string reads "{0} of
    /// your games have fixes", but the raw count is every game with a lua added — so a library with 243
    /// added games advertised 243 fixes while the filtered grid showed a dozen. This mirrors exactly what
    /// <c>ApplyFilter</c> puts on screen when My games is on.
    /// </remarks>
    public string MyGamesHint
    {
        get
        {
            if (_installedAppIds.Count == 0) return Resources.Strings.Fixes_MyGames_NotInstalled;

            int withFixes = _allGames.Count(g =>
                long.TryParse(g.AppId, CultureInfo.InvariantCulture, out long id) && _installedAppIds.Contains(id));
            return string.Format(CultureInfo.CurrentCulture, Resources.Strings.Fixes_MyGames_Count, withFixes);
        }
    }

    partial void OnMyGamesOnlyChanged(bool value)
    {
        if (value)
        {
            SelectedTagId = null; // one filter at a time — turning "my games" on drops any tag
            foreach (var pill in Tags) pill.IsSelected = false;
        }
        ApplyFilter();
    }

    // ── Detail flyout ───────────────────────────────────────────────
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDetailOpen))]
    private FixGameCardVm? _selectedGame;

    public bool IsDetailOpen => SelectedGame is not null;
    public ObservableCollection<FixItemVm> Fixes { get; } = [];
    [ObservableProperty] private bool _isLoadingFixes;

    // Per-game tag filter (only meaningful when this game's fixes span multiple tags).
    private List<FixItemVm> _allFixes = [];
    public ObservableCollection<TagPillVm> FixTags { get; } = [];
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFixTags))]
    private string? _selectedFixTagId;
    public bool HasFixTags => FixTags.Count > 0;

    // Downloads are owned by the shared DownloadQueue; per-fix progress lives on FixItemVm. The page no
    // longer has an IsBusy gate, so several fixes can be queued without waiting for each other.

    // ── Load ─────────────────────────────────────────────────────────

    /// <summary>True while a LoadAsync is in flight — including the external-catalog merge
    /// phase, where <see cref="PagedListViewModel{T}.IsLoading"/> is already false so the
    /// grid can paint. Guards Refresh/second navigations from double-loading.</summary>
    private bool _loadInFlight;

    /// <summary>Upper bound for the keyed-provider catalog fetch that runs outside
    /// <see cref="Infrastructure.Network.DenuvoCatalogService"/> (same 15s policy as the
    /// catalog's own fetches — a dead provider must not hold the page).</summary>
    private static readonly TimeSpan ExternalFetchTimeout = TimeSpan.FromSeconds(15);

    /// <summary>Load the games list once per session.</summary>
    /// <param name="force">True to re-fetch even if already loaded (the Refresh button); otherwise the
    /// listing loads once per session.</param>
    public async Task LoadAsync(bool force = false)
    {
        if (_loadInFlight || (!force && _allGames.Count > 0)) return; // load once per session
        _loadInFlight = true;
        IsLoading = true;
        try
        {
            // The primary listing, the external catalogs and the local install scan are
            // independent — start them together so an unreachable provider costs its own
            // timeout instead of serializing ahead of (or behind) everything else.
            var listingsTask = _catalog is not null
                ? _catalog.GetListingsAsync()
                : api.GetDenuvoListingsAsync();
            var ryuuTask = _catalog?.GetRyuuGamesAsync();
            var dexTask = FetchDexGamesAsync();
            var installedTask = ScanInstalledAsync();

            // Catalog service = API first, last-good disk snapshot when the backend can't answer.
            // Falls back to the raw client in tests where no catalog is injected.
            var data = await listingsTask;
            if (data is null)
            {
                EmptyMessage = Resources.Strings.Fixes_Err_Load;
                return; // side tasks are fault-proof — they finish harmlessly in the background
            }

            // "My games" filter source: the same stplug-in scan the Manage page uses, so the toggle
            // shows only games the user actually added. Started above — it overlapped the fetches.
            _installedAppIds = await installedTask;
            ApplyPrimaryListing(data);

            ApplyFilter();
            // Progressive render: the primary listing is on screen — release the skeleton
            // before the external catalogs merge (a second ApplyFilter repaints the grid).
            // An empty primary keeps loading: externals may still fill the page.
            if (_allGames.Count > 0) IsLoading = false;

            // External keyed catalogs merged into the same grid: Ryuu's fixes.json is keyless and
            // disk-cached; ManifestDeX only lists when the user's key is configured. Games already
            // listed by lua.tools keep their row — the extra fixes join them inside the flyout.
            var ryuu = ryuuTask is null ? null : await ryuuTask;
            var dex = await dexTask;
            MergeExternalCatalogs(ryuu, dex);
            ApplyFilter();
            if (_allGames.Count == 0) EmptyMessage = Resources.Strings.Fixes_Empty_None;
        }
        catch
        {
            EmptyMessage = Resources.Strings.Fixes_Err_Load;
        }
        finally
        {
            IsLoading = false;
            Loaded = true; // gates the filter pills: they appear only once the listing settled
            _loadInFlight = false;
        }
    }

    /// <summary>Build the game grid + tag pills from the listing response and stamp the
    /// "in library" chips against the install scan awaited by the caller.</summary>
    private void ApplyPrimaryListing(DenuvoListingsResponse data)
    {
        _allGames = data.Games.Select(g => new FixGameCardVm(g)).ToList();
        Tags.Clear();
        foreach (var t in data.Tags) Tags.Add(new TagPillVm(t));

        OnPropertyChanged(nameof(MyGamesHint));

        // PAT-003: stamp the "in library" chip now that the installed set is known.
        foreach (var g in _allGames)
            g.IsInLibrary = long.TryParse(g.AppId, CultureInfo.InvariantCulture, out long id) && _installedAppIds.Contains(id);
    }

    /// <summary>The stplug-in install scan — file I/O kept off the UI thread. A locked or
    /// missing folder just means "no installed games", never a failed listing.</summary>
    private async Task<HashSet<long>> ScanInstalledAsync()
    {
        if (steam.StPlugInDir is not { } dir) return [];
        try
        {
            return await Task.Run(() => LuaInstaller.EnumerateInstalled(dir).Select(i => i.AppId).ToHashSet());
        }
        catch { return []; }
    }

    /// <summary>ManifestDeX catalog fetch — only when the user configured a key. Bounded by
    /// <see cref="ExternalFetchTimeout"/> and failure-proof: a keyed provider must never
    /// blank the primary listing (its ApiException used to escape "null on any failure").</summary>
    private async Task<IReadOnlyList<RyuuFixGame>?> FetchDexGamesAsync()
    {
        if (_manifestDex is null || settings.KeyFor(ManifestDexService.KeyId) is not { } key)
            return null;
        using var timeout = new CancellationTokenSource(ExternalFetchTimeout);
        try { return await _manifestDex.GetFixGamesAsync(key, timeout.Token); }
        catch { return null; }
    }

    /// appid → synthesized fix rows for keyed providers (Ryuu's keyless catalog + ManifestDeX
    /// keyed lists). Rebuilt on every listing load; consumed by OpenGameAsync.
    private readonly Dictionary<long, List<(string Source, RyuuFixEntry Entry)>> _externalFixes = new();

    /// <summary>Merge the fetched external catalogs into the just-built game grid.
    /// Ryuu is keyless (disk-cached); ManifestDeX only lists when the user has a key configured.
    /// Games lua.tools already lists keep their row — the external fixes join inside the flyout.</summary>
    private void MergeExternalCatalogs(
        IReadOnlyList<RyuuFixGame>? ryuu,
        IReadOnlyList<RyuuFixGame>? dex)
    {
        _externalFixes.Clear();
        var listed = _allGames.Select(g => g.AppId).ToHashSet(StringComparer.Ordinal);
        var knownTags = Tags.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);

        Merge(ryuu, "ryuu");
        Merge(dex, "manifestdex");

        void Merge(IReadOnlyList<RyuuFixGame>? games, string source)
        {
            if (games is null) return;
            foreach (var g in games)
            {
                foreach (var e in g.Fixes)
                {
                    if (!_externalFixes.TryGetValue(g.AppId, out var list))
                        _externalFixes[g.AppId] = list = new();
                    list.Add((source, e));
                }
                string appIdStr = g.AppId.ToString(CultureInfo.InvariantCulture);
                if (listed.Add(appIdStr))
                {
                    var listing = RyuuFixCatalog.ToListing(g);
                    _allGames.Add(new FixGameCardVm(listing));
                    foreach (var t in listing.Tags.Where(t => knownTags.Add(t.Id)))
                        Tags.Add(new TagPillVm(t));
                }
            }
        }
    }

    /// <summary>RES-004: the Denuvo listing lives on the lua.tools backend — it needs
    /// <see cref="ConnectivityStatus.Online"/>, not just "not offline".
    /// A null seam (tests) means "don't gate".</summary>
    public bool IsBackendReachable => _net.BackendReachable;

    /// <summary>RES-004: hint over the listing area while the backend can't be reached.</summary>
    public string? ListingOfflineHint => IsBackendReachable ? null : Resources.Strings.Fixes_OfflineHint;

    [RelayCommand(CanExecute = nameof(IsBackendReachable))]
    private Task RefreshAsync() => RefreshWithCooldownAsync(async () =>
    {
        if (_loadInFlight) return; // a load/merge is already running — don't toast a no-op
        if (SearchText.Length > 0) SearchText = ""; // reset filter → full list visible
        if (SelectedTagId is not null) SelectTag(SelectedTagId); // clear active tag (toggles off)
        if (MyGamesOnly) MyGamesOnly = false; // ditto for the "my games" filter
        await LoadAsync(force: true);
        toast.Show(Resources.Strings.Fixes_Toast_Refreshed_Title,
            string.Format(CultureInfo.CurrentCulture, Resources.Strings.Fixes_Toast_Refreshed_Body, _allGames.Count));
    });

    [RelayCommand]
    private void SelectTag(string? tagId)
    {
        SelectedTagId = string.Equals(SelectedTagId, tagId) ? null : tagId; // toggle off when re-clicked
        if (MyGamesOnly) MyGamesOnly = false; // one filter at a time — picking a tag drops "my games"
        foreach (var pill in Tags) pill.IsSelected = string.Equals(pill.Id, SelectedTagId);
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        string q = SearchText.Trim();
        IEnumerable<FixGameCardVm> shown = _allGames;
        if (SelectedTagId is { } tag) shown = shown.Where(g => g.TagIds.Contains(tag, StringComparer.Ordinal));
        if (MyGamesOnly) shown = shown.Where(g => long.TryParse(g.AppId, CultureInfo.InvariantCulture, out long id) && _installedAppIds.Contains(id));
        if (q.Length > 0) shown = shown.Where(g => g.Matches(q));

        // Hand the filtered list to the base: it slices the visible page and (via OnPageSliced) warms
        // that page's covers.
        SetFiltered(shown);
    }

    // ── Detail flyout ───────────────────────────────────────────────

    /// <summary>
    /// Open the detail flyout for a specific game by its Steam AppId. Loads the listing if needed,
    /// finds the game card, and opens its fix detail (the flyout makes its own per-appid API call).
    /// Used by the luatools://fix/ protocol handler.
    /// </summary>
    public async Task OpenForAppIdAsync(long appId)
    {
        if (_allGames.Count == 0)
            await LoadAsync();

        var game = _allGames.FirstOrDefault(g => string.Equals(g.AppId, appId.ToString(CultureInfo.InvariantCulture)));
        if (game is null) return;

        SearchText = "";
        SelectedTagId = null;
        ApplyFilter();

        await OpenGameAsync(game);
    }

    [RelayCommand]
    private void CopyAppId(FixGameCardVm game)
    {
        if (!Services.Platform.ClipboardHelper.CopyToClipboard(game.AppId))
            toast.Show(Resources.Strings.Common_CopyAppId, Resources.Strings.Err_ClipboardBusy, error: true);
    }

    /// <summary>
    /// Open the game's Steam install folder — where <c>ApplyDenuvoFix</c> extracts a fix to.
    /// </summary>
    /// <remarks>
    /// Resolved on click, not bound to a property: <c>GetInstallDir</c> walks libraryfolders.vdf and the
    /// appmanifest files, which is far too much work to repeat for every card in a grid on every render.
    /// The cost of that is the action being offered for games that aren't installed, so it reports the
    /// same "game not found" toast the fix flow already uses rather than failing silently.
    /// </remarks>
    [RelayCommand]
    private void ShowInFolder(FixGameCardVm game)
    {
        string? dir = long.TryParse(game.AppId, CultureInfo.InvariantCulture, out long appId) ? library.GetInstallDir(appId) : null;
        if (SteamService.ShowInExplorer(dir)) return;

        toast.Show(Resources.Strings.Fixes_Toast_GameNotFound,
            string.Format(Resources.Strings.Fixes_Toast_GameNotFound_Body, game.Name), error: true);
    }

    [RelayCommand(CanExecute = nameof(IsBackendReachable))]
    private async Task OpenGameAsync(FixGameCardVm game)
    {
        SelectedGame = game;
        _ = game.EnsureCoverAsync(covers); // ensure the flyout header image is cached too
        Fixes.Clear();
        _allFixes = [];
        FixTags.Clear();
        SelectedFixTagId = null;
        IsLoadingFixes = true;
        try
        {
            var data = _catalog is not null
                ? await _catalog.GetFixesAsync(game.AppId)
                : await api.GetDenuvoFixesAsync(game.AppId);
            // PERF-003: a slower fetch for a previously-opened game must not overwrite the
            // flyout the user has already moved on to.
            if (!ReferenceEquals(SelectedGame, game)) return;
            if (data is not null || _externalFixes.Count > 0)
            {
                _allFixes = data?.Fixes.Select(f => new FixItemVm(f)).ToList() ?? [];

                // Keyed-provider rows for this appid — appended even when the backend is down
                // (their catalog is a separate service). Locked when the provider key isn't set.
                if (long.TryParse(game.AppId, CultureInfo.InvariantCulture, out long extAppId)
                    && _externalFixes.TryGetValue(extAppId, out var ext))
                {
                    foreach (var (src, e) in ext)
                        _allFixes.Add(new FixItemVm(RyuuFixCatalog.ToFix(e), src, e.Href,
                            keyAvailable: settings.KeyFor(src) is not null));
                }

                string? installDir = await ResolveInstallDirForFixesAsync(game);

                if (long.TryParse(game.AppId, CultureInfo.InvariantCulture, out long infoAppId))
                    GameInfo?.Load(infoAppId, game.Name, installDir);
                foreach (var f in _allFixes)
                {
                    f.GameInstalled = installDir is not null;
                    // Whether this specific fix has been applied (its revert record on disk).
                    f.IsApplied = installDir is not null
                        && _fs.FileExists(ManifestJobFactory.GetFixRecordPath(installDir, f.Id));
                }

                // Build the per-game filter pills from the distinct tags across this game's fixes.
                // But only when there's more than one (a single tag is no filter).
                var distinct = _allFixes.SelectMany(f => f.Tags)
                    .GroupBy(t => t.Id, StringComparer.Ordinal).Select(g => g.First())
                    .OrderBy(t => t.Name, StringComparer.CurrentCulture).ToList();
                if (distinct.Count > 1)
                    foreach (var t in distinct) FixTags.Add(new TagPillVm(t));

                OnPropertyChanged(nameof(HasFixTags));
                ApplyFixFilter();
            }
        }
        catch { /* leave empty. Flyout shows "no fixes" */ }
        finally { IsLoadingFixes = false; }
    }

    /// <summary>
    /// Resolve the install folder for fix rows. GetInstallDir stays manifest-strict: files existing
    /// without an appmanifest are a broken install state to repair, not proof that Steam considers
    /// the game installed. A failed repair preserves the previous "not installed" behavior.
    /// </summary>
    private async Task<string?> ResolveInstallDirForFixesAsync(FixGameCardVm game)
    {
        if (!long.TryParse(game.AppId, CultureInfo.InvariantCulture, out long appId)) return null;
        string? installDir = await Task.Run(() => library.GetInstallDir(appId));
        if (installDir is not null || _installRepair is null) return installDir;

        var repaired = await _installRepair.RepairAsync(appId);
        if (!repaired.Repaired) return null;
        toast.Show(Resources.Strings.Fixes_Toast_Installed,
            string.Format(CultureInfo.CurrentCulture, Resources.Strings.Fixes_Toast_Installed_Body, game.Name));
        return repaired.InstallDir;
    }

    [RelayCommand]
    private void SelectFixTag(string? tagId)
    {
        SelectedFixTagId = string.Equals(SelectedFixTagId, tagId) ? null : tagId;
        foreach (var pill in FixTags) pill.IsSelected = string.Equals(pill.Id, SelectedFixTagId);
        ApplyFixFilter();
    }

    private void ApplyFixFilter()
    {
        IEnumerable<FixItemVm> shown = _allFixes;
        if (SelectedFixTagId is { } tag) shown = shown.Where(f => f.Tags.Any(t => string.Equals(t.Id, tag)));
        Fixes.Clear();
        foreach (var f in shown) Fixes.Add(f);
    }

    [RelayCommand]
    private void CloseDetail() => SelectedGame = null;

    // ── Downloads ────────────────────────────────────────────────────

    [RelayCommand]
    private Task DownloadManifestAsync(FixItemVm fix) => RunDownloadAsync(fix, "manifest");

    [RelayCommand]
    private Task DownloadFixAsync(FixItemVm fix) => RunDownloadAsync(fix, "fix");

    /// <summary>
    /// Manual fix import — the user picks a fix zip downloaded anywhere (Ryuu's fixes catalog, a
    /// mirror, cs.rin) and the same apply pipeline (backup + record + revert) runs it. Guests
    /// included: no backend is touched at all.
    /// </summary>
    [RelayCommand]
    private void ImportFix()
    {
        if (SelectedGame is not { } game) return;
        if (!long.TryParse(game.AppId, CultureInfo.InvariantCulture, out long appId)) return;
        if (library.GetInstallDir(appId) is null)
        {
            toast.Show(Resources.Strings.Fixes_Toast_GameNotFound,
                string.Format(Resources.Strings.Fixes_Toast_GameNotFound_Body, game.Name), error: true);
            return;
        }
        var path = _dialogs?.PickOpenFile(Resources.Strings.Fixes_Import_Title,
            Resources.Strings.Fixes_Import_Filter);
        if (path is null) return;
#pragma warning disable IDISP004 // returned DownloadItem is queue-owned and disposed by the queue
        queue.Enqueue(jobs.CreateFixImportJob(path, appId, game.Name,
            Resources.Strings.Fixes_Import_SubTitle));
#pragma warning restore IDISP004
    }

    /// <summary>Confirm, then revert an applied fix back to its original files.</summary>
    [RelayCommand]
    private void RevertFix(FixItemVm fix)
    {
        if (SelectedGame is not { } game) return;
        _pendingRevert = (fix, game);
        ConfirmRevertTitle = string.Format(Resources.Strings.Fixes_Revert_Confirm_Title, game.Name);
        ConfirmRevertBody = string.Format(Resources.Strings.Fixes_Revert_Confirm_Body, game.Name);
        IsConfirmingRevert = true;
    }

    [RelayCommand]
    private void CancelRevertConfirm()
    {
        IsConfirmingRevert = false;
        _pendingRevert = null;
    }

    [RelayCommand]
    private async Task ConfirmRevertAsync()
    {
        IsConfirmingRevert = false;
        var pending = _pendingRevert;
        _pendingRevert = null;
        if (pending is not (var fix, var game)) return;
        if (!long.TryParse(game.AppId, CultureInfo.InvariantCulture, out long appId)) return;

        var result = await Task.Run(() => jobs.RevertDenuvoFix(appId, fix.Id, game.Name));

        // RevertDenuvoFix owns every revert toast (done / partial / conflict / not-found / no-record).
        // Showing another one here meant a failed revert fired two toasts for one action.
        if (result.Ok) fix.IsApplied = false;
    }

    private (FixItemVm Fix, FixGameCardVm Game)? _pendingRevert;
    [ObservableProperty] private bool _isConfirmingRevert;
    [ObservableProperty] private string _confirmRevertTitle = "";
    [ObservableProperty] private string _confirmRevertBody = "";

    /// <summary>
    /// Queue one slot of a fix. The download, install and result toast all happen in the shared queue,
    /// so this returns as soon as the item is enqueued.
    /// </summary>
    private async Task RunDownloadAsync(FixItemVm fix, string slot)
    {
        // Sign-in is confined to the backend "fix" slot — the only payload that still lives
        // exclusively in lua.tools' private R2. Keyed-source rows (Ryuu, ManifestDeX) spend the
        // user's own provider quota, and the "manifest" slot is the game's ordinary manifest,
        // which pack sources and ManiLuaHub serve keylessly.
        if (fix.Source is null
            && string.Equals(slot, "fix", StringComparison.Ordinal)
            && await PromptSignInIfGuestAsync(Resources.Strings.Fixes_SignIn)) return;
        if (SelectedGame is not { } game) return;
        if (!long.TryParse(game.AppId, CultureInfo.InvariantCulture, out long appId)) return;

        // The Fix button is disabled for uninstalled games, but the flyout's snapshot can be stale by
        // now (and nothing stops a programmatic caller). Cheap local check, so do it before queueing
        // rather than after paying for a download.
        if (string.Equals(slot, "fix") && library.GetInstallDir(appId) is null)
        {
            toast.Show(Resources.Strings.Fixes_Toast_GameNotFound,
                string.Format(Resources.Strings.Fixes_Toast_GameNotFound_Body, game.Name), error: true);
            return;
        }

        // Keyed-source rows dispatch to their own jobs — the R2 slot never sees them. Their href
        // carries what the provider needs: Ryuu a real catalog href, ManifestDeX a
        // "manifestdex:{kind}:{appid}" pseudo-href (the real link is minted at fetch time).
        if (fix.Source is { } provider && fix.Href is { } href)
        {
            var keyedJob = provider switch
            {
                "ryuu" => jobs.CreateRyuuFixJob(href, fix.Id, appId, game.Name, fix.Title,
                    OnFixFinished(fix, slot)),
                "manifestdex" => jobs.CreateManifestDexJob(DexKind(href), fix.Id, appId, game.Name,
                    fix.Title, OnFixFinished(fix, slot)),
                _ => null,
            };
            if (keyedJob is not null) fix.FixItem = queue.Enqueue(keyedJob);
            return;
        }

        string fallback = string.Equals(slot, "manifest")
            ? fix.ManifestFilename ?? $"{game.AppId}.zip"
            : fix.FixFilename ?? $"{game.AppId}_fix.zip";

        var job = jobs.CreateDenuvoJob(fix.Id, slot, fallback, appId, game.Name, fix.Title,
            onFinished: OnFixFinished(fix, slot));

        var item = queue.Enqueue(job);
        if (string.Equals(slot, "manifest")) fix.ManifestItem = item;
        else fix.FixItem = item;
    }

    /// <summary>Shared finished-handler for every fix job (backend or keyed): the factory toasts
    /// success and install failures; this covers downloads that failed before install and flips
    /// IsApplied so Revert unlocks without reopening the flyout.</summary>
    private Action<DownloadItem, JobResult?> OnFixFinished(FixItemVm fix, string slot) => (item, result) =>
    {
        if (result is null && item.Status == DownloadStatus.Failed)
        {
            toast.ShowError(Resources.Strings.Fixes_Toast_DownloadFailed,
                Resources.Strings.Fixes_Toast_DownloadFailed_Body, item.Message);
            return;
        }

        if (string.Equals(slot, "fix") && result?.Ok == true) fix.IsApplied = true;
    };

    /// <summary>The kind segment of a ManifestDeX pseudo-href ("manifestdex:{kind}:{appid}").</summary>
    private static string DexKind(string href)
    {
        var parts = href.Split(':');
        return parts.Length >= 2 ? parts[1] : "bypass";
    }

    private async Task<bool> PromptSignInIfGuestAsync(string message)
    {
        if (!auth.IsGuest) return false;
        toast.Show(Resources.Strings.Fixes_SignInRequired, message);
        if (RequestSignIn is not null) await RequestSignIn();
        return true;
    }
}
