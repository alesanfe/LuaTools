using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LuaTools.Domain;
using LuaTools.Infrastructure.Local;
using LuaTools.Infrastructure.Network;

namespace LuaTools.Presentation.ViewModels;

/// <summary>
/// The "game info" block inside the Fixes flyout: Steam keyless data (players, news, achievement
/// rarity), the PCGamingWiki compat profile, and the local tools (save backup, integrity diff,
/// runtime check). Everything degrades quietly — a dead provider just leaves its row empty.
/// </summary>
public sealed partial class GameInfoVm : ObservableObject
{
    private readonly SteamPublicApi _steam;
    private readonly PcGamingWikiService _pcgw;
    private readonly SaveGameManager _saves;
    private readonly LocalIntegrityService _integrity;
    private readonly LaunchOptionManager _launch;
    private readonly Application.Abstractions.IDialogService? _dialogs;

    private long _appId;
    private string _name = "";
    private string? _installDir;

    public GameInfoVm(SteamPublicApi steam, PcGamingWikiService pcgw, SaveGameManager saves,
        LocalIntegrityService integrity, LaunchOptionManager? launch = null,
        Application.Abstractions.IDialogService? dialogs = null)
    {
        _steam = steam;
        _pcgw = pcgw;
        _saves = saves;
        _integrity = integrity;
        _launch = launch ?? new LaunchOptionManager();
        _dialogs = dialogs;
    }

    /// <summary>Point the block at a new game and fire the (quiet) loads. installDir may be null
    /// when the game isn't in a detected library — local tools just stay empty then.</summary>
    public void Load(long appId, string name, string? installDir)
    {
        _appId = appId;
        _name = name;
        _installDir = installDir;
        Players = null;
        News.Clear();
        Badges.Clear();
        SavePaths.Clear();
        Backups.Clear();
        DiffDetails.Clear();
        Status = "";
        LoadLocal();
        _ = LoadRemoteAsync();
    }

    [ObservableProperty] private long? _players;
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private string _diskFree = "";
    [ObservableProperty] private string _newProfileName = "";
    [ObservableProperty] private string _newProfileOptions = "";
    public ObservableCollection<SteamNewsItem> News { get; } = [];
    public ObservableCollection<string> Badges { get; } = [];
    public ObservableCollection<string> SavePaths { get; } = [];
    public ObservableCollection<DepCheck> DepChecks { get; } = [];
    public ObservableCollection<LaunchProfile> Profiles { get; } = [];
    public ObservableCollection<BackupRow> Backups { get; } = [];
    public ObservableCollection<string> DiffDetails { get; } = [];
    public bool HasNews => News.Count > 0;
    public bool HasBadges => Badges.Count > 0;
    public bool HasSavePaths => SavePaths.Count > 0;
    public bool HasDepChecks => DepChecks.Count > 0;
    public bool HasProfiles => Profiles.Count > 0;
    public bool HasBackups => Backups.Count > 0;
    public bool HasDiffDetails => DiffDetails.Count > 0;
    public bool HasInstallDir => _installDir is not null;

    /// <summary>One save-backup zip as a list row — Display is pre-formatted for the flyout.</summary>
    public sealed record BackupRow(SaveBackup Backup)
    {
        public string Display =>
            $"{Path.GetFileName(Backup.Path)} · {Backup.CreatedUtc:yyyy-MM-dd HH:mm} · {Backup.SizeBytes / 1024.0:0.#} KB";
    }

    /// <summary>Local tools that need no network: runtime scan, launch profiles, disk space.
    /// Runs synchronously — all are registry/filesystem reads under a millisecond.</summary>
    private void LoadLocal()
    {
        DepChecks.Clear();
        Profiles.Clear();
        Backups.Clear();
        foreach (var b in _saves.ListBackups(_appId)) Backups.Add(new BackupRow(b));
        DiskFree = "";
        if (_installDir is null)
        {
            OnPropertyChanged(nameof(HasDepChecks));
            OnPropertyChanged(nameof(HasProfiles));
            OnPropertyChanged(nameof(HasBackups));
            OnPropertyChanged(nameof(HasInstallDir));
            return;
        }
        foreach (var c in DependencyDetector.Scan()) DepChecks.Add(c);
        foreach (var p in _launch.List(_appId)) Profiles.Add(p);
        long free = DiskSpacePlanner.FreeFor(_installDir);
        DiskFree = free > 0
            ? string.Format(CultureInfo.CurrentCulture, Resources.Strings.GameInfo_DiskFree,
                free / (1024.0 * 1024 * 1024))
            : "";
        OnPropertyChanged(nameof(HasDepChecks));
        OnPropertyChanged(nameof(HasProfiles));
        OnPropertyChanged(nameof(HasBackups));
        OnPropertyChanged(nameof(HasInstallDir));
    }

    private async Task LoadRemoteAsync()
    {
        var appId = _appId;
        var name = _name;

        var playersTask = _steam.GetCurrentPlayersAsync(appId);
        var newsTask = _steam.GetNewsAsync(appId, 3);
        var pcgwTask = _pcgw.GetProfileForGameAsync(name);

        var players = await playersTask.ConfigureAwait(false);
        if (appId != _appId) return; // user switched games mid-load
        Players = players;

        var news = await newsTask.ConfigureAwait(false);
        if (appId != _appId) return;
        News.Clear();
        if (news is not null)
            foreach (var n in news.Take(3)) News.Add(n);
        OnPropertyChanged(nameof(HasNews));

        var profile = await pcgwTask.ConfigureAwait(false);
        if (appId != _appId) return;
        Badges.Clear();
        SavePaths.Clear();
        if (profile is not null) FillProfile(profile);
        OnPropertyChanged(nameof(HasBadges));
        OnPropertyChanged(nameof(HasSavePaths));
    }

    private void FillProfile(PcGwProfile profile)
    {
        if (profile.Ultrawide is not null) Badges.Add($"Ultrawide: {profile.Ultrawide}");
        if (profile.Hdr is not null) Badges.Add($"HDR: {profile.Hdr}");
        if (profile.Controller is not null) Badges.Add($"Controller: {profile.Controller}");
        if (profile.SaveCloud is not null) Badges.Add($"Cloud saves: {profile.SaveCloud}");
        if (profile.Crossplay is not null) Badges.Add($"Crossplay: {profile.Crossplay}");
        if (profile.LocalPlay is not null) Badges.Add($"Local play: {profile.LocalPlay}");
        foreach (var e in profile.Engines.Take(3)) Badges.Add(e);
        foreach (var s in profile.SavePaths) SavePaths.Add(s);
    }

    [RelayCommand]
    private async Task BackupSavesAsync()
    {
        if (_installDir is null) { Status = Resources.Strings.GameInfo_NoInstall; return; }
        var locations = _saves.Discover(_name, SavePaths);
        if (locations.Count == 0) { Status = Resources.Strings.GameInfo_NoSaves; return; }
        var backup = await _saves.BackupAsync(_appId, locations[0].Path).ConfigureAwait(false);
        Status = backup is null
            ? Resources.Strings.GameInfo_NoSaves
            : string.Format(CultureInfo.CurrentCulture, Resources.Strings.GameInfo_BackupDone, backup.Path);
        if (backup is not null) RefreshBackups();
    }

    /// <summary>Restore a backup zip into the game's first discovered save folder — the same
    /// target BackupAsync writes from. Confirms first (it overwrites save files); without a
    /// dialog service the restore just runs.</summary>
    [RelayCommand]
    private async Task RestoreBackupAsync(BackupRow? row)
    {
        if (row is null) return;
        var locations = _saves.Discover(_name, SavePaths);
        if (locations.Count == 0) { Status = Resources.Strings.GameInfo_NoSaves; return; }
        var target = locations[0].Path;
        if (_dialogs is not null
            && !await _dialogs.ConfirmAsync(
                Resources.Strings.GameInfo_RestoreTitle,
                string.Format(CultureInfo.CurrentCulture, Resources.Strings.GameInfo_RestoreConfirm,
                    Path.GetFileName(row.Backup.Path), target),
                Resources.Strings.Dialog_Yes, Resources.Strings.Dialog_Cancel).ConfigureAwait(false))
            return;
        int restored = await _saves.RestoreAsync(row.Backup.Path, target).ConfigureAwait(false);
        Status = string.Format(CultureInfo.CurrentCulture, Resources.Strings.GameInfo_RestoreDone, restored);
    }

    private void RefreshBackups()
    {
        Backups.Clear();
        foreach (var b in _saves.ListBackups(_appId)) Backups.Add(new BackupRow(b));
        OnPropertyChanged(nameof(HasBackups));
    }

    [RelayCommand]
    private async Task DiffAsync()
    {
        if (_installDir is null) { Status = Resources.Strings.GameInfo_NoInstall; return; }
        var diff = await _integrity.DiffAsync(_appId, _installDir).ConfigureAwait(false);
        DiffDetails.Clear();
        if (diff is null)
        {
            int files = await _integrity.SnapshotAsync(_appId, _installDir).ConfigureAwait(false);
            Status = string.Format(CultureInfo.CurrentCulture, Resources.Strings.GameInfo_SnapshotTaken, files);
            OnPropertyChanged(nameof(HasDiffDetails));
            return;
        }
        foreach (var f in diff.Added.Take(20))
            DiffDetails.Add(string.Format(CultureInfo.CurrentCulture, Resources.Strings.GameInfo_Diff_Added, f));
        foreach (var f in diff.Removed.Take(20))
            DiffDetails.Add(string.Format(CultureInfo.CurrentCulture, Resources.Strings.GameInfo_Diff_Removed, f));
        foreach (var f in diff.Modified.Take(20))
            DiffDetails.Add(string.Format(CultureInfo.CurrentCulture, Resources.Strings.GameInfo_Diff_Modified, f));
        int shown = DiffDetails.Count;
        if (diff.TotalChanges > shown)
            DiffDetails.Add(string.Format(CultureInfo.CurrentCulture,
                Resources.Strings.GameInfo_Diff_More, diff.TotalChanges - shown));
        OnPropertyChanged(nameof(HasDiffDetails));
        Status = diff.TotalChanges == 0
            ? Resources.Strings.GameInfo_NoChanges
            : string.Format(CultureInfo.CurrentCulture, Resources.Strings.GameInfo_Changes,
                diff.Added.Count, diff.Removed.Count, diff.Modified.Count);
    }

    /// <summary>Open a discovered save folder in Explorer — the shell gesture lives behind
    /// <see cref="SteamService.ShowInExplorer"/> (presentation never starts processes).</summary>
    [RelayCommand]
    private void OpenSavePath(string? path) => SteamService.ShowInExplorer(path);

    [RelayCommand]
    private void CopyProfile(LaunchProfile? profile)
    {
        if (profile is null) return;
        Status = Services.Platform.ClipboardHelper.CopyToClipboard(LaunchOptionManager.BuildOptionString(profile))
            ? Resources.Strings.GameInfo_ProfileCopied
            : Resources.Strings.Err_ClipboardBusy;
    }

    [RelayCommand]
    private void SaveProfile()
    {
        var profile = new LaunchProfile { Name = NewProfileName.Trim(), Options = NewProfileOptions.Trim() };
        var error = _launch.Save(_appId, profile);
        if (error is not null) { Status = error; return; }
        Profiles.Clear();
        foreach (var p in _launch.List(_appId)) Profiles.Add(p);
        NewProfileName = "";
        NewProfileOptions = "";
        OnPropertyChanged(nameof(HasProfiles));
        Status = Resources.Strings.GameInfo_ProfileSaved;
    }

    [RelayCommand]
    private void DeleteProfile(LaunchProfile? profile)
    {
        if (profile is null) return;
        _launch.Delete(_appId, profile.Name);
        Profiles.Remove(profile);
        OnPropertyChanged(nameof(HasProfiles));
    }

}
