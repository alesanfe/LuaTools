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

/// <summary>
/// Pick a game on the left, switch which stored lua is live on the right.
///
/// <para>
/// <b>Named "Depots" in the UI</b>, and its stored luas are "presets" there. The type names here
/// (Builds*, <see cref="LuaVariantKind.Build"/>, <c>Builds_*</c> resource keys) predate that and were
/// deliberately left alone: the codebase already has <see cref="SteamDepotInfo"/> and
/// <see cref="DepotRow"/> for actual Steam depots, so a DepotsViewModel beside them would be worse than
/// the mismatch. "Build" survives in the UI only where it means a real Steam build id (Build 7691388).
/// </para>
///
/// <para>
/// Steam only ever reads one file per game (stplug-in\&lt;appid&gt;.lua), so "which preset am I on" is
/// really "which of my stored luas is currently copied there". <see cref="LuaVault"/> answers that by
/// hashing the live file, which is why nothing here tracks an "active" flag of its own.
/// </para>
/// </summary>
public partial class BuildsViewModel : PagedListViewModel<LuaTileViewModel>
{
    private readonly SteamService _steam;
    private readonly LuaVault _vault;
    private readonly SteamAppListCache _appList;
    private readonly SteamAppInfoCache _appInfo;
    private readonly CoverCache _covers;
    private readonly SteamDepotInfo _depotInfo;
    private readonly ToastService _toast;
    private readonly SettingsService _settings;

    private List<LuaTileViewModel> _allGames = [];

    /// <summary>Guards against a slow depot fetch for a game the user has since navigated away from.</summary>
    private long _depotLoadToken;

    private readonly DepotDownloaderService _depotTool;
    private readonly DownloadQueue _queue;
    private readonly ManifestJobFactory _jobs;
    private readonly LuaTools.Application.Abstractions.IDialogService _dialogs;
    private readonly LuaTools.Application.Abstractions.IUiMarshaller _ui;
    private readonly LuaTools.Application.Abstractions.IRegistryService _registry;
    private readonly LuaTools.Application.Abstractions.IFileSystem _fs;
    private readonly LuaTools.Application.Undo.UndoRedoService _undo;

    public BuildsViewModel(SteamService steam, LuaVault vault, SteamAppListCache appList,
        SteamAppInfoCache appInfo, CoverCache covers, SteamDepotInfo depotInfo, ToastService toast,
        SettingsService settings, DepotDownloaderService depotTool, DownloadQueue queue,
        ManifestJobFactory jobs, LuaTools.Application.Abstractions.IDialogService dialogs,
        GameToolsViewModel tools,
        LuaTools.Application.Abstractions.IRegistryService registry,
        LuaTools.Application.Abstractions.IUiMarshaller? ui = null,
        LuaTools.Application.Abstractions.IFileSystem? fs = null,
        LuaTools.Application.Undo.UndoRedoService? undo = null)
    {
        _dialogs = dialogs;
        _registry = registry;
        _ui = ui ?? new Services.Platform.WpfUiMarshaller();
        _fs = fs ?? LuaTools.Infrastructure.FileSystem.PhysicalFileSystem.Instance;
        _depotTool = depotTool;
        _queue = queue;
        _jobs = jobs;
        _steam = steam;
        Tools = tools;
        _vault = vault;
        _appList = appList;
        _appInfo = appInfo;
        _covers = covers;
        _depotInfo = depotInfo;
        _toast = toast;
        _settings = settings;
        _undo = undo ?? new LuaTools.Application.Undo.UndoRedoService();

        // The base offers 12/24/48/All, sized for the full-width Manage and Fixes grids. This list is a
        // narrow sidebar of single-line rows, so it gets its own steps. PageSizeOptions is a per-instance
        // collection, so replacing its contents here doesn't touch the other pages.
        PageSizeOptions.Clear();
        foreach (string option in new[] { "10", "17", "25", "50", AllPages }) PageSizeOptions.Add(option);

        InitPageSize(settings.BuildsPageSize);

        // A size saved before this list existed (12, 24, 48) is no longer offered, which would leave the
        // dropdown blank. Snap it to the default and persist, rather than showing an empty box.
        if (!PageSizeOptions.Contains(SelectedPageSize)) SelectedPageSize = "10";

        // Any install (Add page, drag-drop, plugin) captures into the vault on a background thread.
        // Refresh so a new build shows up without the user leaving the page.
        _vault.VaultChanged += (_, e) => OnUi(() =>
        {
            if (ActiveGame?.AppId == e.AppId) RefreshVariants();
        });
    }

    // Paging (Items/PageSize/CurrentPage/PrevPage/NextPage/…), IsLoading, EmptyMessage and IsEmpty are
    // inherited from PagedListViewModel<LuaTileViewModel>. The Builds pager renders only prev/label/next.
    // PageNumbers exists on the base but is deliberately not bound.
    protected override void SavePageSizeSetting(int size) => _settings.BuildsPageSize = size;

}
