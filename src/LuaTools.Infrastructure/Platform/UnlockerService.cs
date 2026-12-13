using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using LuaTools.Domain;
using LuaTools.Infrastructure.Security;

using System.Globalization;
namespace LuaTools.Infrastructure.Platform;

/// <summary>
/// Manages the mutually-exclusive Steam unlockers (OpenSteamTools / BetterSteamTools / Custom). Only
/// one is active at a time. Each managed mode resolves its own build, verifies files by sha256, and
/// installs into the Steam root; Custom downloads and verifies nothing, since the user owns those
/// files. Switching overwrites shared files but doesn't delete the previous mode's leftovers. The
/// active mode persists in settings.
/// </summary>
public partial class UnlockerService(SteamService steam, SettingsService settings, CacheService cache, GithubProxy gh,
    IClock? clock = null, IFileSystem? fs = null, IAppStrings? strings = null,
    ToolVersionPins? pins = null, IPlatformPaths? paths = null,
    Operations.OperationJournalStore? journalStore = null)
{
    private readonly ToolVersionPins _pins = pins ?? ToolVersionPins.Empty;
    private readonly IPlatformPaths? _paths = paths;

    /// <summary>DEBT-004 operation journal — null only when no platform paths are injected
    /// (legacy tests), in which case operations run unjournaled exactly as before.</summary>
    internal Operations.OperationJournalStore? JournalStore { get; } =
        journalStore ?? (paths is not null ? new Operations.OperationJournalStore(System.IO.Path.Combine(paths.DataDir, "journal")) : null);

    /// <summary>Interrupted operations visible to recovery. IO/parse failures degrade to an empty
    /// scan rather than breaking startup; individual corrupt journals are already skipped by the store.</summary>
    public IReadOnlyList<Operations.OperationRecord> ScanInterruptedOperations()
    {
        try { return JournalStore?.ScanInterrupted() ?? []; }
        catch { return []; }
    }

    /// <summary>Mark the interrupted operation as superseded only after its replacement journal exists.
    /// A lineage-write failure must not block recovery: the original then remains visible, which is noisy
    /// but fail-safe, whereas hiding it without a replacement would lose the only recovery evidence.</summary>
    private void MarkRecoveryStarted(string? recoveryOf, string action, Operations.OperationJournal? journal)
    {
        if (recoveryOf is null || journal is null || JournalStore is null) return;
        try { JournalStore.TryMarkRecoveryStarted(recoveryOf, action, journal.Id, _clock); }
        catch { /* best-effort lineage — see above */ }
    }

    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    // S6444: config files are user-controlled input — bound every match so a hostile toml can't ReDoS the UI thread.
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(200);
    private static readonly Regex PathsKeyRegex = new(@"^paths\s*=", RegexOptions.None, RegexTimeout);
    private static readonly Regex BracketEndRegex = new(@"\[\s*$", RegexOptions.None, RegexTimeout);
    private static readonly Regex AnyTableHeaderRegex = new(@"^\[[^\[].*\]", RegexOptions.None, RegexTimeout);
    private static readonly Regex EnabledKeyRegex = new(@"^enabled\s*=", RegexOptions.None, RegexTimeout);
    private static readonly Regex EnabledValueRegex = new(@"^enabled\s*=\s*(?<val>\w+)", RegexOptions.None, RegexTimeout);

    // Per-mode cache of the GitHub release so re-opening the page doesn't hammer the API
    // (unauthenticated GitHub allows only 60 req/hr per IP). The "Check for updates" button forces a
    // fresh fetch (30s cooldown) for anyone who wants certainty sooner.
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(5);
    private readonly IClock _clock = clock ?? SystemClock.Instance;
    private readonly IFileSystem _fs = fs ?? PhysicalFileSystem.Instance;
    private readonly IAppStrings _strings = strings ?? NullAppStrings.Instance;

    private readonly Dictionary<UnlockerMode, (GithubRelease release, DateTime fetchedAt)> _releaseCache = new();
    private readonly Dictionary<UnlockerMode, (UpdateManifest manifest, DateTime fetchedAt)> _manifestCache = new();

    /// <summary>BetterSteamTools publishes its version + payload hash here instead of via the releases
    /// API. See <see cref="FetchUpdateManifestAsync"/>.</summary>
    private const string BstManifestUrl = AppConfig.BstManifestUrl;

    private IReadOnlyList<ModeDefinition>? _modes;

    /// <summary>Mode catalog with localized names/descriptions — built on first access so the
    /// <see cref="IAppStrings"/> seam (resolved in the ctor) is already in place.</summary>
    public IReadOnlyList<ModeDefinition> Modes => _modes ??= BuildModes();

    private IReadOnlyList<ModeDefinition> BuildModes() =>
    [
        // Our fork of OpenSteamTool. The dll/zip identifiers stay the upstream "OpenSteamTool" names.
        // They're real download and file targets inherited from the fork, and renaming them breaks
        // install. Only the mode's DisplayName is the new brand.
        new ModeDefinition(UnlockerMode.Bst, "BetterSteamTools",
            Description: _strings.Get(StringKey.Mode_Desc_Bst),
            Kind: ModeKind.Zip,
            Owner: "madoiscool", Repo: "BetterSteamTools",
            FixedTag: null,
            PlaceFiles: ["dwmapi.dll", "xinput1_4.dll", "OpenSteamTool.dll"],
            ZipAssetPattern: "OpenSteamTool-{version}-Release.zip",
            UpdateManifestUrl: BstManifestUrl),

        // Opt-out: the user installs and updates their own unlocker, and we place/verify nothing.
        new ModeDefinition(UnlockerMode.Custom, _strings.Get(StringKey.Mode_Name_Custom),
            Description: _strings.Get(StringKey.Mode_Desc_Custom),
            Kind: ModeKind.Manual,
            Owner: "", Repo: "",
            FixedTag: null,
            PlaceFiles: [],
            ZipAssetPattern: null),
    ];

    private ModeDefinition Def(UnlockerMode mode) => Modes.First(m => m.Mode == mode);

    /// <summary>The currently-active mode (the last one installed/selected), or null if none yet.</summary>
    public UnlockerMode? SelectedMode =>
        Enum.TryParse(settings.SelectedMode, out UnlockerMode m) ? m : null;

    /// <summary>Short display name of the active mode for status UI; null if none selected/detected yet.</summary>
    public string? SelectedModeDisplayName =>
        SelectedMode is { } m ? Def(m).DisplayName : null;

    /// <summary>
    /// Make sure the active BST install is watching <c>config/stplug-in</c>, so luas written there
    /// hot-reload instead of needing a Steam restart.
    /// </summary>
    /// <remarks>
    /// The app no longer tells users to restart Steam after a lua change, because OST/BST re-read any
    /// directory listed in <c>opensteamtool.toml</c>'s <c>[lua] paths</c>. That makes this registration
    /// load-bearing rather than a nicety: previously it ran only inside <see cref="InstallAsync"/>, so a
    /// user who set their unlocker up outside this app got neither hot-reload nor restart advice.
    ///
    /// Safe to call repeatedly — the underlying edit is targeted, comment-preserving and append-only, and
    /// no-ops when the path is already present. Skipped for <c>Custom</c>, whose unlocker we know nothing
    /// about, and when no mode is selected.
    /// </remarks>
    public void EnsureLuaPathRegistered()
    {
        if (SelectedMode is not UnlockerMode.Bst) return;
        if (steam.EffectivePath is not { } root) return;
        try { EnsureOpenSteamToolLuaPath(root); } catch { /* config tweak is best-effort */ }
    }

}
