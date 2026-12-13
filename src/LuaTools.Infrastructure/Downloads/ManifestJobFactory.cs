using System.IO;
using LuaTools.Application.Sources;
using LuaTools.Domain;
using Microsoft.Extensions.Logging;

using System.Globalization;
namespace LuaTools.Infrastructure.Downloads;

/// <summary>
/// Builds the <see cref="DownloadJob"/>s for every in-scope download: game manifests, DLC generation
/// and Denuvo fixes.
/// </summary>
/// <remarks>
/// This is the convergence point for what used to be three separate download+install implementations:
/// <c>AddViewModel.DownloadFromSourceAsync</c>, <c>PluginAddService.DownloadAsync</c> and
/// <c>HttpServerService.DownloadAndInstallAsync</c>. The Hubcap-vs-lua.tools branch, the ZIP byte
/// sniff (previously copy-pasted into three files) and the staged-file cleanup now exist exactly once.
/// </remarks>
public partial class ManifestJobFactory(
    LuaToolsApiClient api,
    HubcapService hubcap,
    SettingsService settings,
    LuaInstaller installer,
    SteamLibraryService library,
    IToastService toast,
    DepotDownloaderService depotTool,
    SteamDepotInfo depotInfo,
    SteamAutoCrackService sac,
    AppliedFixIndexService fixIndex,
    Sources.ManifestFetchChain fetchChain,
    LuaTools.Application.Abstractions.IUiMarshaller? uiMarshaller = null,
    IFileSystem? fs = null,
    IClock? clock = null,
    IAppStrings? strings = null,
    AppManifestStore? acfStore = null,
    Microsoft.Extensions.Logging.ILogger<ManifestJobFactory>? log = null,
    ManiLuaHubService? maniluahub = null,
    Sources.SourcePackRegistry? packs = null,
    Sources.PackSourceService? packSources = null,
    Sources.RyuuService? ryuu = null,
    Sources.ManifestDexService? manifestDex = null,
    Network.SteamToolsService? steamTools = null,
    Sources.LocalFolderService? local = null,
    ISteamKitGateway? steamKit = null,
    Operations.OperationJournalStore? journalStore = null)
{
    private readonly IFileSystem _fs = fs ?? PhysicalFileSystem.Instance;
    private readonly IClock _clock = clock ?? SystemClock.Instance;
    private readonly IAppStrings _strings = strings ?? NullAppStrings.Instance;
    private readonly AppManifestStore? _acfStore = acfStore;
    private readonly Microsoft.Extensions.Logging.ILogger<ManifestJobFactory>? _log = log;
    private readonly Operations.OperationJournalStore? _journal = journalStore;

    /// <summary>The native depot engine, built lazily on first use — only when a depot run actually
    /// reaches the download phase (manifest/key resolution doesn't need it). Null when no SteamKit
    /// gateway was injected (tests, CLI without the session).</summary>
    private SteamKitDepotDownloader? _nativeDepots;
    private SteamKitDepotDownloader? NativeDepots =>
        steamKit is null ? null : _nativeDepots ??= new SteamKitDepotDownloader(steamKit, _fs);

    /// <summary>Port fallback for the static helpers (public/internal surface called without an instance).</summary>
    private static readonly IFileSystem StaticFs = PhysicalFileSystem.Instance;

    /// <summary>The pack-declared source registered under <paramref name="name"/>, if any. Re-reads the
    /// folder on an empty catalog so a queue-restored job resolves its pack even when no ResolveAsync
    /// ran yet this session.</summary>
    private PackSource? ResolvePack(string name)
    {
        if (packs is null || packSources is null) return null;
        if (packs.Sources.Count == 0)
            packs.Reload(SourceMeta.All.Keys.ToList());
        // DepotManifest sources feed the manifest chain, never a game download: matching one here
        // would route a per-depot address to a fetch that fills only {appid}.
        return packs.Sources.FirstOrDefault(x => x.Kind is not SourceKind.DepotManifest
            && string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The keyless lua+key.vdf registries in fallback order — ManiLuaHub first (bigger
    /// indexed corpus), then steamtools.games (mints on demand via /api/generate).</summary>
    private IEnumerable<IKeylessRegistryApi> Registries()
    {
        if (maniluahub is not null) yield return maniluahub;
        if (steamTools is not null) yield return steamTools;
    }

    // ── Phase 2: budget, now that the sizes are real ─────────────────────────────────────────────
    // Refuse up front rather than part-way through. The downloader pre-allocates every file at its
    // full size BEFORE fetching a byte, so a short disk fails almost immediately — but only after it
    // has already created multi-GB of zero-filled files. Checking here also gives a message that says
    // what's actually wrong instead of a raw allocation error.
    private static void CheckDepotBudget(DownloadItem item, List<DepotSelection> resolved, string outDir,
        IAppStrings strings)
    {
        long needed = resolved.Where(s => !item.CompletedDepots.Contains(s.DepotId)).Sum(s => s.Size);
        if (needed > 0 && DepotDownloaderService.FreeSpaceFor(outDir) is { } free && free < needed)
            throw new DownloadAbortedException(string.Format(CultureInfo.CurrentCulture,
                strings.Get(StringKey.Depot_Err_NoSpace), ByteFormat.Size(needed), ByteFormat.Size(free)));
    }

}
