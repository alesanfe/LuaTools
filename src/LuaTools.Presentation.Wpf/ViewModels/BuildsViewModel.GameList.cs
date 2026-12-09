using System.Collections.ObjectModel;
using System.IO;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LuaTools.Presentation.Services;
using LuaTools.Domain;
using LuaTools.Application.Abstractions;
using LuaTools.Infrastructure.Downloads;
using LuaTools.Domain.Downloads;
using LuaTools.Domain.Lua;
using Microsoft.Win32;

using System.Globalization;
namespace LuaTools.Presentation.ViewModels;

public partial class BuildsViewModel : PagedListViewModel<LuaTileViewModel> {
    // ── Game list (left) ────────────────────────────────────────────

    [ObservableProperty] private string _searchText = "";
    partial void OnSearchTextChanged(string value) => ApplyGameFilter();

    /// <summary>
    /// The row highlighted in the list. This goes NULL on every page change. The base hands `Items` a
    /// brand-new collection, and the ListBox pushes null back through the binding when the selected item
    /// isn't in it. So it can't be what the right-hand panel reads; see <see cref="ActiveGame"/>.
    /// </summary>
    [ObservableProperty] private LuaTileViewModel? _selectedGame;

    /// <summary>
    /// The game the right-hand panel is showing, and the target of every action on it. Only ever set from
    /// a non-null selection, so paging away from a game keeps its builds on screen instead of blanking
    /// the panel back to "pick a game".
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    private LuaTileViewModel? _activeGame;

    public bool HasSelection => ActiveGame is not null;

    /// <summary>Achievements/stats/playtime state for the same selected game; the tabs bind to it.</summary>
    public GameToolsViewModel Tools { get; }

    /// <summary>0 = depots (the lua management the page always had), then the game-tools tabs.</summary>
    [ObservableProperty] private int _selectedTab;

    partial void OnSelectedGameChanged(LuaTileViewModel? value)
    {
        if (value is null) return; // a page change, not a deselection. Keep showing the current game
        ActiveGame = value;
    }

    partial void OnActiveGameChanged(LuaTileViewModel? value)
    {
        Tools.ActiveGame = value;
        CancelEdit();
        IsRenaming = false;
        // A filter carried over from the previous game would show the new one's table as empty or
        // half-missing, which reads as a data bug rather than a leftover search.
        DepotSearchText = "";
        RefreshVariants();
        _ = LoadDepotsAsync();
    }

    /// <summary>In-flight load, so concurrent callers JOIN it instead of racing past an empty list.</summary>
    private Task? _loading;

    /// <summary>
    /// Scan stplug-in and build the left-hand game list. Called when the page is shown.
    /// <para>
    /// Concurrent callers await the SAME load rather than the second one bailing out: navigating via
    /// "Manage Build" triggers the view's Loaded → LoadAsync AND SelectAppAsync → LoadAsync at once, and
    /// a bail-out there left SelectAppAsync looking at a still-empty list, so the deep-link silently
    /// reported the game as missing instead of selecting it.
    /// </para>
    /// </summary>
    public Task LoadAsync()
    {
        if (_loading is { IsCompleted: false }) return _loading;
        return _loading = LoadCoreAsync();
    }

    private async Task LoadCoreAsync()
    {
        IsLoading = true;
        try
        {
            string? dir = _steam.StPlugInDir;
            if (dir is null || !_fs.DirectoryExists(dir))
            {
                _allGames = [];
                EmptyMessage = dir is null
                    ? Resources.Strings.Manage_Empty_NoSteam
                    : Resources.Strings.Manage_Empty_NoLuas;
                ApplyGameFilter();
                return;
            }

            // Same non-blocking pattern as Manage/Home: the bulk name list is a warm cache, not a
            // gate. Tiles resolve missing names via appdetails when they become visible.
            _ = _appList.EnsureLoadedAsync();

            var games = await Task.Run(() => BuildGameList(dir));

            _allGames = games;
            EmptyMessage = Resources.Strings.Manage_Empty_NoLuas;
            ApplyGameFilter();
            await RefreshBadgesAsync();

            // Keep the current selection across a refresh; otherwise select nothing (the page shows a
            // "pick a game" prompt) so we never guess at a game the user didn't ask for.
            if (ActiveGame is { } prev)
            {
                ActiveGame = _allGames.FirstOrDefault(g => g.AppId == prev.AppId);
                SelectedGame = Items.FirstOrDefault(g => g.AppId == prev.AppId);
            }
        }
        finally
        {
            IsLoading = false;
        }
    }

    /// <summary>Build the left-hand game list. Runs inside <see cref="Task.Run"/>, off the UI thread.</summary>
    private List<LuaTileViewModel> BuildGameList(string dir)
    {
        // A game is listed while there is something here to act on:
        //   1. installed: a live <appid>.lua Steam reads
        //   2. loose: <appid>_<buildid>.lua sitting in stplug-in, inert until applied
        //
        // Deliberately NOT a third "every app with vault variants" source. Every install captures
        // a Default variant (LuaInstaller.CaptureInstalled -> SyncDefaultFromLive), so every game
        // has a vault entry — and deleting its lua from Manage doesn't touch the vault. Including
        // vaulted apps therefore kept deleted games on this page forever, offering a Default that
        // mirrored a file Steam no longer had.
        //
        // Nothing is deleted to achieve this: the variants stay on disk untouched and the game
        // reappears with them intact once its lua is added back. Hidden, not discarded.
        var installed = LuaInstaller.EnumerateInstalled(dir).ToDictionary(f => f.AppId, f => f.Path);
        var appIds = new HashSet<long>(installed.Keys);
        foreach (var (appId, _, _) in _vault.EnumerateLooseBuildLuas()) appIds.Add(appId);

        return appIds
            .Select(appId =>
            {
                string path = installed.TryGetValue(appId, out var p) ? p : Path.Combine(dir, $"{appId}.lua");
                string? name = _appList.GetName(appId) ?? _appInfo.GetCached(appId)?.Name;
                var added = _fs.FileExists(path) ? _fs.GetLastWriteTimeUtc(path).ToLocalTime() : DateTime.MinValue;
                return new LuaTileViewModel(appId, path, added,
                    name ?? string.Format(CultureInfo.CurrentCulture, Resources.Strings.Common_AppFallback, appId), name is null);
            })
            .OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Filtering only. Badges are computed by <see cref="RefreshBadgesAsync"/>, not here. This
    /// runs on every search keystroke, and badging hashes files off disk. Search spans the WHOLE library,
    /// not just the visible page; the base re-slices and resets to page 1.</summary>
    private void ApplyGameFilter()
    {
        string q = SearchText.Trim();
        SetFiltered(string.IsNullOrEmpty(q) ? _allGames : _allGames.Where(g => g.Matches(q)).ToList());
    }

    /// <summary>DEP-001: "N games · M saved builds across K of them" line under the empty-state
    /// prompt — context for what the page manages before anything is picked.</summary>
    [ObservableProperty] private string? _noSelectionSummary;

    /// <summary>Recompute every game's "currently running" badge off the UI thread (one file hash + index
    /// read per vaulted game. Fine once per load, far too slow per keystroke).</summary>
    private async Task RefreshBadgesAsync()
    {
        var games = _allGames.ToList();
        var (badges, variantCount, gamesWithVariants, recent) = await Task.Run(() =>
        {
            var map = games.ToDictionary(g => g.AppId, g => BadgeFor(g.AppId));
            int total = 0, withVariants = 0;
            var captured = new List<(LuaTileViewModel Game, LuaVariant V)>();
            foreach (var g in games)
            {
                var variants = _vault.GetVariants(g.AppId);
                int n = variants.Count;
                if (n > 0) { withVariants++; total += n; }
                foreach (var v in variants) captured.Add((g, v));
            }
            var rec = captured.OrderByDescending(x => x.V.CapturedAt)
                .Take(5).Select(x => new RecentBuildRow(x.Game, x.V)).ToList();
            return (map, total, withVariants, rec);
        });
        foreach (var g in games)
            if (badges.TryGetValue(g.AppId, out string? badge)) g.VariantBadge = badge;
        RecentBuilds.Clear();
        foreach (var r in recent) RecentBuilds.Add(r);
        HasRecentBuilds = RecentBuilds.Count > 0;
        NoSelectionSummary = games.Count == 0 ? null
            : string.Format(CultureInfo.CurrentCulture, Resources.Strings.Builds_NoSelectionSummary, games.Count, variantCount, gamesWithVariants);
    }

    /// <summary>
    /// The label shown next to a game in the list: what it's currently running. A game with nothing
    /// captured yet is untracked, not mislabelled, so it gets no badge; the same goes for a live hash the
    /// vault hasn't seen, which only happens before this game's first
    /// <see cref="LuaVault.SyncDefaultFromLive"/> and resolves to "Default" the moment it runs.
    /// </summary>
    private string? BadgeFor(long appId)
    {
        if (!_vault.HasVariants(appId)) return null;      // nothing captured for this game yet
        string? activeHash = _vault.GetActiveHash(appId);
        if (activeHash is null) return null;              // no live lua (a stored build that isn't applied)

        // DEP-002: a row badge means "running a named variant" — the default needs no label,
        // showing "Default" on every row was noise.
        var active = _vault.GetVariants(appId).FirstOrDefault(v => string.Equals(v.Hash, activeHash));
        return string.Equals(active?.Kind, LuaVariantKind.Default) || active is null ? null : LuaVariantDisplay.Label(active);
    }

    /// <summary>Select a game by appid (the Manage flyout's "Manage Build" deep-link). Rescans if the
    /// list hasn't loaded yet or the game isn't in it.</summary>
    public async Task SelectAppAsync(long appId)
    {
        var game = _allGames.FirstOrDefault(g => g.AppId == appId);
        if (game is null)
        {
            await LoadAsync();
            game = _allGames.FirstOrDefault(g => g.AppId == appId);
        }
        if (game is null)
        {
            _toast.Show(Resources.Strings.Manage_Toast_NotFound_Title,
                Resources.Strings.Manage_Toast_NotFound_Body, error: true);
            return;
        }

        // Clear any search so the game is definitely in the filtered set…
        if (!_filtered.Contains(game)) { SearchText = ""; ApplyGameFilter(); }

        // …then jump to the PAGE holding it. Without this the ListBox simply can't select a game that
        // isn't on the current page, and the deep link would silently do nothing for anything past page 1.
        int index = _filtered is IList<LuaTileViewModel> l ? l.IndexOf(game) : -1;
        if (index >= 0 && PageSize > 0) CurrentPage = index / PageSize + 1;

        ActiveGame = game;                                             // drives the right-hand panel
        SelectedGame = Items.FirstOrDefault(g => g.AppId == appId);    // highlights the row
    }

    /// <summary>Called by the view as a game row scrolls into view. Resolves its cover (cached after).</summary>
    public void ResolveGame(LuaTileViewModel game) => _ = game.EnsureResolvedAsync(_appInfo, _covers);

    /// <summary>Set by App. The reverse of Manage's "Manage Build": open this game on the Manage page.</summary>
    public Action<long>? NavigateToManage { get; set; }

    /// <summary>Set by App. DEP-001: parameterless Manage navigation for the empty-selection panel —
    /// "no game picked" can't pass an appId but still needs somewhere useful to go.</summary>
    public Action? NavigateToManagePage { get; set; }

    [RelayCommand]
    private void GoToManage() => NavigateToManagePage?.Invoke();

    /// <summary>DEP-001: newest captured variants across games, for the no-selection panel —
    /// keeps the empty state useful instead of a dead end.</summary>
    public ObservableCollection<RecentBuildRow> RecentBuilds { get; } = [];
    [ObservableProperty] private bool _hasRecentBuilds;

    [RelayCommand]
    private Task OpenRecentAsync(RecentBuildRow row) => SelectAppAsync(row.AppId);

    [RelayCommand]
    private void OpenInManage()
    {
        if (ActiveGame is { } game) NavigateToManage?.Invoke(game.AppId);
    }

    /// <summary>
    /// Reload the page. Drops the selected game's cached depot info first. That's a session-long memory
    /// cache, so without this Refresh rebuilt the list and re-read the vault but still showed the "latest
    /// build on Steam" figures fetched the first time the game was opened. Only the selected game's data
    /// is on screen, so there's nothing to gain from clearing the rest.
    /// </summary>
    [RelayCommand]
    private Task RefreshAsync()
    {
        if (ActiveGame is { } game) _depotInfo.Invalidate(game.AppId);
        return LoadAsync();
    }
}
