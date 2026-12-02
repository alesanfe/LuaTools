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
    // ── Depot download (select mode) ─────────────────────────────────

    /// <summary>
    /// One tickable depot in the download picker. A separate type from <see cref="DepotRow"/> on purpose:
    /// DepotRow is an immutable record shared by the browse table, and selection is transient state that
    /// belongs only to this mode.
    /// </summary>
    public partial class DepotPickRow : ObservableObject
    {
        public required long DepotId { get; init; }
        public required string Title { get; init; }
        public required string Meta { get; init; }
        public required long Size { get; init; }
        public string? ManifestId { get; init; }

        /// <summary>Path to the depot's manifest in Steam's depotcache, or null when Steam doesn't have
        /// it yet — which is no longer a blocker: the run loop fetches it from the API.</summary>
        public string? ManifestPath { get; init; }

        /// <summary>True when the manifest isn't on disk and will have to be fetched during the run.</summary>
        public bool NeedsFetch => ManifestPath is null;

        /// <summary>Set when this depot can't be downloaded, saying why. Null means it can.</summary>
        public string? BlockReason { get; init; }

        public bool CanDownload => BlockReason is null;

        public string? Os { get; init; }

        /// <summary>
        /// The depot's Steam language code ("english", "schinese", ...), or null for language-neutral
        /// content. Null is the important case: those depots are the actual game and are always taken.
        /// </summary>
        public string? Language { get; init; }

        /// <summary>
        /// A depot built for another platform (a macOS or Linux build). Still listed and still tickable,
        /// but not ticked by default: on DELTARUNE the macOS depot was 864 MB of the 1.7 GB a select-all
        /// pulled down. A depot with no declared OS is shared content and counts as ours.
        /// </summary>
        public bool IsOtherPlatform =>
            Os is { Length: > 0 } && !Os.Contains("windows", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// A shared redistributable (VC++/DirectX runtimes) owned by another app. Selectable, but not
        /// ticked by default: it's usually already installed system-wide, and its size is unknown until
        /// download time, so select-all would otherwise add an unknowable amount.
        /// </summary>
        public bool IsShared => FromAppId is not null;

        /// <summary>
        /// Content that belongs to a DLC rather than the base game. Carried so the language fallback can
        /// ignore it: DLC declares no language, so it is always "wanted", and letting it count as a
        /// selection would suppress the fallback on a game whose real content is all language depots.
        /// </summary>
        public bool IsDlc { get; init; }

        public long? FromAppId { get; init; }

        [ObservableProperty] private bool _isSelected;
    }

    /// <summary>True while the depot table is in "pick what to download" mode.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBrowseMode))]
    private bool _isSelectMode;

    /// <summary>Inverse of <see cref="IsSelectMode"/>, for collapsing the normal table.</summary>
    public bool IsBrowseMode => !IsSelectMode;

    [ObservableProperty] private IReadOnlyList<DepotPickRow> _depotPicks = [];

    /// <summary>"Download 4 depots (8.2 GB)" — recomputed as boxes are ticked.</summary>
    public string DownloadConfirmLabel => string.Format(CultureInfo.CurrentCulture,
        Resources.Strings.Builds_Select_Confirm,
        DepotPicks.Count(p => p.IsSelected),
        LuaTools.Domain.Downloads.ByteFormat.Size(DepotPicks.Where(p => p.IsSelected).Sum(p => p.Size)));

    public bool HasDepotSelection => DepotPicks.Any(p => p.IsSelected);

    /// <summary>Where the selected depots will be written. Chosen per download, before committing, so
    /// the space warning below can report against the drive that will actually receive the files.</summary>
    [ObservableProperty] private string _depotOutDir = "";

    /// <summary>
    /// Free bytes on <see cref="DepotOutDir"/>'s volume. Cached rather than read from a computed
    /// property: AvailableFreeSpace is a syscall and the label re-evaluates on every checkbox tick,
    /// which cannot change free space. Refreshed when the folder changes or select mode opens.
    /// </summary>
    [ObservableProperty] private long? _freeBytes;

    partial void OnDepotOutDirChanged(string value)
    {
        FreeBytes = DepotDownloaderService.FreeSpaceFor(value);
        RaiseSpaceProps();
    }

    /// <summary>Total bytes the ticked (and downloadable) depots will need.</summary>
    public long RequiredBytes =>
        DepotPicks.Where(p => p is { IsSelected: true, CanDownload: true }).Sum(p => p.Size);

    /// <summary>False only when we KNOW the drive is short. An unreadable drive is not a warning.</summary>
    public bool HasEnoughSpace => FreeBytes is not { } free || free >= RequiredBytes;

    /// <summary>"Needs 110 GB · 4.3 GB free on C:\" — turns red via the view when short.</summary>
    public string SpaceLabel => FreeBytes is not { } free
        ? ""
        : string.Format(CultureInfo.CurrentCulture, Resources.Strings.Builds_Select_Space,
            LuaTools.Domain.Downloads.ByteFormat.Size(RequiredBytes),
            LuaTools.Domain.Downloads.ByteFormat.Size(free),
            DepotDownloaderService.DriveOf(DepotOutDir));

    private void RaiseSpaceProps()
    {
        OnPropertyChanged(nameof(RequiredBytes));
        OnPropertyChanged(nameof(HasEnoughSpace));
        OnPropertyChanged(nameof(SpaceLabel));
    }

    /// <summary>Pick a different destination without leaving select mode or losing the ticks.</summary>
    [RelayCommand]
    private void ChangeDepotFolder()
    {
        var folder = _dialogs.PickFolder(Resources.Strings.Builds_Select_ChooseFolder, DepotOutDir);
        if (folder is not null) DepotOutDir = folder;
    }

    private void OnPickChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (!string.Equals(e.PropertyName, nameof(DepotPickRow.IsSelected))) return;
        OnPropertyChanged(nameof(DownloadConfirmLabel));
        OnPropertyChanged(nameof(HasDepotSelection));
        RaiseSpaceProps();
    }

    /// <summary>
    /// Enter select mode. Every content depot the lua declares becomes a row, ticked by default; a depot
    /// whose manifest isn't in Steam's depotcache is listed but unticked and disabled, because the
    /// downloader cannot run without one.
    /// </summary>
    [RelayCommand]
    private void StartDepotDownload()
    {
        // The header button is already gated on HasSelection; this is the belt-and-braces read, and it
        // gives us the appid the default destination is built from.
        if (ActiveGame is not { } game) return;

        foreach (var old in DepotPicks) old.PropertyChanged -= OnPickChanged;

        // Read once per picker open rather than cached: Steam's language can change without this app
        // restarting, and it is a single registry lookup.
        string? steamLanguage = SteamService.SteamLanguage;

        // Read once, not per row: ResolveKeys parses the lua AND Steam's config.vdf on every call.
        var keys = _depotTool.ResolveKeys(game.AppId);

        var picks = BuildDepotPicks(keys, steamLanguage);

        // Whole-set decision, so it can only run once every row exists. Subscribing afterwards keeps it
        // from firing OnPickChanged (and the space recalculation) once per row it flips.
        ApplyNoLanguageMatchFallback(picks);

        foreach (var p in picks) p.PropertyChanged += OnPickChanged;
        DepotPicks = picks;

        // Seed the destination (and with it the free-space read) before the bar first renders.
        string defaultRoot = Path.Combine(
            DownloadsFolder(), "LuaTools Depots", game.AppId.ToString(CultureInfo.InvariantCulture));
        try { _fs.CreateDirectory(defaultRoot); } catch { /* the Change picker still opens */ }
        DepotOutDir = defaultRoot;

        IsSelectMode = true;
        OnPropertyChanged(nameof(DownloadConfirmLabel));
        OnPropertyChanged(nameof(HasDepotSelection));
        RaiseSpaceProps();
    }

    /// <summary>One pickable row per content depot the lua declares — the set the select-mode
    /// table is built from.</summary>
    private List<DepotPickRow> BuildDepotPicks(IReadOnlyDictionary<long, string> keys, string? steamLanguage)
    {
        // DLC is included when it actually ships bytes. Excluding every r.IsDlc row was too broad: most
        // DLC "depots" are 0-byte entitlement markers with nothing to fetch (American Truck Simulator has
        // 54 of them), but a real chunk of them carry content — the same game has 19 holding 2.5 GB of
        // map and truck DLC, all of them keyed by the lua, which the picker simply never offered.
        // Size comes straight off the depot info, so this costs no extra lookups.
        return _allInLua
            .Where(r => !r.IsDlc || r.Size > 0)
            .Select(r => BuildDepotPick(r, keys, steamLanguage))
            .ToList();
    }

    /// <summary>One row of the depot picker: what to fetch, from which manifest, and why it might be
    /// untickable.</summary>
    private DepotPickRow BuildDepotPick(DepotRow r, IReadOnlyDictionary<long, string> keys, string? steamLanguage)
    {
        var (mid, path, size) = ResolvePickVersion(r);
        string? blocked = DepotBlockReason(r, mid, path, keys);

        var pick = new DepotPickRow
        {
            DepotId = r.Id,
            Title = r.Title,
            Meta = r.Meta,
            Size = size,
            ManifestId = mid,
            ManifestPath = path,
            Os = r.Os,
            Language = r.Language,
            IsDlc = r.IsDlc,
            FromAppId = r.FromAppId,
            BlockReason = blocked,
        };
        pick.IsSelected = pick.CanDownload && !pick.IsOtherPlatform && !pick.IsShared
                          && WantedLanguage(pick.Language, steamLanguage);
        return pick;
    }

    /// <summary>The build a pick would fetch (its manifest id and on-disk path) and its size.</summary>
    private (string? ManifestId, string? ManifestPath, long Size) ResolvePickVersion(DepotRow r)
    {
        // An ACTIVE pin means the user deliberately locked this build, so it wins outright and
        // must never be silently upgraded. Otherwise take the build Steam ships today: a
        // commented-out pin means "Auto Update Apps" is on, i.e. the user wants to track latest,
        // so downloading the build the lua originally shipped with would be the wrong version.
        // The commented pin is a last resort only, for depots with no public manifest at all
        // (beta-branch-only content), where it's the sole version we know of.
        //
        // Safe because depot decryption keys are per-DEPOT and stable across manifest versions:
        // the key already in the lua decrypts the current manifest just as well as the old one.
        string? mid = r.ManifestId ?? r.PublicManifestId ?? r.CommentedManifestId;
        string? path = mid is null ? null : _depotTool.ResolveManifestPath(r.Id, mid);

        // Size, best source first:
        //  1. the manifest itself — authoritative, and describes the exact build being fetched;
        //  2. the lua's setManifestid size, but ONLY when an active pin is what we're downloading,
        //     because that figure belongs to the pinned build rather than the current one;
        //  3. app info, which matches the public branch;
        //  4. the lua's figure anyway, for a depot app info never listed (size would be 0).
        long size;
        if (ManifestFile.TryRead(path) is { SizeOnDisk: > 0 } mf)
            size = mf.SizeOnDisk;
        else if (r.ManifestId is not null && r.LuaSize > 0)
            size = r.LuaSize;
        else
            size = r.Size > 0 ? r.Size : r.LuaSize;

        return (mid, path, size);
    }

    /// <summary>Why this depot can't be downloaded, or null when it can.</summary>
    private string? DepotBlockReason(DepotRow r, string? mid, string? path, IReadOnlyDictionary<long, string> keys)
    {
        // All three checks are local — opening the picker costs zero API calls however many
        // depots the game has. Only a depot with no declared version is unreachable outright;
        // a missing manifest is now just a fetch, provided we're signed in to make it.
        // A shared depot has no gid here by design — its manifest lives under the owning app and
        // is resolved at download time, so a missing id is only fatal when there's nowhere to
        // look it up. Both checks stay local; the picker still makes zero requests.
        // The key check matters most for DLC: a DLC depot always has a public manifest id, so the
        // manifest test can never catch one whose key the lua simply doesn't carry — it would be
        // offered, ticked, and then abort the whole download at the first depot.
        //
        // Shared depots are NOT exempt, unlike the manifest test above them. A shared depot's
        // *manifest* is resolved from the owning app at download time, but nothing ever resolves
        // a *key* there — ResolveKeys reads this game's lua and config.vdf and that is all the
        // downloader will ever get. Exempting them here would only move the failure later.
        string? blocked;
        if (mid is null && r.FromAppId is null)
            blocked = Resources.Strings.Builds_Select_NoManifest;
        else if (!keys.ContainsKey(r.Id))
            blocked = Resources.Strings.Builds_Select_NoKey;
        else
            blocked = path is null && !_depotTool.CanFetchManifests
                ? Resources.Strings.Builds_Select_SignIn
                : null;
        return blocked;
    }

    [RelayCommand]
    private void CancelDepotDownload()
    {
        foreach (var p in DepotPicks) p.PropertyChanged -= OnPickChanged;
        DepotPicks = [];
        IsSelectMode = false;
    }

    /// <summary>
    /// Should this depot be ticked by default, on language grounds alone?
    /// </summary>
    /// <remarks>
    /// Null language means language-NEUTRAL content — the actual game — and is always wanted. That case
    /// carries the whole design: Witcher 3 has 39 neutral depots against 30 language ones, so a rule that
    /// only matched languages would strip most of the game.
    ///
    /// English is always taken as well. It is the near-universal fallback, it is usually what a missing
    /// or partial localisation degrades to, and it costs one depot.
    /// </remarks>
    private static bool WantedLanguage(string? depotLanguage, string? steamLanguage) =>
        depotLanguage is null
        || depotLanguage.Equals("english", StringComparison.OrdinalIgnoreCase)
        || (steamLanguage is not null
            && depotLanguage.Equals(steamLanguage, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// If the language rule ticked nothing, fall back to ticking every language depot.
    /// </summary>
    /// <remarks>
    /// Only when the selection is COMPLETELY empty. The obvious-looking test — "no language depot got
    /// picked" — is wrong, because plenty of games ship no English depot at all and carry English in
    /// their neutral content, offering language depots purely as extra localisations. Cyberpunk 2077
    /// (10 language depots, none English) and The Witcher 3 (8, none English) both work that way, and
    /// that test would have selected every localisation for them, which is the opposite of the point.
    ///
    /// An empty selection means the game is all language depots and none matched — a Japanese- or
    /// Chinese-only release on a machine whose Steam language it doesn't offer. Taking everything there
    /// errs toward a working install; the user can untick.
    /// </remarks>
    private static void ApplyNoLanguageMatchFallback(IReadOnlyList<DepotPickRow> picks)
    {
        // DLC is excluded from the test on purpose: it declares no language, so it is always selected,
        // and counting it here would mean a game that ships one DLC depot never gets the fallback.
        if (picks.Any(p => p.IsSelected && !p.IsDlc)) return; // neutral content (or a match) covers it

        var languageDepots = picks.Where(p => p.Language is not null).ToList();
        if (languageDepots.Count == 0) return;      // nothing language-specific to fall back to

        foreach (var p in languageDepots)
            p.IsSelected = p.CanDownload && !p.IsOtherPlatform && !p.IsShared;
    }

    [RelayCommand]
    private void SelectAllDepots()
    {
        foreach (var p in DepotPicks) p.IsSelected = p.CanDownload;
    }

    /// <summary>
    /// The user's Downloads folder, honouring a relocated one.
    /// </summary>
    /// <remarks>
    /// There is no %DOWNLOADS% environment variable and <c>Environment.SpecialFolder</c> has no Downloads
    /// member, so the only correct source is the Known Folder registry value. That matters here more than
    /// usual: anyone who moved Downloads onto a bigger drive is precisely the person pulling tens of GB of
    /// depot content, and a naive %USERPROFILE%\Downloads would send it to their system drive instead.
    ///
    /// Registry rather than SHGetKnownFolderPath deliberately — this codebase has no P/Invoke anywhere,
    /// and SteamService already resolves Steam's path the same way.
    /// </remarks>
    private string DownloadsFolder()
    {
        // FOLDERID_Downloads. "User Shell Folders" holds the unexpanded form (e.g. "%USERPROFILE%\..."),
        // which is why it is read in preference to the expanded "Shell Folders" copy Windows keeps stale.
        const string DownloadsGuid = "{374DE290-123F-4565-9164-39C4925E467B}";
        if (_registry.ReadValue(RegistryHive.CurrentUser, RegistryView.Default,
                @"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders",
                DownloadsGuid) is { Length: > 0 } raw)
        {
            string expanded = Environment.ExpandEnvironmentVariables(raw);
            if (_fs.DirectoryExists(expanded)) return expanded;
        }

        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string guess = Path.Combine(profile, "Downloads");
        return _fs.DirectoryExists(guess) ? guess : profile;
    }

    /// <summary>Queue ONE item covering the whole selection, then jump to Downloads.</summary>
    [RelayCommand]
    private void ConfirmDepotDownload()
    {
        if (ActiveGame is not { } game) return;

        var selections = DepotPicks
            .Where(p => p is { IsSelected: true, CanDownload: true })
            .Select(p => new DepotSelection(p.DepotId, p.ManifestId, p.ManifestPath, p.Size)
            {
                FromAppId = p.FromAppId,
            })
            .ToList();
        if (selections.Count == 0) return;

        // Destination was chosen in select mode (so the space warning could report against it). Used
        // verbatim and captured by the job closure, so Pause/Resume and Retry reuse the same folder.
        string outDir = DepotOutDir;

        string name = string.IsNullOrWhiteSpace(game.Name) ? game.AppId.ToString(CultureInfo.InvariantCulture) : game.Name;
#pragma warning disable IDISP004 // returned DownloadItem is queue-owned and disposed by the queue
        _queue.Enqueue(_jobs.CreateDepotJob(game.AppId, name, selections, outDir));
#pragma warning restore IDISP004
        CancelDepotDownload();
        RequestShowDownloads?.Invoke();
    }

    /// <summary>Set by App: navigate to the Downloads page once a depot job is queued.</summary>
    public Action? RequestShowDownloads { get; set; }
}
