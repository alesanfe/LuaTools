using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LuaTools.Presentation.Services;
using LuaTools.Domain;
using LuaTools.Application.Abstractions;
using LuaTools.Domain.Downloads;

using System.Globalization;
namespace LuaTools.Presentation.ViewModels;

public sealed partial class ManageViewModel : PagedListViewModel<LuaTileViewModel>, IDisposable
{
    private readonly SteamService _steam;
    private readonly SteamAppListCache _appList;
    private readonly SteamAppInfoCache _appInfo;
    private readonly CoverCache _covers;
    private readonly ToastService _toast;
    private readonly SettingsService _settings;
    private readonly LuaTools.Application.Abstractions.IDialogService _dialogs;
    private readonly LuaTools.Application.Abstractions.IUiMarshaller _ui;
    private readonly SteamlessService _steamless;
    private readonly Infrastructure.Processes.EmulatorService? _emulator;
    private readonly Infrastructure.Goldberg.GoldbergSchemaImporter? _schemaImporter;
    private readonly LuaTools.Application.Abstractions.IFileSystem _fs;

    private List<LuaTileViewModel> _all = [];
    private CancellationTokenSource? _prefetchCts;

    /// <summary>Set by App so "Update" can navigate to the Add page pre-seeded with the appid.</summary>
    public Action<long>? NavigateToAdd { get; set; }

    /// <summary>Set by App so "Manage Build" can open this game on the Builds page.</summary>
    public Action<long>? NavigateToBuilds { get; set; }

    // Paging (Items/PageSize/CurrentPage/…), the filtered slice, refresh cooldown, IsLoading/EmptyMessage
    // and the empty-state gating all live in PagedListViewModel<LuaTileViewModel>.

    [ObservableProperty] private string _searchText = "";

    // ── Filters & sort (Manage page) ─────────────────────────────────
    [ObservableProperty] private bool _isFilterPanelOpen;

    // "Any" sentinel = no filter for that category.
    public const string AnyOption = "Any";

    // Dropdown option lists. Seeded with "Any" so the default shows before library details load
    // (PopulateFilterOptions re-adds the real values, keeping "Any" first).
    public ObservableCollection<string> TypeOptions { get; } = [AnyOption];
    public ObservableCollection<string> GenreOptions { get; } = [AnyOption];
    public ObservableCollection<string> YearOptions { get; } = [AnyOption];
    public ObservableCollection<string> PriceOptions { get; } = [AnyOption, "Free", "Paid"];
    // Static like Price: stored VALUES stay English (localized for display via FilterOptionDisplayConverter).
    public ObservableCollection<string> ContentOptions { get; } = [AnyOption, "Hide adult", "Adult only"];
    public ObservableCollection<string> SortOptions { get; } =
        ["Recently added", "Name (A–Z)", "Release date (newest)", "Metacritic", "Most reviewed"];

    [ObservableProperty][NotifyPropertyChangedFor(nameof(HasActiveFilters))] private string _selectedType = AnyOption;
    [ObservableProperty][NotifyPropertyChangedFor(nameof(HasActiveFilters))] private string _selectedGenre = AnyOption;
    [ObservableProperty][NotifyPropertyChangedFor(nameof(HasActiveFilters))] private string _selectedYear = AnyOption;
    [ObservableProperty][NotifyPropertyChangedFor(nameof(HasActiveFilters))] private string _selectedPrice = AnyOption;
    [ObservableProperty][NotifyPropertyChangedFor(nameof(HasActiveFilters))] private string _selectedContent = AnyOption;
    [ObservableProperty] private string _selectedSort = "Recently added";

    // Pagination (PageSizeOptions/SelectedPageSize/CurrentPage/PageNumbers/Prev-Next-GoToPage/…) is
    // inherited from PagedListViewModel<LuaTileViewModel>; page size persists via SavePageSizeSetting below.
    protected override void SavePageSizeSetting(int size) => _settings.ManagePageSize = size;

    public bool HasActiveFilters =>
        !string.Equals(SelectedType, AnyOption) || !string.Equals(SelectedGenre, AnyOption) || !string.Equals(SelectedYear, AnyOption) ||
        !string.Equals(SelectedPrice, AnyOption) || !string.Equals(SelectedContent, AnyOption);

    // How many library apps still lack cached details while a filter is active (can't be filtered yet).
    // The text updates as the count ticks down. HasPendingDetails (which drives the spinner's
    // Visibility) is a SEPARATE bool that only flips at the 0/non-0 boundary, so a count change
    // doesn't re-fire the visibility binding and restart the ProgressRing animation.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FilterPendingText))]
    private int _pendingDetailsCount;

    [ObservableProperty] private bool _hasPendingDetails;

    partial void OnPendingDetailsCountChanged(int value) => HasPendingDetails = value > 0;

    public string FilterPendingText =>
        string.Format(CultureInfo.CurrentCulture, Resources.Strings.Manage_FetchingDetails, PendingDetailsCount);

    partial void OnSelectedTypeChanged(string value) => ApplyFilter();
    partial void OnSelectedGenreChanged(string value) => ApplyFilter();
    partial void OnSelectedYearChanged(string value) => ApplyFilter();
    partial void OnSelectedPriceChanged(string value) => ApplyFilter();
    partial void OnSelectedContentChanged(string value) => ApplyFilter();
    partial void OnSelectedSortChanged(string value) => ApplyFilter();

    // IsLoading, EmptyMessage and the HasItems/ShowItems/IsEmpty gating are inherited from the base.

    // ── Detail flyout ───────────────────────────────────────────────
    // The depot/DLC breakdown that used to live here now belongs to the Builds page (BuildsViewModel),
    // where it can also show manifest pins per build. This flyout is cover + title + actions only.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDetailOpen))]
    private LuaTileViewModel? _selectedTile;

    public bool IsDetailOpen => SelectedTile is not null;

    // ── Multi-select ────────────────────────────────────────────────
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSelecting))]
    [NotifyPropertyChangedFor(nameof(SelectionLabel))]
    private int _selectedCount;

    public bool IsSelecting => SelectedCount > 0;
    public string SelectionLabel => string.Format(CultureInfo.CurrentCulture, Resources.Strings.Manage_SelectionLabel, SelectedCount);

    public ManageViewModel(SteamService steam, SteamAppListCache appList, SteamAppInfoCache appInfo,
        CoverCache covers, ToastService toast, SettingsService settings,
        SteamlessService steamless,
        LuaTools.Application.Abstractions.IDialogService dialogs,
        LuaTools.Application.Abstractions.IUiMarshaller? ui = null,
        LuaTools.Application.Abstractions.IFileSystem? fs = null,
        Infrastructure.Processes.EmulatorService? emulator = null,
        Infrastructure.Goldberg.GoldbergSchemaImporter? schemaImporter = null)
    {
        _ui = ui ?? new Services.Platform.WpfUiMarshaller();
        _fs = fs ?? LuaTools.Infrastructure.FileSystem.PhysicalFileSystem.Instance;
        _steam = steam;
        _appList = appList;
        _appInfo = appInfo;
        _covers = covers;
        _toast = toast;
        _settings = settings;
        _dialogs = dialogs;
        _steamless = steamless;
        _emulator = emulator;
        _schemaImporter = schemaImporter;
        InitPageSize(settings.ManagePageSize);
    }

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    /// <summary>Called by the view as a tile scrolls into view. Resolves its cover (cached after).</summary>
    public void ResolveTile(LuaTileViewModel tile) => _ = tile.EnsureResolvedAsync(_appInfo, _covers);

    /// <summary>
    /// Open a game's detail flyout by appid (Home "recently added" / Add page "Reveal"). Re-scans if
    /// the tile isn't found. The library may be stale (e.g. the game was removed then re-added, or
    /// this VM hasn't loaded yet). If it's genuinely gone, tell the user instead of failing silently.
    /// </summary>
    public async Task OpenDetailForAppIdAsync(long appId)
    {
        var tile = _all.FirstOrDefault(t => t.AppId == appId);
        if (tile is null)
        {
            await LoadAsync();
            tile = _all.FirstOrDefault(t => t.AppId == appId);
        }

        if (tile is not null) await OpenDetailAsync(tile);
        else _toast.Show(Resources.Strings.Manage_Toast_NotFound_Title, Resources.Strings.Manage_Toast_NotFound_Body, error: true);
    }

    // ── Tile actions ────────────────────────────────────────────────

    /// <summary>Blurb + studio + genres for the open flyout, read from the cached appdetails blob.
    /// Null when this game has no details cached (the section collapses).</summary>
    [ObservableProperty] private AppOverview? _overview;

    /// <summary>Open the detail flyout for a tile (cover, title, game info, actions).</summary>
    [RelayCommand]
    private async Task OpenDetailAsync(LuaTileViewModel tile)
    {
        SelectedTile = tile;
        Overview = _appInfo.GetOverview(tile.AppId); // instant when the blob is already on disk

        // The flyout binds its cover to SelectedTile.Cover. When opened from outside Manage
        // (Home → game detail) the tile was never rendered/scrolled into view, so its cover
        // was never resolved and the pullout image is blank. Ensure it here (idempotent).
        await tile.EnsureResolvedAsync(_appInfo, _covers);

        // No cached blob yet (the background backfill hasn't reached this game). Fetch it at
        // interactive priority, then fill the section in. Re-checked afterwards because the user can
        // close the flyout or switch games while that request is in flight.
        if (Overview is null && await _appInfo.EnsureFullDetailsAsync(tile.AppId, CancellationToken.None) && SelectedTile == tile)
            Overview = _appInfo.GetOverview(tile.AppId);
    }

    [RelayCommand]
    private void CloseDetail()
    {
        SelectedTile = null;
        Overview = null;
    }

    /// <summary>Open this game on the Builds page (switch build, inspect depots/manifests, edit).</summary>
    [RelayCommand]
    private void ManageBuild(LuaTileViewModel tile) => NavigateToBuilds?.Invoke(tile.AppId);

    /// <summary>Set by App. Opens the launch-option editor for a game (appid, name).</summary>
    public Action<long, string>? OpenLaunchOptions { get; set; }

    /// <summary>Edit this game's Steam launch options (the entries behind the Play button).</summary>
    [RelayCommand]
    private void EditLaunchOptions(LuaTileViewModel tile) => OpenLaunchOptions?.Invoke(tile.AppId, tile.Name);

    [RelayCommand]
    private static void OpenStorePage(LuaTileViewModel tile) =>
        SteamService.OpenUrl($"steam://store/{tile.AppId}");

    [RelayCommand]
    private static void OpenInSteam(LuaTileViewModel tile) =>
        SteamService.OpenUrl($"steam://nav/games/details/{tile.AppId}");

    [RelayCommand]
    private static void RevealFile(LuaTileViewModel tile) =>
        SteamService.RevealInExplorer(tile.FilePath);

    [RelayCommand]
    private void CopyAppId(LuaTileViewModel tile)
    {
        if (!Services.Platform.ClipboardHelper.CopyToClipboard(tile.AppId.ToString(CultureInfo.InvariantCulture)))
            _toast.Show(Resources.Strings.Common_CopyAppId, Resources.Strings.Err_ClipboardBusy, error: true);
    }

    [RelayCommand]
    private void Update(LuaTileViewModel tile) => NavigateToAdd?.Invoke(tile.AppId);

    /// <summary>MAN-001: drop the cached cover file + no-cover memory and re-resolve it.
    /// Useful when a cover landed on Steam after the game was first shown.</summary>
    [RelayCommand]
    private async Task RefreshCoverAsync(LuaTileViewModel tile)
    {
        _covers.Invalidate(tile.AppId);
        tile.ResetCover();
        await tile.EnsureResolvedAsync(_appInfo, _covers);
    }

    /// <summary>MAN-001: pick a local image and use it as this game's cover (manual cover).</summary>
    [RelayCommand]
    private async Task ChooseCoverAsync(LuaTileViewModel tile)
    {
        string? path = _dialogs.PickOpenFile(Resources.Strings.Manage_ChooseCover_Title,
            Resources.Strings.Manage_ChooseCover_Filter);
        if (path is null) return;
        try
        {
            _covers.SetCustom(tile.AppId, path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _toast.ShowError(Resources.Strings.Manage_ChooseCover_Title, ex.Message);
            return;
        }
        tile.ResetCover();
        await tile.EnsureResolvedAsync(_appInfo, _covers);
    }

    // ── Steamless: remove SteamStub DRM ──────────────────────────────
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NotBusy))]
    private bool _isBusy;
    public bool NotBusy => !IsBusy;

    [ObservableProperty] private double _progress;
    [ObservableProperty] private bool _isProgressIndeterminate;

    // UI-0802: contextual loading — phase text under the ring, a "still working" notice
    // after 15 s, and a retry action in the empty state when the scan throws.
    private readonly DebounceGate _stallGate = new();
    [ObservableProperty] private string? _loadingPhase;
    [ObservableProperty] private bool _loadingStalled;
    [ObservableProperty] private string? _emptyActionText;

    /// <summary>Download Steamless (once) and strip SteamStub DRM from this game's executable(s).</summary>
    [RelayCommand]
    private async Task RemoveDrmAsync(LuaTileViewModel? tile)
    {
        if (tile is null || IsBusy) return;

        if (!await _dialogs.ConfirmAsync(
                Resources.Strings.Manage_Steamless_Confirm_Title,
                Resources.Strings.Manage_Steamless_Confirm_Body,
                Resources.Strings.Dialog_Yes, Resources.Strings.Dialog_No,
                isDestructive: true, CancellationToken.None))
            return;

        IsBusy = true;
        IsProgressIndeterminate = true;
        Progress = 0;
        var prog = new Progress<double?>(p =>
        {
            IsProgressIndeterminate = p is null;
            if (p is not null) Progress = p.Value * 100;
        });

        try
        {
            var result = await _steamless.PatchGameAsync(tile.AppId, prog, CancellationToken.None);
            if (result.Failed)
            {
                string msg = result.Error switch
                {
                    "no-install" => Resources.Strings.Manage_Steamless_NoInstall,
                    "no-exe" => Resources.Strings.Manage_Steamless_NoInstall,
                    _ => string.Format(Resources.Strings.Manage_Steamless_Failed, ""),
                };
                _toast.ShowError(Resources.Strings.Manage_Action_RemoveDrm, msg, result.Error);
            }
            else
            {
                _toast.Show(Resources.Strings.Manage_Action_RemoveDrm,
                    string.Format(CultureInfo.CurrentCulture, Resources.Strings.Manage_Toast_Steamless_Done, result.Patched, result.Unchanged));
            }
        }
        catch (Exception ex)
        {
            _toast.ShowError(Resources.Strings.Manage_Action_RemoveDrm,
                string.Format(Resources.Strings.Manage_Steamless_Failed, ex.Message), ex.Message);
        }
        finally
        {
            IsBusy = false;
            IsProgressIndeterminate = false;
        }
    }

    /// <summary>Deploy the Goldberg emulator: swap the game's steam_api DLLs for the emu builds
    /// (originals kept as .bak) so it launches without Steam — LAN/single-player path.</summary>
    [RelayCommand]
    private async Task ApplyEmulatorAsync(LuaTileViewModel? tile)
    {
        if (tile is null || IsBusy || _emulator is null) return;

        if (!await _dialogs.ConfirmAsync(
                Resources.Strings.Manage_Emulator_Confirm_Title,
                Resources.Strings.Manage_Emulator_Confirm_Body,
                Resources.Strings.Dialog_Yes, Resources.Strings.Dialog_No,
                isDestructive: true, CancellationToken.None))
            return;

        IsBusy = true;
        IsProgressIndeterminate = true;
        Progress = 0;
        var prog = new Progress<double?>(p =>
        {
            IsProgressIndeterminate = p is null;
            if (p is not null) Progress = p.Value * 100;
        });

        try
        {
            var result = await _emulator.ApplyAsync(tile.AppId, prog, CancellationToken.None);
            if (result.Failed)
            {
                string msg = result.Error switch
                {
                    "no-install" => Resources.Strings.Manage_Steamless_NoInstall,
                    "tool" => Resources.Strings.Manage_Emulator_NoTool,
                    _ => string.Format(Resources.Strings.Manage_Emulator_Failed, ""),
                };
                _toast.ShowError(Resources.Strings.Manage_Action_Emulator, msg, result.Error);
            }
            else if (result.Total == 0)
            {
                _toast.Show(Resources.Strings.Manage_Action_Emulator,
                    Resources.Strings.Manage_Emulator_NoTarget);
            }
            else
            {
                _toast.Show(Resources.Strings.Manage_Action_Emulator,
                    string.Format(CultureInfo.CurrentCulture, Resources.Strings.Manage_Toast_Emulator_Done,
                        result.Patched, result.Skipped));
            }
        }
        catch (Exception ex)
        {
            _toast.ShowError(Resources.Strings.Manage_Action_Emulator,
                string.Format(Resources.Strings.Manage_Emulator_Failed, ex.Message), ex.Message);
        }
        finally
        {
            IsBusy = false;
            IsProgressIndeterminate = false;
        }
    }

    /// <summary>Pick a schema JSON and drop it where <see cref="Infrastructure.Goldberg.ManualSchemaProvider"/>
    /// looks — the next emulator apply picks it up with zero network. This is the discoverable path
    /// for games the Web API doesn't cover (or users without a steam-webapi key).</summary>
    [RelayCommand]
    private void ImportSchema(LuaTileViewModel? tile)
    {
        if (tile is null || _schemaImporter is null) return;
        var picked = _dialogs.PickOpenFile(
            Resources.Strings.Manage_ImportSchema_Title, "JSON files (*.json)|*.json");
        if (picked is null) return;

        switch (_schemaImporter.Import(tile.AppId, picked))
        {
            case Infrastructure.Goldberg.SchemaImportStatus.Imported:
                _toast.Show(Resources.Strings.Manage_Action_ImportSchema,
                    string.Format(CultureInfo.CurrentCulture,
                        Resources.Strings.Manage_Toast_Schema_Imported, tile.AppId));
                break;
            case Infrastructure.Goldberg.SchemaImportStatus.InvalidSchema:
                _toast.ShowError(Resources.Strings.Manage_Action_ImportSchema,
                    Resources.Strings.Manage_ImportSchema_Invalid, picked);
                break;
            default:
                _toast.ShowError(Resources.Strings.Manage_Action_ImportSchema,
                    Resources.Strings.Manage_ImportSchema_Unreadable, picked);
                break;
        }
    }

    /// <summary>Undo the emulator deploy: restore every steam_api*.dll.bak under the install
    /// dir so the game's real Steamworks DLLs are back. steam_appid.txt markers stay — inert.</summary>
    [RelayCommand]
    private async Task RevertEmulatorAsync(LuaTileViewModel? tile)
    {
        if (tile is null || IsBusy || _emulator is null) return;

        if (!await _dialogs.ConfirmAsync(
                Resources.Strings.Manage_Emulator_Revert_Title,
                Resources.Strings.Manage_Emulator_Revert_Body,
                Resources.Strings.Dialog_Yes, Resources.Strings.Dialog_No,
                isDestructive: true, CancellationToken.None))
            return;

        IsBusy = true;
        IsProgressIndeterminate = true;
        Progress = 0;

        try
        {
            var result = _emulator.Revert(tile.AppId);
            if (result.Failed)
            {
                string msg = string.Equals(result.Error, "no-install", StringComparison.Ordinal)
                    ? Resources.Strings.Manage_Steamless_NoInstall
                    : string.Format(Resources.Strings.Manage_Emulator_Failed, "");
                _toast.ShowError(Resources.Strings.Manage_Action_EmulatorRevert, msg, result.Error);
            }
            else if (result.Total == 0)
            {
                _toast.Show(Resources.Strings.Manage_Action_EmulatorRevert,
                    Resources.Strings.Manage_Toast_Emulator_RevertNone);
            }
            else
            {
                _toast.Show(Resources.Strings.Manage_Action_EmulatorRevert,
                    string.Format(CultureInfo.CurrentCulture, Resources.Strings.Manage_Toast_Emulator_Reverted,
                        result.Patched));
            }
        }
        catch (Exception ex)
        {
            _toast.ShowError(Resources.Strings.Manage_Action_EmulatorRevert,
                string.Format(Resources.Strings.Manage_Emulator_Failed, ex.Message), ex.Message);
        }
        finally
        {
            IsBusy = false;
            IsProgressIndeterminate = false;
        }
    }

    /// <summary>Confirm, then delete the &lt;appid&gt;.lua file and remove the tile from the grid.</summary>
    [RelayCommand]
    private async Task DeleteAsync(LuaTileViewModel tile)
    {
        if (!await _dialogs.ConfirmAsync(
                Resources.Strings.Manage_Delete_Title,
                string.Format(CultureInfo.CurrentCulture, Resources.Strings.Manage_Delete_Body, tile.Name, tile.AppId),
                Resources.Strings.Dialog_Yes, Resources.Strings.Dialog_No,
                isDestructive: true, CancellationToken.None))
            return;

        if (!await TryDeleteFileAsync(tile.FilePath, tile.Name)) return;
        RemoveTile(tile);
    }

    private void RecountSelection() => SelectedCount = _all.Count(t => t.IsSelected);

    [RelayCommand]
    private void ClearSelection()
    {
        foreach (var t in _all.Where(t => t.IsSelected)) t.IsSelected = false;
        SelectedCount = 0;
    }

    /// <summary>Delete all selected lua files after one confirm; offer a Steam restart afterwards.</summary>
    [RelayCommand]
    private async Task DeleteSelectedAsync()
    {
        var targets = _all.Where(t => t.IsSelected).ToList();
        if (targets.Count == 0) return;

        if (!await _dialogs.ConfirmAsync(
                Resources.Strings.Manage_DeleteMany_Title,
                string.Format(CultureInfo.CurrentCulture, Resources.Strings.Manage_DeleteMany_Body, targets.Count),
                Resources.Strings.Dialog_Yes, Resources.Strings.Dialog_No,
                isDestructive: true, CancellationToken.None))
            return;

        int failed = 0;
        foreach (var t in targets)
        {
            if (await TryDeleteFileAsync(t.FilePath, t.Name, silent: true))
            {
                t.SelectionChanged = null;
                _all.Remove(t);
                if (SelectedTile == t) CloseDetail();
            }
            else failed++;
        }
        // Rebuild the (filtered) grid in one pass: reliable refresh vs. per-item Tiles.Remove on the
        // virtualized panel, which didn't always visually update when filters were active.
        ApplyFilter();
        SelectedCount = _all.Count(t => t.IsSelected);

        if (failed > 0)
            await _dialogs.ShowWarningAsync(
                Resources.Strings.Manage_RemoveFailed_Title,
                string.Format(CultureInfo.CurrentCulture, Resources.Strings.Manage_RemoveFailed_Count, failed),
                CancellationToken.None);

        // No restart prompt: OST/BST watch config/stplug-in, so deleting a lua un-applies it live.
    }

    /// <summary>Delete one lua file; returns false (and warns, unless silent) on failure.</summary>
    private async Task<bool> TryDeleteFileAsync(string path, string name, bool silent = false)
    {
        try
        {
            if (_fs.FileExists(path)) _fs.DeleteFile(path);
            return true;
        }
        catch (Exception ex)
        {
            if (!silent)
                await _dialogs.ShowErrorAsync(Resources.Strings.Manage_RemoveFailed_Title,
                    string.Format(Resources.Strings.Manage_RemoveFailed_Named, name, ex.Message),
                    details: ex.ToString(), CancellationToken.None);
            return false;
        }
    }

    /// <summary>Remove a tile from the lists after its file is gone; update empty/detail state.</summary>
    private void RemoveTile(LuaTileViewModel tile)
    {
        tile.SelectionChanged = null;
        _all.Remove(tile);
        if (SelectedTile == tile) CloseDetail();
        ApplyFilter(); // rebuild the (filtered) grid in one pass. Reliable virtualized refresh
    }

    /// <summary>Scan config\stplug-in for &lt;appid&gt;.lua files. Called when the page is shown.</summary>
    public async Task LoadAsync()
    {
        if (IsLoading) return;
        IsLoading = true;
        LoadingStalled = false;
        EmptyActionText = null;
        var stall = _stallGate.Reset();
        _ = WatchStallAsync(stall);
        LoadingPhase = Resources.Strings.Manage_Loading_Scan;
        try
        {
            var dir = ScanDir();
            if (dir is null)
            {
                _all = [];
                ApplyFilter();
                return;
            }

            // Bulk game-name list (downloaded once, cached). Don't await it: a stale cache means a
            // ~10 MB download that would hold the whole scan. Tiles fall back to the lua-parsed
            // name / appdetails per visible tile, and names fill in as the list lands.
            LoadingPhase = Resources.Strings.Manage_LoadingGames;
            _ = _appList.EnsureLoadedAsync();
            var tiles = await BuildTilesAsync(dir);

            foreach (var t in tiles) t.SelectionChanged = RecountSelection;
            _all = tiles;
            SelectedCount = 0; // fresh scan clears any prior selection
            PopulateFilterOptions();
            ApplyFilter();
            if (_all.Count == 0) SetEmpty(Resources.Strings.Manage_Empty_NoLuas);

            StartCoverPrefetch(_all);
        }
        // EnsureLoadedAsync swallows its own network failures; what can really throw
        // here is the disk scan. Anything else still propagates, as before.
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                 or TaskCanceledException)
        {
            _all = [];
            ApplyFilter();
            SetEmpty(Resources.Strings.Manage_Loading_Failed);
            EmptyActionText = Resources.Strings.Common_Retry;
        }
        finally
        {
            _stallGate.Cancel();
            LoadingStalled = false;
            LoadingPhase = null;
            IsLoading = false;
        }
    }

    /// <summary>The stplug-in folder to scan; null (with the empty state already set) when
    /// there's no Steam path or no folder yet.</summary>
    private string? ScanDir()
    {
        string? steamPath = _steam.EffectivePath;
        if (steamPath is null)
        {
            SetEmpty(Resources.Strings.Manage_Empty_NoSteam);
            return null;
        }
        string dir = Path.Combine(steamPath, "config", "stplug-in");
        if (!_fs.DirectoryExists(dir))
        {
            SetEmpty(Resources.Strings.Manage_Empty_NoLuas);
            return null;
        }
        return dir;
    }

    /// <summary>Enumerate the folder into tiles (names resolved off the cached app list).</summary>
    private Task<List<LuaTileViewModel>> BuildTilesAsync(string dir) =>
        Task.Run(() =>
            LuaInstaller.EnumerateInstalled(dir) // shared scan rule (skips Steamtools.lua etc.)
                .Select(f =>
                {
                    var info = new FileInfo(f.Path);
                    string? name = _appList.GetName(f.AppId) ?? ParseLuaName(f.Path) ?? _appInfo.GetCached(f.AppId)?.Name;
                    bool placeholder = name is null;
                    // Base = when added to the folder; if edited since (LastWrite later), use that. Newer is more relevant.
                    var added = info.LastWriteTime > info.CreationTime ? info.LastWriteTime : info.CreationTime;
                    return new LuaTileViewModel(f.AppId, f.Path, added, name ?? string.Format(CultureInfo.CurrentCulture, Resources.Strings.Common_AppFallback, f.AppId), placeholder);
                })
                .OrderByDescending(t => t.AddedAt)
                .ToList(), CancellationToken.None);

    /// <summary>UI-0802: if the load is still going after 15 s, admit it under the ring —
    /// the first-run app-list download is the usual suspect.</summary>
    private async Task WatchStallAsync(CancellationTokenSource cts)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(15), cts.Token); }
        catch (OperationCanceledException) { return; }
        if (_stallGate.Owns(cts) && IsLoading) LoadingStalled = true;
    }

    /// <summary>UI-0802: empty-state action — re-run the scan.</summary>
    [RelayCommand]
    private Task RetryLoadAsync() => LoadAsync();

    /// <summary>
    /// Warm cover FILES for the whole library in the background (download only, no decode, no UI),
    /// so when you jump to any page it decodes instantly from disk.
    /// </summary>
    private void StartCoverPrefetch(IReadOnlyList<LuaTileViewModel> tiles)
    {
        _prefetchCts?.Cancel();
        _prefetchCts?.Dispose();
        var cts = _prefetchCts = new CancellationTokenSource();
        var appids = tiles.Select(t => t.AppId).ToList();
        _ = Task.Run(DoPrefetchAsync, cts.Token);

        async Task DoPrefetchAsync()
        {
            try
            {
                // 1. Priority: warm cover images + names for the whole library (CDN-first, fast).
                await Parallel.ForEachAsync(
                    appids,
                    new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = cts.Token },
                    async (appid, _) =>
                    {
                        try { await LuaTileViewModel.ResolveCoverFileAsync(appid, _appInfo, _covers); }
                        catch { /* one cover failing shouldn't stop the rest */ }
                    });

                // 2. Then: gently backfill full app-details (for filters) for any not yet cached.
                //    Trickles under the rate cap and yields to interactive lookups. As details arrive,
                //    refresh the dropdowns + pending count live (throttled, so we don't re-render per app).
                var lastUi = DateTime.MinValue;
                await _appInfo.BackfillFullDetailsAsync(appids, onProgress: () =>
                {
                    if (cts.Token.IsCancellationRequested) return;
                    if (DateTime.UtcNow - lastUi < TimeSpan.FromSeconds(2)) return;
                    lastUi = DateTime.UtcNow;
                    OnUi(() => { PopulateFilterOptions(); RefreshPendingCount(); });
                }, cts.Token);

                // Final refresh once backfill completes (dropdowns + counts + re-apply current filters).
                // resetPage:false so a user who's paged away isn't yanked back to page 1.
                if (!cts.Token.IsCancellationRequested)
                    OnUi(() => { PopulateFilterOptions(); ApplyFilter(resetPage: false); });
            }
            catch (OperationCanceledException) { /* superseded by a newer load */ }
        }
    }

    private void OnUi(Action action) => _ui.Post(action);

    [RelayCommand]
    private Task RefreshAsync() => RefreshWithCooldownAsync(async () =>
    {
        if (!string.IsNullOrEmpty(SearchText)) SearchText = ""; // reset filter → full library visible
        await LoadAsync();
        _toast.Show(Resources.Strings.Manage_Toast_Refreshed_Title, string.Format(CultureInfo.CurrentCulture, Resources.Strings.Manage_Toast_Refreshed_Body, _all.Count));
    });

    // IsEmpty is computed (in the base) from Items + IsLoading; this just sets the message for that state.
    private void SetEmpty(string message) => EmptyMessage = message;

    /// <summary>Recount library apps still missing details (drives the "fetching details" notice).</summary>
    private void RefreshPendingCount() =>
        PendingDetailsCount = _all.Count(t => _appInfo.GetFilterData(t.AppId) is null);

    /// <summary>Re-apply the current search/filter/sort and re-paginate.</summary>
    /// <param name="resetPage">True (default) for a user-initiated filter/search/sort/page-size change.
    /// Jump back to page 1. False for passive re-renders (backfill completing) so the user stays on
    /// their current page; the page is still clamped into range below.</param>
    private void ApplyFilter(bool resetPage = true)
    {
        string q = SearchText.Trim();
        bool filtersActive = HasActiveFilters;

        IEnumerable<LuaTileViewModel> result = _all;

        // Text search (name / appid).
        if (!string.IsNullOrEmpty(q)) result = result.Where(t => t.Matches(q));

        // Detail-based filters. A tile with no cached details yet can't be confirmed to match. Keep
        // it visible while details are still being fetched.
        result = result.Where(t =>
        {
            var data = _appInfo.GetFilterData(t.AppId);
            t.UpdateReleaseLabel(_appInfo);
            if (!filtersActive) return true;             // no filter → show everything
            if (data is null) return false;              // filter active but details unknown → can't
                                                         // confirm a match, so HIDE it (appears once
                                                         // its details load and actually match)
            return MatchesFilters(data);
        });

        var list = result.ToList();
        list = SortTiles(list);

        // How many library apps still lack details: shown always while backfilling (even with no
        // filters), since on startup nothing's filtered but details are still loading.
        PendingDetailsCount = _all.Count(t => _appInfo.GetFilterData(t.AppId) is null);

        EmptyMessage = _all.Count > 0
            ? Resources.Strings.Manage_Empty_NoMatch
            : Resources.Strings.Manage_Empty_NoLuas;

        // Hand the filtered+sorted list to the base, which re-slices the visible page (clamping the
        // current page into range for the resetPage:false backfill path).
        SetFiltered(list, resetPage);
    }

    private bool MatchesFilters(AppFilterData d)
    {
        if (!string.Equals(SelectedType, AnyOption) &&
            !string.Equals(d.Type, SelectedType, StringComparison.OrdinalIgnoreCase)) return false;

        if (!string.Equals(SelectedGenre, AnyOption) &&
            !d.Genres.Any(g => string.Equals(g, SelectedGenre, StringComparison.OrdinalIgnoreCase))) return false;

        if (!string.Equals(SelectedYear, AnyOption) &&
            (d.ReleaseYear is null || !string.Equals(d.ReleaseYear.Value.ToString(CultureInfo.InvariantCulture), SelectedYear))) return false;

        if (!string.Equals(SelectedPrice, AnyOption))
        {
            if (string.Equals(SelectedPrice, "Free") && !d.IsFree) return false;
            if (string.Equals(SelectedPrice, "Paid") && d.IsFree) return false;
        }

        if (string.Equals(SelectedContent, "Hide adult") && d.IsAdult) return false;
        if (string.Equals(SelectedContent, "Adult only") && !d.IsAdult) return false;

        return true;
    }

    private List<LuaTileViewModel> SortTiles(List<LuaTileViewModel> tiles) => SelectedSort switch
    {
        "Name (A–Z)" => tiles.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToList(),
        "Release date (newest)" => tiles
            .OrderByDescending(t => _appInfo.GetFilterData(t.AppId)?.ReleaseDate ?? DateTime.MinValue).ToList(),
        "Metacritic" => tiles
            .OrderByDescending(t => _appInfo.GetFilterData(t.AppId)?.Metacritic ?? int.MinValue).ToList(),
        "Most reviewed" => tiles
            .OrderByDescending(t => _appInfo.GetFilterData(t.AppId)?.Reviews ?? long.MinValue).ToList(),
        _ => tiles.OrderByDescending(t => t.AddedAt).ToList(), // "Recently added" (default)
    };

    /// <summary>Reset every filter (keeps the search text and sort).</summary>
    [RelayCommand]
    private void ClearFilters()
    {
        SelectedType = AnyOption;
        SelectedGenre = AnyOption;
        SelectedYear = AnyOption;
        SelectedPrice = AnyOption;
        SelectedContent = AnyOption;
        OnPropertyChanged(nameof(HasActiveFilters));
        ApplyFilter();
    }

    [RelayCommand]
    private void ToggleFilterPanel() => IsFilterPanelOpen = !IsFilterPanelOpen;

    /// <summary>Build the Type/Genre/Year dropdown options from whatever library details are cached.</summary>
    private void PopulateFilterOptions()
    {
        var types = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var genres = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var years = new SortedSet<int>();

        foreach (var t in _all)
        {
            var d = _appInfo.GetFilterData(t.AppId);
            if (d is null) continue;
            if (!string.IsNullOrWhiteSpace(d.Type)) types.Add(d.Type);
            foreach (var g in d.Genres) genres.Add(g);
            if (d.ReleaseYear is { } y) years.Add(y);
        }

        RebuildOptionList(TypeOptions, types);
        RebuildOptionList(GenreOptions, genres);
        RebuildOptionList(YearOptions, years.OrderByDescending(y => y).Select(y => y.ToString(CultureInfo.InvariantCulture)));
    }

    /// <summary>Sync a dropdown's options to <paramref name="values"/> WITHOUT a full Clear(). Clearing
    /// drops the ComboBox's bound SelectedItem (which made Type/Genre/Year render blank). "Any" stays
    /// at index 0; we add new values and remove stale ones in place.</summary>
    private static void RebuildOptionList(ObservableCollection<string> target, IEnumerable<string> values)
    {
        var wanted = values.ToList();
        if (target.Count == 0 || !string.Equals(target[0], AnyOption)) target.Insert(0, AnyOption);

        // Remove options no longer present (skip index 0 = "Any").
        for (int i = target.Count - 1; i >= 1; i--)
            if (!wanted.Contains(target[i]))
                target.RemoveAt(i);

        // Add any new ones (append; order is best-effort).
        foreach (var v in wanted.Where(v => !target.Contains(v)))
            target.Add(v);
    }

    /// <summary>Best-effort name from the lua header comment (Morrenus/Hubcap). Fallback when the app list misses.</summary>
    private string? ParseLuaName(string path)
    {
        try
        {
            using var stream = _fs.OpenRead(path);
            using var reader = new StreamReader(stream);
            string? line0 = reader.ReadLine();
            string? line1 = reader.ReadLine();
            if (line0 is not null && line1 is not null &&
                line0.Contains("Created by", StringComparison.OrdinalIgnoreCase) &&
                line1.StartsWith("--", StringComparison.Ordinal))
            {
                string name = line1.TrimStart('-', ' ').Trim();
                return string.IsNullOrWhiteSpace(name) ? null : name;
            }
        }
        catch { /* unreadable. Fall back to appid */ }
        return null;
    }
    public void Dispose()
    {
        _prefetchCts?.Dispose();
        _stallGate.Dispose();
    }

}
