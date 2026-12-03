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
    // ── Depot / DLC breakdown (moved here from the Manage flyout) ───

    [ObservableProperty] private bool _isLoadingDepots;
    [ObservableProperty] private string? _depotError;

    /// <summary>True while inspecting a build that ISN'T the one Steam is running. The switches still
    /// work (they edit that build in place), but the change lands differently (saved immediately, Steam
    /// unaffected until Apply), so it's worth saying so.</summary>
    [ObservableProperty] private bool _editingInactiveBuild;

    // Unfiltered rows as BuildRows produced them. The public lists below are the SEARCHED view of these.
    // Filtering must never re-run BuildRows, which re-parses the lua and re-reads steamcmd.
    private IReadOnlyList<DepotRow> _allInLua = [];
    private IReadOnlyList<DepotRow> _allMissing = [];
    private IReadOnlyList<DepotRow> _allUnknown = [];

    [ObservableProperty] private IReadOnlyList<DepotRow> _inLua = [];
    [ObservableProperty] private IReadOnlyList<RestrictedCallRow> _restrictedCalls = [];
    [ObservableProperty] private bool _isRestrictedExpanded;
    [ObservableProperty] private IReadOnlyList<KernelIssueRow> _kernelIssues = [];
    [ObservableProperty] private string _kernelDeliverySummary = "";
    [ObservableProperty] private IReadOnlyList<DepotRow> _missing = [];
    [ObservableProperty] private IReadOnlyList<DepotRow> _unknown = [];

    /// <summary>Free-text filter over all three depot sections at once.</summary>
    [ObservableProperty] private string _depotSearchText = "";

    partial void OnDepotSearchTextChanged(string value)
    {
        ApplyDepotFilter();
        OnPropertyChanged(nameof(HasNoDepotMatches));
    }

    /// <summary>True when a search is active and matched nothing anywhere. Drives a "no matches" line so
    /// a filtered-to-empty table doesn't just look broken.</summary>
    public bool HasNoDepotMatches =>
        !string.IsNullOrWhiteSpace(DepotSearchText) && !IsLoadingDepots
        && InLua.Count == 0 && Missing.Count == 0 && Unknown.Count == 0;

    /// <summary>Re-slice the three sections from the unfiltered rows. Cheap: pure in-memory predicate.</summary>
    private void ApplyDepotFilter()
    {
        string q = DepotSearchText;
        InLua = _allInLua.Where(r => r.Matches(q)).ToList();
        Missing = _allMissing.Where(r => r.Matches(q)).ToList();
        Unknown = _allUnknown.Where(r => r.Matches(q)).ToList();
        OnPropertyChanged(nameof(HasNoDepotMatches));
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InLuaToggleLabel))]
    private bool _isInLuaExpanded = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MissingToggleLabel))]
    private bool _isMissingExpanded = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UnknownToggleLabel))]
    private bool _isUnknownExpanded;

    public int InLuaCount => InLua.Count;
    public int MissingCount => Missing.Count;
    public int UnknownCount => Unknown.Count;
    public bool HasInLua => InLua.Count > 0;
    public bool HasMissing => Missing.Count > 0;
    public bool HasUnknown => Unknown.Count > 0;
    public string InLuaToggleLabel => $"{(IsInLuaExpanded ? "▾" : "▸")} {Resources.Strings.Manage_Toggle_InLua}";
    public string MissingToggleLabel => $"{(IsMissingExpanded ? "▾" : "▸")} {Resources.Strings.Manage_Toggle_Missing}";
    public string UnknownToggleLabel => $"{(IsUnknownExpanded ? "▾" : "▸")} {Resources.Strings.Manage_Toggle_Unknown}";

    partial void OnInLuaChanged(IReadOnlyList<DepotRow> value)
    { OnPropertyChanged(nameof(InLuaCount)); OnPropertyChanged(nameof(HasInLua)); }
    partial void OnMissingChanged(IReadOnlyList<DepotRow> value)
    { OnPropertyChanged(nameof(MissingCount)); OnPropertyChanged(nameof(HasMissing)); }
    partial void OnUnknownChanged(IReadOnlyList<DepotRow> value)
    { OnPropertyChanged(nameof(UnknownCount)); OnPropertyChanged(nameof(HasUnknown)); }

    [RelayCommand] private void ToggleInLua() => IsInLuaExpanded = !IsInLuaExpanded;

    /// <summary>LT-UNLOCK-012 surface: count + visibility of the restricted-calls section.</summary>
    public bool HasRestrictedCalls => RestrictedCalls.Count > 0;

    // LT-UNLOCK-017: kernel-application surface. Visible when the lua carries ANY kernel-relevant
    // data — appliable tokens/stats/endpoints OR dead lines the kernel will silently ignore.
    public bool HasKernelSection => KernelIssues.Count > 0 || KernelDeliverySummary.Length > 0;
    public bool HasKernelIssues => KernelIssues.Count > 0;
    public bool HasKernelDelivery => KernelDeliverySummary.Length > 0;
    public string RestrictedCount => RestrictedCalls.Count.ToString(CultureInfo.InvariantCulture);
    public string RestrictedToggleLabel =>
        $"{(IsRestrictedExpanded ? "▾" : "▸")} {Resources.Strings.Builds_Restricted_Toggle}";
    [RelayCommand] private void ToggleRestricted() => IsRestrictedExpanded = !IsRestrictedExpanded;
    [RelayCommand] private void ToggleMissing() => IsMissingExpanded = !IsMissingExpanded;
    [RelayCommand] private void ToggleUnknown() => IsUnknownExpanded = !IsUnknownExpanded;

    /// <summary>Open a depot/DLC's SteamDB page (depot page for depots, app page for DLC).</summary>
    [RelayCommand]
    private static void OpenSteamDb(DepotRow row) => SteamService.OpenUrl(row.SteamDbUrl);

    /// <summary>
    /// Copy the GAME's app id. Takes no row: a <see cref="DepotRow"/> carries a depot id, a DLC app id
    /// and an owning-app id, but never the app id of the game whose page this is — that is page state.
    /// </summary>
    [RelayCommand]
    private void CopyAppId()
    {
        if (ActiveGame is not { } game) return;
        if (!Services.Platform.ClipboardHelper.CopyToClipboard(game.AppId.ToString(CultureInfo.InvariantCulture)))
            _toast.Show(Resources.Strings.Common_CopyAppId, Resources.Strings.Err_ClipboardBusy, error: true);
    }

    /// <summary>Pin/unpin one depot. Comments its setManifestid line in or out.</summary>
    [RelayCommand]
    private void ToggleLock(DepotRow row)
    {
        if (row.CanLock) EditLive(text => LuaEditor.SetDepotLocked(text, row.ToggleId, !row.IsLocked));
    }

    /// <summary>Switch one depot on/off. Comments its addappid (decryption key) line in or out.</summary>
    [RelayCommand]
    private void ToggleEnabled(DepotRow row)
    {
        if (row.CanEnable) EditLive(text => LuaEditor.SetDepotEnabled(text, row.ToggleId, !row.IsEnabled));
    }

    /// <summary>
    /// Apply a text edit to whichever lua the depot table is currently showing.
    ///
    /// <para>
    /// Two routes, because there are two different things on screen:
    /// </para>
    /// <list type="bullet">
    /// <item><b>The live lua</b> (the row Steam is running). Write the file Steam reads. If that row is
    /// the Default, the edit lands in the Default slot immediately: <see cref="RememberEditBase"/> skips
    /// the Default, so no edit base is parked, and the <see cref="LuaVault.SyncDefaultFromLive"/> inside
    /// the refresh below adopts the new bytes. If it's a BUILD or preset, an edit base IS parked, the
    /// header's "Save to &lt;name&gt;" appears, and that row stays selected and badged ACTIVE with an
    /// "unsaved" marker: see <see cref="ResolveActiveHash"/>, which exists because the row silently
    /// losing its ACTIVE state here is what used to dump the user back on the Default mid-edit.</item>
    /// <item><b>A build that isn't applied</b>. Write straight into that stored variant, keeping its
    /// name and build id. There's no live file to park a pending edit in (the live lua is a *different*
    /// variant), so this saves immediately; Steam is untouched until the user hits Apply.</item>
    /// </list>
    ///
    /// <para>
    /// Editing must never be routed to the live file while a non-live variant is displayed. The table
    /// on screen and the file being changed would be two different luas.
    /// </para>
    ///
    /// <para>
    /// <b>Two deliberate omissions, both reviewed. They look like oversights and aren't:</b>
    /// </para>
    /// <list type="bullet">
    /// <item><b>No Save step, and no undo, for a toggle on the Default.</b> The Default is the working
    /// copy, so flipping a switch rewrites the live lua and replaces the stored Default, discarding what
    /// was there. Keeping a state before experimenting is what "Save as preset" is for.</item>
    /// <item><b>No restart prompt anywhere on this page.</b> OST/BST watch <c>config/stplug-in</c>, so
    /// rewriting the live lua applies it immediately. <see cref="Apply"/> and <see cref="SaveEdit"/> used
    /// to prompt; none of them do now, and a modal on every switch flip would have been unusable anyway.</item>
    /// </list>
    /// </summary>
    private void EditLive(Func<string, string> edit)
    {
        if (ActiveGame is not { } game) return;

        bool editingLive = SelectionDescribesLive;
        var target = SelectedVariant?.Variant;

        string before = editingLive || target is null
            ? _vault.ReadLiveText(game.AppId)
            : _vault.ReadText(game.AppId, target.Hash);
        if (string.IsNullOrEmpty(before)) return;

        string after = edit(before);
        if (string.Equals(after, before)) return; // already in that state. Don't churn the file or the UI

        // Suppress from BEFORE the write: both write paths raise VaultChanged, whose handler refreshes
        // the variants and reselects, which would fire its own spinner-showing reload before we got to
        // guard it. Only the redundant depot reloads are held off; one quiet pass runs at the end.
        bool ok;
        string? newHash = null;
        _suppressDepotReload = true;
        try
        {
            if (editingLive || target is null)
            {
                RememberEditBase(game.AppId);
                ok = _vault.WriteLive(game.AppId, after);
            }
            else
            {
                var updated = _vault.UpdateVariant(game.AppId, target.Hash, after);
                ok = updated is not null;
                newHash = updated?.Hash; // content-addressed: editing renames the stored file
            }
            if (ok) RefreshVariants();
        }
        finally { _suppressDepotReload = false; }

        if (!ok)
        {
            _toast.ShowError(Resources.Strings.Builds_Title, Resources.Strings.Builds_Save_Failed);
            return;
        }

        // Follow the edited variant to its new hash, or the switcher would snap back to the active build
        // and the user would watch their selection jump away mid-edit.
        if (newHash is not null)
            SelectedVariant = Variants.FirstOrDefault(v => string.Equals(v.Hash, newHash)) ?? SelectedVariant;

        _ = LoadDepotsAsync(quiet: true);
    }

    /// <summary>
    /// Record which variant the live lua is about to diverge FROM, so Save can put the edit back where it
    /// came from. Must run BEFORE the write: afterwards the bytes match nothing and the origin is lost.
    /// A no-op once already diverged: the base is the variant the run of edits started at, not the last
    /// one touched.
    ///
    /// <para>
    /// The DEFAULT is deliberately never a base. It isn't a saved thing you write back to. It's the
    /// working copy, and it follows the live lua on its own (<see cref="LuaVault.SyncDefaultFromLive"/>).
    /// Setting it as a base would both offer a pointless "Save to Default" button and, worse, park an
    /// EditBaseHash that makes the sync skip its own slot.
    /// </para>
    /// </summary>
    private void RememberEditBase(long appId)
    {
        if (_vault.GetActiveVariant(appId) is { Kind: not LuaVariantKind.Default } current)
            _vault.SetEditBase(appId, current.Hash);
    }

    /// <summary>
    /// Compare the SELECTED variant's lua against the app's real depots + declared DLC. "In lua" =
    /// anything the lua adds (keyed depot OR keyless DLC entitlement). "Missing" = real depots/DLC the
    /// lua omits. "Unknown" = broken/0-byte/shared/unnamed noise.
    /// </summary>
    /// <param name="quiet">
    /// True when re-reading after a depot switch. The rows are already on screen and every input is
    /// cached in memory. Blanking the table and showing "Loading depot info…" because a checkbox
    /// changed just makes the list flash. Leaves the current rows visible and swaps them at the end.
    /// </param>
    private async Task LoadDepotsAsync(bool quiet = false)
    {
        long token = ++_depotLoadToken;
        if (ActiveGame is not { } game)
        {
            ClearDepotRows();
            return;
        }

        DepotError = null;
        if (!quiet)
        {
            IsLoadingDepots = true;
            _allInLua = []; _allMissing = []; _allUnknown = [];
            InLua = []; Missing = []; Unknown = [];
            LatestBuildLabel = null;
        }

        long appId = game.AppId;

        // Every variant is editable: the live one via the live lua, any other one in place. Only the
        // ROUTE differs (see EditLive), so this just drives the explanatory note.
        bool editingLive = SelectionDescribesLive;
        EditingInactiveBuild = !editingLive;

        var lua = await ParseSelectedLuaAsync(appId, editingLive);

        if (token != _depotLoadToken) return; // user moved on

        var info = await _depotInfo.GetAsync(game.AppId);
        if (token != _depotLoadToken) return;

        if (info is null)
        {
            DepotError = Resources.Strings.Manage_DepotError;
            IsLoadingDepots = false;
            return;
        }

        if (info.PublicBuildId is not null)
            LatestBuildLabel = string.Format(Resources.Strings.Builds_LatestBuild, info.PublicBuildId);

        BuildRows(info, lua);
        IsLoadingDepots = false;

        await ResolveUnnamedDlcNamesAsync(info, lua, token);
    }

    /// <summary>Blank every depot row and the error line, when there's no game to describe.</summary>
    private void ClearDepotRows()
    {
        // Clear the unfiltered rows too: leaving them would let a later filter pass resurrect the
        // previous game's depots.
        _allInLua = []; _allMissing = []; _allUnknown = [];
        InLua = []; Missing = []; Unknown = []; DepotError = null; IsLoadingDepots = false;
    }

    /// <summary>Parse the lua the depot table should describe — the live file, or a stored variant —
    /// off the UI thread.</summary>
    private Task<LuaContents?> ParseSelectedLuaAsync(long appId, bool editingLive)
    {
        // Read from wherever the edits GO. For a preset that isn't applied that's its stored copy. The
        // point of the switcher, inspecting one before committing to it. For the live row it must be the
        // live file: mid-edit the stored copy is the PRE-edit bytes, and describing those put the switches
        // back the way they were before the user touched them (see SelectionDescribesLive).
        string? storedHash = editingLive ? null : SelectedVariant!.Hash;

        return Task.Run(() =>
        {
            if (storedHash is not null)
                return ParseVariant(appId, storedHash);
            return _vault.LivePath(appId) is { } live ? LuaFileParser.Parse(live, appId) : null;
        });
    }

    /// <summary>Name unnamed DLC rows, then rebuild the table once the caches are populated.</summary>
    private async Task ResolveUnnamedDlcNamesAsync(AppDepotInfo info, LuaContents? lua, long token)
    {
        // Lazily resolve any DLC still showing "DLC <id>" via appdetails (throttled, persisted), then
        // rebuild rows. Covers both depot-backed DLC and store-only DLC from listofdlc.
        var named = Declarations(lua).Where(e => e.Value.Comment is not null).Select(e => e.Key).ToHashSet();
        var unnamedDlc = info.Depots.Where(d => d.DlcAppId is not null).Select(d => d.DlcAppId!.Value)
            .Concat(info.DlcIds).Distinct()
            .Where(a => _appList.GetName(a) is null && _appInfo.GetCached(a)?.Name is null && !named.Contains(a))
            .ToList();

        if (unnamedDlc.Count > 0)
        {
            await Parallel.ForEachAsync(unnamedDlc, new ParallelOptions { MaxDegreeOfParallelism = 4 },
                async (id, _) => await _appInfo.ResolveAsync(id));
            if (token == _depotLoadToken) BuildRows(info, lua); // caches now populated
        }
    }

    /// <summary>
    /// Every id the lua declares, active or switched off, keyed by id. Disabled entries have to be
    /// included or a depot the user just switched off would drop out of "In lua" and take its switch
    /// with it. The row has to stay put so it can be switched back on.
    /// </summary>
    /// <summary>
    /// Add depots the lua declares that Steam's app info never mentioned, so they still appear (and stay
    /// downloadable) instead of silently vanishing.
    /// </summary>
    /// <remarks>
    /// <para>Some apps require a Steam access token this app doesn't hold. steamcmd answers those with
    /// <c>"_missing_token": true</c> and a <b>null</b> depots block — no depot list at all, not an empty
    /// one. Risk of Rain 2, NBA 2K27, Touhou Luna Nights, Soundpad and Beam Eye Tracker all behave this
    /// way. Without this the whole page came up blank with nothing explaining why, because "In lua" is
    /// the intersection of the declarations and a depot list that was never delivered.</para>
    ///
    /// <para>Nothing is lost by falling back: the lua already carries every input a download needs — the
    /// depot id, its decryption key, and a manifest id (usually a commented pin). Only <b>size</b> is
    /// missing, so these rows show no MB and contribute nothing to the free-space estimate.</para>
    ///
    /// <para>Applied per id rather than only when the whole fetch came back empty, so it equally covers a
    /// single depot the app info happens to omit.</para>
    /// </remarks>
    private static void AddDeclaredButUnlisted(
        List<ContentDepot> items, Dictionary<long, LuaEntry> declared, long baseAppId,
        HashSet<long> depotDlcIds)
    {
        var known = items.Select(d => d.Id).ToHashSet();

        foreach (var (id, entry) in declared)
        {
            // Already covered, either as a real depot or as the DLC app id behind one.
            if (known.Contains(id) || depotDlcIds.Contains(id)) continue;

            // The base app's own addappid line is the app key, not a depot — downloading it is meaningless.
            if (id == baseAppId) continue;

            // A key means content; without one it's a store entitlement, which is what DlcAppId marks.
            bool isDepot = entry.HasKey;

            // Shared redistributables are only identifiable from the lua's comment here, and it matters:
            // FromAppId is what keeps them off the default selection (they're usually already installed).
            long? fromAppId = isDepot ? SharedOwnerFromComment(entry.Comment) : null;

            // The lua's own setManifestid size, when it has one: without it these rows report 0 bytes,
            // which understates the download total and leaves the free-space warning blind.
            items.Add(new ContentDepot(id, entry.SizeOnDisk ?? 0, isDepot ? null : id,
                fromAppId is not null,
                Os: null, Language: isDepot ? LanguageFromComment(entry.Comment) : null)
            { FromAppId = fromAppId });
        }
    }

    /// <summary>
    /// Steam's language codes, as they appear in a depot's <c>config.language</c>. Used to recognise a
    /// synthesized depot's language from its lua comment, which is the only clue available when Steam
    /// withheld the app info — without it a "Schinese" depot reads as language-neutral and is selected
    /// for everyone.
    /// </summary>
    private static readonly HashSet<string> SteamLanguageCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        "arabic", "bulgarian", "schinese", "tchinese", "czech", "danish", "dutch", "english", "finnish",
        "french", "german", "greek", "hungarian", "indonesian", "italian", "japanese", "koreana",
        "norwegian", "polish", "portuguese", "brazilian", "romanian", "russian", "spanish", "latam",
        "swedish", "thai", "turkish", "ukrainian", "vietnamese",
    };

    /// <summary>The Steam language code a lua comment names, or null if it names something else.</summary>
    private static string? LanguageFromComment(string? comment)
    {
        if (string.IsNullOrWhiteSpace(comment)) return null;
        foreach (string word in comment.Split([' ', '	', '(', ')', ',', '-', ':'],
                     StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (SteamLanguageCodes.TryGetValue(word, out string? code)) return code.ToLowerInvariant();
        return null;
    }

    /// <summary>Owning app id from a lua comment like "VC 2019 Redist (Shared from App 228980)".</summary>
    private static long? SharedOwnerFromComment(string? comment) =>
        comment is not null && SharedFromAppRegex().Match(comment) is { Success: true } m
        && long.TryParse(m.Groups["owner"].Value, CultureInfo.InvariantCulture, out long owner)
            ? owner
            : null;

    [GeneratedRegex(@"Shared\s+from\s+App\s+(?<owner>\d+)", RegexOptions.IgnoreCase, 500)]
    private static partial Regex SharedFromAppRegex();

    private static Dictionary<long, LuaEntry> Declarations(LuaContents? lua)
    {
        var all = new Dictionary<long, LuaEntry>();
        if (lua is null) return all;
        foreach (var e in lua.DisabledEntries) all[e.Id] = e;
        foreach (var e in lua.Entries) all[e.Id] = e;   // an active line wins over a commented one
        return all;
    }

    /// <summary>Parse a stored variant by copying it out to a temp file (LuaFileParser reads paths).</summary>
    private LuaContents? ParseVariant(long appId, string? hash)
    {
        if (hash is null) return null;
        string tmp = Path.Combine(Path.GetTempPath(), $"luabuilds_{Guid.NewGuid():N}.lua");
        try
        {
            _fs.WriteAllText(tmp, _vault.ReadText(appId, hash));
            return LuaFileParser.Parse(tmp, appId);
        }
        catch { return null; }
        finally { try { _fs.DeleteFile(tmp); } catch { /* best effort */ } }
    }

    /// <summary>
    /// Split depots three ways: In-lua (declared), Missing (real depots the lua lacks), and Unknown
    /// (noise. Unnamed DLC, 0-byte/broken depots, shared redists). DLC named from the caches.
    /// </summary>
    private void BuildRows(AppDepotInfo info, LuaContents? lua)
    {
        // LT-UNLOCK-012 surface: every restricted/unknown call the lua carries, metadata only —
        // function, state, line, arg shape. Values never leave the file (the model never had them).
        RestrictedCalls = lua?.Restricted
            .Select(c => new RestrictedCallRow(
                c.Function,
                StateLabel(c.State),
                c.Line,
                c.ArgCount,
                c.ArgsSha256 is { Length: >= 12 } h ? h[..12] : null,
                c.Commented))
            .ToList() ?? [];
        OnPropertyChanged(nameof(HasRestrictedCalls));
        OnPropertyChanged(nameof(RestrictedCount));
        OnPropertyChanged(nameof(RestrictedToggleLabel));

        // LT-UNLOCK-017: what the kernel WILL apply (typed values) + what it will silently drop.
        KernelIssues = lua?.KernelIssues
            .Select(i => new KernelIssueRow(i.Function, i.Line, KernelIssueExplanation(i.Kind)))
            .ToList() ?? [];
        KernelDeliverySummary = lua is null ? "" : BuildDeliverySummary(lua);
        OnPropertyChanged(nameof(HasKernelSection));
        OnPropertyChanged(nameof(HasKernelIssues));
        OnPropertyChanged(nameof(HasKernelDelivery));

        var declared = Declarations(lua);
        var active = lua?.Entries.Select(e => e.Id).ToHashSet() ?? [];
        long baseAppId = lua?.BaseAppId ?? info.AppId;
        var luaNames = declared.Where(kv => kv.Value.Comment is not null)
            .ToDictionary(kv => kv.Key, kv => kv.Value.Comment!);

        var items = CollectDepotItems(info, declared, baseAppId);

        DepotRow Row(ContentDepot d) => BuildDepotRow(d, declared, active, baseAppId, luaNames);

        bool DlcNameKnown(long dlcId) =>
            _appList.GetName(dlcId) is not null || _appInfo.GetCached(dlcId)?.Name is not null || luaNames.ContainsKey(dlcId);

        // In lua = the lua declares this id (a keyed depot OR a keyless DLC entitlement) or its DLC app
        // id, including declarations the user has switched off, so they can switch them back on.
        bool IsInLua(ContentDepot d) => declared.ContainsKey(d.Id) || (d.DlcAppId is { } a && declared.ContainsKey(a));

        // Unknown = noise to tuck away: shared redists, unnamed DLC, or 0-byte/broken depots.
        bool IsUnknown(ContentDepot d) =>
            d.IsShared
            || (d.IsDlc && !DlcNameKnown(d.DlcAppId!.Value))
            || (!d.IsDlc && d.Size == 0);

        _allInLua = items.Where(IsInLua).Select(Row).ToList();
        _allMissing = items.Where(d => !IsInLua(d) && !IsUnknown(d)).Select(Row).ToList();
        _allUnknown = items.Where(d => !IsInLua(d) && IsUnknown(d)).Select(Row).ToList();
        ApplyDepotFilter();
    }

    /// <summary>The depot list the three sections split: real depots, depot-less DLC entitlements, and
    /// depots the lua declares that Steam's app info never listed.</summary>
    private static List<ContentDepot> CollectDepotItems(
        AppDepotInfo info, Dictionary<long, LuaEntry> declared, long baseAppId)
    {
        // Unified comparison set: every real depot + every declared DLC that has no depot of its own
        // (store-only entitlements). Without the latter, keyless entitlement DLC would vanish.
        var items = new List<ContentDepot>(info.Depots);
        var depotDlcIds = info.Depots.Where(d => d.DlcAppId is not null).Select(d => d.DlcAppId!.Value).ToHashSet();
        items.AddRange(info.DlcIds
            .Where(dlcId => !depotDlcIds.Contains(dlcId))
            .Select(dlcId => new ContentDepot(dlcId, 0, dlcId, IsShared: false, Os: null, Language: null)));

        AddDeclaredButUnlisted(items, declared, baseAppId, depotDlcIds);
        return items;
    }

    /// <summary>One table row for one depot: display name, meta line, SteamDB link, switch state.</summary>
    private DepotRow BuildDepotRow(ContentDepot d, Dictionary<long, LuaEntry> declared,
        HashSet<long> active, long baseAppId, Dictionary<long, string> luaNames)
    {
        // Prefer a real Steam name; fall back to the lua comment (e.g. "VC 2022 Redist").
        string? steamName = d.DlcAppId is { } dlcId ? (_appList.GetName(dlcId) ?? _appInfo.GetCached(dlcId)?.Name) : null;
        string fallback;
        if (d.IsDlc)
            fallback = string.Format(Resources.Strings.Manage_DlcName, d.DlcAppId);
        else
            fallback = d.IsShared ? Resources.Strings.Manage_SharedDepot : Resources.Strings.Manage_Depot;
        string title =
            steamName
            ?? luaNames.GetValueOrDefault(d.Id)
            ?? fallback;

        var meta = new List<string> { d.Id.ToString(CultureInfo.InvariantCulture) };
        if (d.Size > 0) meta.Add(FormatSize(d.Size));
        if (!string.IsNullOrWhiteSpace(d.Os)) meta.Add(PrettyOs(d.Os));
        if (!string.IsNullOrWhiteSpace(d.Language)) meta.Add(d.Language);

        string url = d.DlcAppId is { } dlc
            ? $"https://steamdb.info/app/{dlc}/"
            : $"https://steamdb.info/depot/{d.Id}/";

        // The switches act on the id the lua actually DECLARES. For a DLC that's the DLC app id, not
        // the depot id. Toggling the depot id would rewrite a line that doesn't exist.
        long declId = declared.ContainsKey(d.Id) ? d.Id : d.DlcAppId ?? d.Id;
        declared.TryGetValue(declId, out var entry);
        bool inLua = entry is not null;

        return new DepotRow(d.Id, title, string.Join("  ·  ", meta), d.IsDlc, d.IsShared, url,
            entry?.ManifestId, entry?.CommentedManifestId, d.PublicManifestId,
            IsInLua: inLua,
            IsEnabled: active.Contains(declId),
            CanToggle: inLua,   // anything the lua declares can be switched, in any variant
            IsBaseApp: declId == baseAppId)
        {
            ToggleId = declId,
            Size = d.Size,
            Os = d.Os,
            Language = d.Language,
            FromAppId = d.FromAppId,
            LuaSize = entry?.SizeOnDisk ?? 0,
        };
    }

    private static string PrettyOs(string os) => os switch
    {
        "windows" => "Windows",
        "macos" or "macosx" => "macOS",
        "linux" => "Linux",
        _ => os
    };

    private static string FormatSize(long bytes)
    {
        if (bytes <= 0) return "";
        double gb = bytes / 1024d / 1024d / 1024d;
        if (gb >= 1) return $"{gb:0.##} GB";
        double mb = bytes / 1024d / 1024d;
        return $"{mb:0.#} MB";
    }

    private void OnUi(Action action) => _ui.Post(action);

    private static string BuildDeliverySummary(LuaContents lua)
    {
        if (lua.DepotTokens.Count == 0 && lua.StatOverrides.Count == 0 && lua.ETicketEndpoints.Count == 0)
            return "";
        return string.Format(CultureInfo.InvariantCulture, Resources.Strings.Builds_Kernel_Delivery,
            lua.DepotTokens.Count, lua.StatOverrides.Count, lua.ETicketEndpoints.Count);
    }

    private static string KernelIssueExplanation(LuaKernelIssueKind kind) => kind switch
    {
        LuaKernelIssueKind.AppIdNotInteger => Resources.Strings.LuaIssue_AppIdNotInteger,
        LuaKernelIssueKind.AppIdOutOfRange => Resources.Strings.LuaIssue_AppIdOutOfRange,
        LuaKernelIssueKind.TokenNotNumeric => Resources.Strings.LuaIssue_TokenNotNumeric,
        LuaKernelIssueKind.TokenOutOfRange => Resources.Strings.LuaIssue_TokenOutOfRange,
        LuaKernelIssueKind.SteamIdNotNumeric => Resources.Strings.LuaIssue_SteamIdNotNumeric,
        LuaKernelIssueKind.SteamIdOutOfRange => Resources.Strings.LuaIssue_SteamIdOutOfRange,
        _ => Resources.Strings.LuaIssue_AppIdNotInteger,
    };

    private static string StateLabel(LuaFunctionState state) => state switch
    {
        LuaFunctionState.EditableRestricted => Resources.Strings.LuaState_EditableRestricted,
        LuaFunctionState.ConservedRestricted => Resources.Strings.LuaState_ConservedRestricted,
        LuaFunctionState.Blocked => Resources.Strings.LuaState_Blocked,
        LuaFunctionState.Unknown => Resources.Strings.LuaState_Unknown,
        LuaFunctionState.Incompatible => Resources.Strings.LuaState_Incompatible,
        _ => Resources.Strings.LuaState_Unknown,
    };
}
