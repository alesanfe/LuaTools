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
public class ManifestJobFactory(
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
    ISteamKitGateway? steamKit = null)
{
    private readonly IFileSystem _fs = fs ?? PhysicalFileSystem.Instance;
    private readonly IClock _clock = clock ?? SystemClock.Instance;
    private readonly IAppStrings _strings = strings ?? NullAppStrings.Instance;
    private readonly AppManifestStore? _acfStore = acfStore;
    private readonly Microsoft.Extensions.Logging.ILogger<ManifestJobFactory>? _log = log;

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

    // ── Job builders ─────────────────────────────────────────────────

    /// <summary>A base-game manifest from a named source (Hubcap uses the user's own key).</summary>
    public DownloadJob CreateManifestJob(
        long appId, string? gameName, string sourceName, bool needsKey,
        Func<DownloadedFile, DownloadItem, CancellationToken, Task<bool>>? confirm = null,
        Action<DownloadItem, JobResult?>? onFinished = null,
        Action? onReveal = null)
    {
        string title = gameName ?? appId.ToString(CultureInfo.InvariantCulture);
        // A pack source is fetched straight from the url its file declares — a pack changes where a
        // file comes from, never what is done with it. Resolved lazily so a queue-restored job works
        // even before any ResolveAsync ran this session.
        // Resolved regardless of the row's keyed flag: a pack source carrying an auth block is
        // keyed AND pack-fetched — the pack route must win, or the row would go to Hubcap by name
        // collision with the old needsKey switch below.
        PackSource? pack = ResolvePack(sourceName);
        string subtitle = pack?.DisplayName ?? SourceMeta.Get(sourceName).DisplayName ?? sourceName;
        return new DownloadJob(
            DownloadKind.Manifest,
            $"manifest:{appId}",
            appId,
            title,
            subtitle,
            CoverCache.GetLocalPath(appId),
            (_, progress, ct) => (needsKey, sourceName) switch
            {
                _ when pack is not null => packSources!.FetchAsync(pack, appId, progress, ct),
                (_, Sources.LocalFolderService.SourceName) when local is not null =>
                    local.FetchAsync(appId, ct),
                (true, _) => hubcap.DownloadManifestAsync(appId.ToString(CultureInfo.InvariantCulture), settings.HubcapApiKey ?? "", progress, ct),
                // Ryuu with the user's own auth key goes DIRECT to generator.ryuu.lol — the same
                // manifest, on the user's ~50/day quota instead of the shared lua.tools 25/day one.
                (_, Sources.RyuuService.SourceName) when ryuu is not null && !string.IsNullOrEmpty(settings.RyuuApiKey) =>
                    ryuu.DownloadManifestAsync(appId.ToString(CultureInfo.InvariantCulture), settings.RyuuApiKey, progress, ct),
                (_, ManiLuaHubService.SourceName) when maniluahub is not null =>
                    maniluahub.DownloadManifestAsync(appId.ToString(CultureInfo.InvariantCulture), progress, ct),
                (_, Network.SteamToolsService.SourceName) when steamTools is not null =>
                    steamTools.DownloadManifestAsync(appId.ToString(CultureInfo.InvariantCulture), progress, ct),
                _ => api.DownloadManifestAsync(appId.ToString(CultureInfo.InvariantCulture), sourceName, gameName, progress, ct),
            },
            (file, _, _) => Task.FromResult(InstallManifest(file, appId, title)),
            confirm,
            onFinished,
            onReveal,
            Source: sourceName,
            Spec: new(DownloadKind.Manifest, $"manifest:{appId}", appId, title,
                SourceMeta.Get(sourceName).DisplayName ?? sourceName,
                GameName: gameName, SourceName: sourceName, NeedsKey: needsKey, Source: sourceName));
    }

    /// <summary>DLC unlock lua. Installed silently: it's an unlock, so there's nothing to confirm.</summary>
    /// <remarks>
    /// Keyless-first: a pack luaFile source that carries the DLC's own branch serves a complete
    /// ManifestHub-authored unlock (addappid + depot keys + manifestids) with no account and no
    /// quota. The authenticated /api/dlc/generate is the fallback — its depot-keys database may
    /// know keys no public dataset has — and a locally written <c>addappid(dlcId)</c> lua is the
    /// floor when neither can answer (store-only DLCs need exactly that one entitlement line).
    /// </remarks>
    public DownloadJob CreateDlcJob(
        long appId, string baseAppId, string? gameName,
        Action<DownloadItem, JobResult?>? onFinished = null,
        Action? onReveal = null)
    {
        string title = gameName ?? appId.ToString(CultureInfo.InvariantCulture);
        return new DownloadJob(
            DownloadKind.Dlc,
            $"dlc:{appId}",
            appId,
            title,
            _strings.Get(StringKey.Downloads_Kind_Dlc),
            CoverCache.GetLocalPath(appId),
            (_, progress, ct) => FetchDlcLuaAsync(appId, baseAppId, gameName, progress, ct),
            (file, _, _) => Task.FromResult(InstallManifest(file, appId, title)),
            ConfirmAsync: null,
            OnReveal: onReveal,
            Source: "local+lua.tools",
            Spec: new(DownloadKind.Dlc, $"dlc:{appId}", appId, title,
                _strings.Get(StringKey.Downloads_Kind_Dlc),
                GameName: gameName, BaseAppId: baseAppId, Source: "local+lua.tools"));
    }

    /// <summary>pack lua → ManiLuaHub lua → API generate → locally-written minimal unlock, in that order.</summary>
    private async Task<DownloadedFile> FetchDlcLuaAsync(
        long appId, string baseAppId, string? gameName,
        IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        if (await TryFetchDlcPackLuaAsync(appId, progress, ct).ConfigureAwait(false) is { } packed)
            return packed;

        // The keyless registries serve the DLC's own authored lua (addappid + keys + manifestids)
        // when their dataset has a branch for it — same payload the packs would serve, more hosts.
        foreach (var registry in Registries())
        {
            if (await registry.FetchLuaQuietAsync(appId.ToString(CultureInfo.InvariantCulture), progress, ct)
                    .ConfigureAwait(false) is { } reg)
            {
                if (LuaFileParser.Parse(reg.FilePath, appId, _fs) is { Entries.Count: > 0 } parsed
                    && parsed.Entries.Any(e => e.Id == appId))
                {
                    return reg;
                }
                try { _fs.DeleteFile(reg.FilePath); } catch { /* temp cleanup best-effort */ }
            }
        }

        try
        {
            return await api.GenerateDlcAsync(appId.ToString(CultureInfo.InvariantCulture),
                baseAppId, gameName, progress, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            // Guests and expired sessions land here on every generate — that's expected now: the
            // minimal local lua below is what they get instead of an account.
            _log?.LogDebug(ex, "API DLC generate failed; writing minimal local lua");
        }

        return BuildMinimalDlcLua(appId);
    }

    /// <summary>
    /// The DLC's own lua via a pack luaFile source — when ManifestHub has a branch for the DLC appid
    /// that file IS the authored unlock (keys + manifestids included). Verified to actually declare
    /// the DLC id before use so an error page can't be installed as an unlock.
    /// The local folder goes first: a file the user dropped under <c>sources\local</c> costs nothing.
    /// </summary>
    private async Task<DownloadedFile?> TryFetchDlcPackLuaAsync(
        long appId, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        if (local is not null && local.FindLua(appId) is not null)
        {
            var file = await local.FetchAsync(appId, ct).ConfigureAwait(false);
            if (LuaFileParser.Parse(file.FilePath, appId, _fs) is { Entries.Count: > 0 } parsed
                && parsed.Entries.Any(e => e.Id == appId))
                return file;
            try { _fs.DeleteFile(file.FilePath); } catch { /* temp cleanup best-effort */ }
        }
        if (packs is null || packSources is null) return null;
        if (packs.Sources.Count == 0)
            packs.Reload(SourceMeta.All.Keys.ToList());
        foreach (var src in packs.Sources.Where(s => s.Kind is SourceKind.LuaFile))
        {
            try
            {
                var file = await packSources.FetchAsync(src, appId, progress, ct).ConfigureAwait(false);
                if (LuaFileParser.Parse(file.FilePath, appId, _fs) is { Entries.Count: > 0 } parsed
                    && parsed.Entries.Any(e => e.Id == appId))
                    return file;
                try { _fs.DeleteFile(file.FilePath); } catch { /* temp cleanup best-effort */ }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) // DownloadAbortedException ("source lacks it") and real failures alike
            {
                _log?.LogDebug(ex, "Pack luaFile source {Source} failed for DLC {AppId}", src.Name, appId);
            }
        }
        return null;
    }

    /// <summary>
    /// The floor: <c>addappid(dlcId)</c> alone is the entitlement unlock a store-only DLC needs, and
    /// it's correct for every DLC — it just can't carry depot keys no public source knows.
    /// </summary>
    private DownloadedFile BuildMinimalDlcLua(long appId)
    {
        string path = Path.Combine(Path.GetTempPath(), $"dlc-{appId}-{Guid.NewGuid():N}.lua");
        _fs.WriteAllText(path, $"addappid({appId.ToString(CultureInfo.InvariantCulture)})");
        return new DownloadedFile(path, $"{appId.ToString(CultureInfo.InvariantCulture)}.lua");
    }

    /// <summary>
    /// A Denuvo fix slot. "manifest" installs force-locked into Steam (fixes must stay version-pinned);
    /// "fix" extracts the zip into the game's install folder. Neither restarts Steam.
    /// </summary>
    public DownloadJob CreateDenuvoJob(
        string fixId, string slot, string fallbackName,
        long appId, string gameName, string fixTitle,
        Action<DownloadItem, JobResult?>? onFinished = null)
    {
        bool isManifestSlot = string.Equals(slot, "manifest");
        return new DownloadJob(
            isManifestSlot ? DownloadKind.DenuvoManifest : DownloadKind.DenuvoFix,
            $"denuvo:{fixId}:{slot}",
            appId,
            gameName,
            fixTitle,
            CoverCache.GetLocalPath(appId),
            (_, progress, ct) =>
            {
                // Verify the game is on disk BEFORE the request. /api/denuvo/download spends a slot of
                // the server-side daily limit and the fix zip is game binaries, so discovering "not
                // installed" in the install phase (where ApplyDenuvoFix still checks, as a backstop)
                // costs a slot and a full download for nothing. The Fixes page disables the button for
                // uninstalled games, but a queued fix can outlive that check if the user uninstalls
                // while it waits its turn.
                if (!isManifestSlot && library.GetInstallDir(appId) is null)
                    throw new DownloadAbortedException(
                        _strings.Format(StringKey.Fixes_Toast_GameNotFound_Body, gameName));
                // The "manifest" slot is the game's ordinary manifest — the same payload pack
                // sources and ManiLuaHub already serve keylessly. Routing it through them first
                // means guests install it too; the auth-gated R2 endpoint is only the fallback.
                return isManifestSlot
                    ? FetchFixManifestAsync(fixId, appId, fallbackName, progress, ct)
                    : api.DownloadDenuvoAsync(fixId, slot, fallbackName, progress, ct);
            },
            (file, _, _) => Task.FromResult(isManifestSlot
                ? InstallDenuvoManifest(file, appId, gameName)
                : ApplyDenuvoFix(file, appId, fixId, gameName)),
            ConfirmAsync: null,
            OnFinished: onFinished,
            Source: "lua.tools",
            Spec: new(isManifestSlot ? DownloadKind.DenuvoManifest : DownloadKind.DenuvoFix,
                $"denuvo:{fixId}:{slot}", appId, gameName, fixTitle,
                GameName: gameName, FixId: fixId, Slot: slot, FallbackName: fallbackName,
                FixTitle: fixTitle, Source: "lua.tools"));
    }

    /// <summary>
    /// The denuvo fix "manifest" slot without an account: the payload is the game's manifest, which
    /// pack sources and the keyless ManiLuaHub registry already serve. Order: pack manifestZip →
    /// pack luaFile → ManiLuaHub zip → the auth-gated <c>/api/denuvo/download</c> (a signed-in user
    /// still gets the backend's curated build when nothing public has it).
    /// </summary>
    private async Task<DownloadedFile> FetchFixManifestAsync(
        string fixId, long appId, string fallbackName,
        IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        if (local is not null && local.HasGame(appId))
            return await local.FetchAsync(appId, ct).ConfigureAwait(false);

        if (packs is not null && packSources is not null)
        {
            if (packs.Sources.Count == 0)
                packs.Reload(SourceMeta.All.Keys.ToList());
            foreach (var src in packs.Sources.Where(s => s.Kind is SourceKind.ManifestZip or SourceKind.LuaFile))
            {
                try
                {
                    return await packSources.FetchAsync(src, appId, progress, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    _log?.LogDebug(ex, "Fix manifest via pack {Source} failed for {AppId}", src.Name, appId);
                }
            }
        }

        foreach (var registry in Registries())
        {
            if (await registry.FetchZipQuietAsync(appId.ToString(CultureInfo.InvariantCulture), progress, ct)
                    .ConfigureAwait(false) is { } bundle)
            {
                return bundle;
            }
        }

        return await api.DownloadDenuvoAsync(fixId, "manifest", fallbackName, progress, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Manual fix import: the user hands over a zip downloaded elsewhere (a Ryuu fixes page, cs.rin,
    /// a mirror) and the queue applies it through the exact same pipeline as a backend-downloaded
    /// fix — same backup, same record, same revert. The only thing skipped is the fetch: the file is
    /// already local, it is merely staged so the queue's cleanup cannot eat the user's copy.
    /// </summary>
    public DownloadJob CreateFixImportJob(
        string zipPath, long appId, string gameName, string fixTitle,
        Action<DownloadItem, JobResult?>? onFinished = null)
    {
        // The file name becomes the fix id: SafeFixKey sanitizes it for the record/index, and a
        // re-import of the same file dedupes against the queue entry and updates the same record.
        string fixId = "import:" + Path.GetFileNameWithoutExtension(zipPath);
        return new DownloadJob(
            DownloadKind.DenuvoFix,
            $"denuvo:{fixId}:fix",
            appId,
            gameName,
            fixTitle,
            CoverCache.GetLocalPath(appId),
            (_, _, ct) =>
            {
                if (library.GetInstallDir(appId) is null)
                    throw new DownloadAbortedException(
                        _strings.Format(StringKey.Fixes_Toast_GameNotFound_Body, gameName));
                string staged = Path.Combine(Path.GetTempPath(), $"fiximport-{Guid.NewGuid():N}.zip");
                ct.ThrowIfCancellationRequested();
                _fs.CopyFile(zipPath, staged, overwrite: true);
                return Task.FromResult(new DownloadedFile(staged, Path.GetFileName(zipPath)));
            },
            (file, _, _) => Task.FromResult(ApplyDenuvoFix(file, appId, fixId, gameName)),
            ConfirmAsync: null,
            OnFinished: onFinished,
            Source: "import");
    }

    /// <summary>
    /// A fix zip from Ryuu's fixes catalog (fixes.json — keyless index, keyed download). Same
    /// X-Auth-Key as manifest fetches, same user quota; the apply pipeline is identical to a
    /// backend-downloaded fix. fixId is namespaced "ryuu:..." by the caller.
    /// </summary>
    public DownloadJob CreateRyuuFixJob(
        string href, string fixId, long appId, string gameName, string fixTitle,
        Action<DownloadItem, JobResult?>? onFinished = null)
    {
        return new DownloadJob(
            DownloadKind.DenuvoFix,
            $"denuvo:{fixId}:fix",
            appId,
            gameName,
            fixTitle,
            CoverCache.GetLocalPath(appId),
            (_, progress, ct) =>
            {
                if (library.GetInstallDir(appId) is null)
                    throw new DownloadAbortedException(
                        _strings.Format(StringKey.Fixes_Toast_GameNotFound_Body, gameName));
                var key = settings.KeyFor("ryuu")
                    ?? throw new DownloadAbortedException(_strings.Get(StringKey.Ryuu_Err_InvalidKey));
                if (ryuu is null)
                    throw new DownloadAbortedException(_strings.Get(StringKey.Fixes_Err_Load));
                // Relative catalog hrefs resolve against the host root (/fixes/{filename}).
                string url;
                if (Uri.IsWellFormedUriString(href, UriKind.Absolute)) url = href;
                else if (href.StartsWith('/')) url = AppConfig.RyuuBaseUrl + href;
                else url = AppConfig.RyuuBaseUrl + "/" + href;
                return ryuu.DownloadFixAsync(url, key, progress, ct);
            },
            (file, _, _) => Task.FromResult(ApplyDenuvoFix(file, appId, fixId, gameName)),
            ConfirmAsync: null,
            OnFinished: onFinished,
            Source: "ryuu");
    }

    /// <summary>
    /// A fix payload from ManifestDeX (bypass or online-fix): the list endpoints mint no URL — the
    /// 30-minute single-use download link is only requested at fetch time, then fetched directly.
    /// Keyed on the user's X-Manifestdex-Key; the apply pipeline is the same as any other fix.
    /// </summary>
    public DownloadJob CreateManifestDexJob(
        string kind, string fixId, long appId, string gameName, string fixTitle,
        Action<DownloadItem, JobResult?>? onFinished = null)
    {
        return new DownloadJob(
            DownloadKind.DenuvoFix,
            $"denuvo:{fixId}:fix",
            appId,
            gameName,
            fixTitle,
            CoverCache.GetLocalPath(appId),
            (_, progress, ct) =>
            {
                if (library.GetInstallDir(appId) is null)
                    throw new DownloadAbortedException(
                        _strings.Format(StringKey.Fixes_Toast_GameNotFound_Body, gameName));
                var key = settings.KeyFor(Sources.ManifestDexService.KeyId)
                    ?? throw new DownloadAbortedException(_strings.Get(StringKey.Ryuu_Err_InvalidKey));
                if (manifestDex is null)
                    throw new DownloadAbortedException(_strings.Get(StringKey.Fixes_Err_Load));
                return manifestDex.FetchFixAsync(appId, kind, key, progress, ct);
            },
            (file, _, _) => Task.FromResult(ApplyDenuvoFix(file, appId, fixId, gameName)),
            ConfirmAsync: null,
            OnFinished: onFinished,
            Source: "manifestdex");
    }
    /// downloader once per depot, in list order.
    /// </summary>
    /// <remarks>
    /// Sequential by necessity, not preference: the tool's <c>-manifestfile</c> is a single value applied
    /// to every depot in its own loop, so a batched call would feed them all the same manifest.
    /// </remarks>
    public DownloadJob CreateDepotJob(
        long appId, string gameName, IReadOnlyList<DepotSelection> selections, string outDir,
        Action<DownloadItem, JobResult?>? onFinished = null)
    {
        return new DownloadJob(
            DownloadKind.Depot,
            $"depot:{appId}",
            appId,
            gameName,
            _strings.Get(StringKey.Downloads_Kind_Depot),
            CoverCache.GetLocalPath(appId),
            (item, progress, ct) => RunDepotsAsync(item, appId, gameName, selections, outDir, progress, ct),
            // Nothing to install: the depots were written straight to outDir.
            (_, _, _) => Task.FromResult(new JobResult(true,
                _strings.Format(StringKey.Depot_Status_Done, selections.Count, outDir), outDir)),
            ConfirmAsync: null,
            OnFinished: onFinished,
            OutputPath: outDir,
            Source: "depot",
            // DepotDownloader verifies each CDN chunk against the depot manifest — the only job
            // kind with end-to-end integrity verification today.
            Verification: "depot-hash",
            Spec: new(DownloadKind.Depot, $"depot:{appId}", appId, gameName,
                _strings.Get(StringKey.Downloads_Kind_Depot),
                GameName: gameName,
                Depots: selections.Select(s =>
                    new DepotSpec(s.DepotId, s.ManifestId, s.ManifestPath, s.Size)).ToList(),
                OutDir: outDir, OutputPath: outDir, Source: "depot"));
    }

    /// <summary>
    /// Fetch SteamAutoCrack (installing the .NET runtime it needs first) and open it.
    /// </summary>
    /// <remarks>
    /// Modelled as a queue job so the ~100 MB first run shows real progress and can be cancelled, rather
    /// than freezing a button. It only OPENS their GUI: the shipped release has no CLI and the GUI takes
    /// no arguments, so nothing about the actual crack can be driven from here.
    /// </remarks>
    /// <param name="launchWhenDone">
    /// False for the background-update path. Finishing an update must NOT open a second SteamAutoCrack
    /// window while the user already has one open.
    /// </param>
    public DownloadJob CreateSteamAutoCrackJob(
        bool launchWhenDone = true, Action<DownloadItem, JobResult?>? onFinished = null)
    {
        return new DownloadJob(
            DownloadKind.Tool,
            "tool:steamautocrack",
            0,
            "SteamAutoCrack", // a product name; deliberately not localized
            _strings.Get(StringKey.Downloads_Kind_Tool),
            null,
            async (item, progress, ct) =>
            {
                // Runtime BEFORE the 41 MB tool: no point paying for the download if the user declines
                // the elevation prompt.
                OnUi(() => item.Detail = _strings.Get(StringKey.Downloads_SAC_GettingRuntime));
                var runtimeProgress = new ProgressRelay<double?>(f =>
                {
                    if (f is { } v) progress.Report(new DownloadProgress((long)(v * 1000), 1000));
                });
                var prepared = await sac.EnsureRuntimeAsync(runtimeProgress, ct).ConfigureAwait(false);
                if (prepared != SacPrepareResult.Ready)
                {
                    // Declining the prompt, and "installed but needs a reboot", are both outcomes where
                    // nothing went wrong — they settle as Cancelled so the row isn't dressed as an error.
                    bool notAFailure = prepared is SacPrepareResult.RuntimeDeclined
                                              or SacPrepareResult.RuntimeNeedsRestart;
                    throw new DownloadAbortedException(prepared switch
                    {
                        SacPrepareResult.RuntimeDeclined => _strings.Get(StringKey.Err_CancelledByUser),
                        SacPrepareResult.RuntimeNeedsRestart => _strings.Get(StringKey.Downloads_SAC_Err_Restart),
                        _ => _strings.Get(StringKey.Downloads_SAC_Err_Runtime),
                    }, isCancellation: notAFailure);
                }

                OnUi(() => item.Detail = _strings.Get(StringKey.Downloads_SAC_GettingTool));
                progress.Report(new DownloadProgress(0, null)); // hand the bar back before the real download
                // force when this job was queued by the background update probe: that probe already
                // recorded the check timestamp, so the throttle would otherwise skip this download.
                string? exe = await sac.EnsureToolAsync(progress, force: !launchWhenDone, ct).ConfigureAwait(false)
                    ?? throw new DownloadAbortedException(_strings.Get(StringKey.Downloads_SAC_Err_Tool));

                OnUi(() => item.Detail = null);
                // Directory sentinel, same as CreateDepotJob: the queue's staged-file cleanup no-ops on it.
                return new DownloadedFile(Path.GetDirectoryName(exe)!, "SteamAutoCrack");
            },
            (_, _, _) =>
            {
                if (!launchWhenDone)
                    return Task.FromResult(new JobResult(true, _strings.Get(StringKey.Downloads_SAC_Updated)));
                return Task.FromResult(sac.Launch()
                    ? new JobResult(true, _strings.Get(StringKey.Downloads_SAC_Launched))
                    : new JobResult(false, _strings.Get(StringKey.Downloads_SAC_Err_Launch)));
            },
            ConfirmAsync: null,
            OnFinished: onFinished,
            Source: "github",
            Spec: new(DownloadKind.Tool, "tool:steamautocrack", 0, "SteamAutoCrack",
                _strings.Get(StringKey.Downloads_Kind_Tool),
                LaunchWhenDone: launchWhenDone, Source: "github"));
    }

    /// <summary>
    /// REL-002: recreate a job from its persisted spec after an app restart. The delegates a
    /// rehydrated job can't recover (caller-supplied confirms, finish continuations, reveal
    /// navigation) are absent by design — the queue pauses the item so the user explicitly
    /// resumes it. Throws <see cref="DownloadAbortedException"/> on a spec missing what the
    /// kind needs (e.g. a depot job with no outDir).
    /// </summary>
    public DownloadJob RebuildJob(JobSpec s)
    {
        var job = s.Kind switch
        {
            DownloadKind.Manifest => CreateManifestJob(
                s.AppId, s.GameName, s.SourceName ?? "lua.tools", s.NeedsKey),

            DownloadKind.Dlc => CreateDlcJob(
                s.AppId, s.BaseAppId ?? s.AppId.ToString(CultureInfo.InvariantCulture), s.GameName),

            DownloadKind.DenuvoManifest or DownloadKind.DenuvoFix => CreateDenuvoJob(
                s.FixId ?? throw new DownloadAbortedException("denuvo spec without fixId"),
                s.Slot ?? (s.Kind == DownloadKind.DenuvoManifest ? "manifest" : "fix"),
                s.FallbackName ?? s.GameName ?? s.AppId.ToString(CultureInfo.InvariantCulture),
                s.AppId, s.GameName ?? s.Title, s.FixTitle ?? s.SubTitle),

            DownloadKind.Depot when s.Depots is { Count: > 0 } && s.OutDir is { Length: > 0 } =>
                CreateDepotJob(s.AppId, s.GameName ?? s.Title,
                    s.Depots.Select(d => new DepotSelection(d.DepotId, d.ManifestId, d.ManifestPath, d.Size))
                        .ToList(),
                    s.OutDir),

            DownloadKind.Tool => CreateSteamAutoCrackJob(s.LaunchWhenDone),

            _ => throw new DownloadAbortedException($"cannot rebuild a {s.Kind} job from spec"),
        };
        // LT-QUEUE-005: the rebuilt job keeps its edges so a restored chain resumes ordered.
        return s.DependsOn is { Count: > 0 } deps ? job with { DependsOn = deps } : job;
    }

    private async Task<DownloadedFile> RunDepotsAsync(
        DownloadItem item, long appId, string gameName, IReadOnlyList<DepotSelection> selections,
        string outDir, IProgress<DownloadProgress> progress, CancellationToken ct)
    {
        // Mutable copy: the CM depot-key fallback (TryGetDepotKeyHexAsync) adds entries as it
        // finds them, and WriteKeysFile must see them for the external-tool path too.
        var keys = new Dictionary<long, string>(depotTool.ResolveKeys(appId));
        if (keys.Count == 0) throw new DownloadAbortedException(_strings.Get(StringKey.Depot_Err_NoKeys));

        // Sampled ONCE, before anything runs. Checking it inside the loop would be self-fulfilling:
        // the first depot creates outDir, so every later depot would see it and think a previous session
        // had written there. (Harmless in cost — a depot whose files don't exist yet validates nothing —
        // but the intent is "did an earlier run leave partial files here", which is only true up front.)
        bool outDirExisted = _fs.DirectoryExists(outDir);

        // The external tool (~37 MB fetch) is only ensured up front when the native engine is off.
        // With it on, RunSingleDepotAsync falls back lazily — a depot the native path can't serve
        // ensures the tool right then, and successful native runs never download it at all.
        if (!settings.UseSteamKitDepots || steamKit is null)
            await EnsureDepotToolAsync(item, progress, ct).ConfigureAwait(false);

        var resolved = await ResolveDepotsAsync(item, appId, selections, keys, ct).ConfigureAwait(false);

        long totalSize = resolved.Sum(s => s.Size);
        CheckDepotBudget(item, resolved, outDir, _strings);

        // ── Phase 3: download ────────────────────────────────────────────────────────────────────────
        string keysFile = depotTool.WriteKeysFile(keys);
        try
        {
            long done = 0;
            for (int i = 0; i < resolved.Count; i++)
            {
                var ready = resolved[i];

                // Resume skips what's already finished rather than re-hashing tens of GB. Its size is the
                // resolved one, so a finished shared depot no longer contributes 0 to the baseline.
                if (item.CompletedDepots.Contains(ready.DepotId)) { done += ready.Size; continue; }

                await RunSingleDepotAsync(item, appId, ready, keysFile, outDir, outDirExisted,
                    i, resolved.Count, done, totalSize, progress, ct).ConfigureAwait(false);
                done += ready.Size;
            }

            OnUi(() => item.Detail = null);
            await ReconcileManifestAsync(appId, resolved, outDir, ct).ConfigureAwait(false);
            // Sentinel for the queue's file plumbing: a directory, so the staged-file cleanup no-ops on it.
            return new DownloadedFile(outDir, gameName);
        }
        finally
        {
            DeleteStaged(keysFile); // holds decryption keys; never leave it lying around
        }
    }

    /// <summary>
    /// LT-ACF-003: after a verified depot download, keep Steam's bookkeeping honest — but ONLY when
    /// the job wrote into the game's real install directory (a repair-in-place). The update records
    /// each depot's manifest gid under <c>InstalledDepots</c>; it never touches StateFlags, buildid
    /// or LastOwner, which only Steam may author. Downloads to any other folder skip the write —
    /// claiming depot state for a directory Steam doesn't manage would corrupt its view.
    /// The store supplies the lock/backup/atomic-write/rollback transaction; a reconcile failure is
    /// logged, never thrown — the download itself already succeeded.
    /// </summary>
    private async Task ReconcileManifestAsync(
        long appId, IReadOnlyList<DepotSelection> resolved, string outDir, CancellationToken ct)
    {
        if (_acfStore is null) return;
        try
        {
            string? installDir = library.GetInstallDir(appId);
            if (installDir is null) return;
            if (!string.Equals(
                    Path.GetFullPath(installDir).TrimEnd(Path.DirectorySeparatorChar),
                    Path.GetFullPath(outDir).TrimEnd(Path.DirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase)) return;
            string? acfPath = library.FindAppManifestPath(appId);
            if (acfPath is null) return;

            var result = await _acfStore.UpdateAsync(acfPath, appId, m =>
            {
                foreach (var s in resolved)
                {
                    if (long.TryParse(s.ManifestId, CultureInfo.InvariantCulture, out long gid))
                        m.SetDepotManifest(s.DepotId, gid, s.Size > 0 ? s.Size : null);
                }
                // LT-ACF-003: SizeOnDisk is bookkeeping we CAN author honestly — it's the sum of the
                // depot sizes we actually wrote. buildid/StateFlags stay Steam's alone.
                if (m.SumDepotSizes() is > 0 and var total) m.SetLong("SizeOnDisk", total);
            }, cancellationToken: ct).ConfigureAwait(false);

            if (result.Applied)
                _log?.LogInformation("appmanifest reconciled for {AppId} ({Changes} change(s), op {Op})",
                    appId, result.Changes.Count, result.OperationId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log?.LogWarning(ex, "appmanifest reconcile skipped for {AppId}: {Message}", appId, ex.Message);
        }
    }

    // ── Phase 0: the downloader itself ───────────────────────────────────────────────────────────
    // Hoisted out of the per-depot loop so the ~37 MB first fetch (and any update) happens once, with
    // visible progress. RunAsync still calls EnsureToolAsync per depot, but those hit its fast path.
    private async Task EnsureDepotToolAsync(
        DownloadItem item, IProgress<DownloadProgress> progress, CancellationToken ct,
        long resetDone = 0, long? resetTotal = null)
    {
        OnUi(() => item.Detail = _strings.Get(StringKey.Downloads_Depots_GettingTool));
        if (await depotTool.EnsureToolAsync(progress, ct).ConfigureAwait(false) is null)
            throw new DownloadAbortedException(_strings.Get(StringKey.Depot_Err_Tool));

        // Hand the bar back. On a fresh install the step above just drove it to 100% against the tool's
        // own size; leaving it there would show a full bar through Phase 1 and then snap to 0% when the
        // depots start. A null total reads as indeterminate until Phase 2 knows the real one. The lazy
        // fallback path passes the depot baseline so the bar resumes where the run left off.
        progress.Report(new DownloadProgress(resetDone, resetTotal));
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

    // ── Phase 1: resolve EVERYTHING before a single byte is written ──────────────────────────────
    // Sizes for every selection (including finished ones, so a resumed job's baseline is right), and
    // manifests only for what's left to do. Doing this inside the download loop meant a manifest that
    // couldn't be fetched aborted the job after earlier depots had already pulled tens of GB, and it
    // left the free-space check below summing 0 for every unresolved shared depot.
    private async Task<List<DepotSelection>> ResolveDepotsAsync(
        DownloadItem item, long appId, IReadOnlyList<DepotSelection> selections,
        Dictionary<long, string> keys, CancellationToken ct)
    {
        var resolved = new List<DepotSelection>(selections.Count);
        for (int i = 0; i < selections.Count; i++)
        {
            ct.ThrowIfCancellationRequested();

            // Formatted into a local BEFORE the closure: `i` is a for-loop variable, so it is shared
            // across iterations and would have moved on by the time the dispatcher ran the lambda.
            string prep = _strings.Format(StringKey.Downloads_Depots_Preparing, i + 1, selections.Count);
            OnUi(() => item.Detail = prep);

            // A shared redistributable carries no gid or size in the game's own app-info (it's a
            // three-field stub pointing at the owning app), so both are resolved here rather than at
            // pick time. Cached per app by SteamDepotInfo, and the owner is app 228980 for nearly
            // every game, so this costs one lookup per session across all downloads.
            var sized = await ResolveSharedAsync(selections[i], ct).ConfigureAwait(false);
            sized = await EnsureManifestAndKeyAsync(item, appId, sized, keys, prep, ct).ConfigureAwait(false);

            // The manifest's own cb_disk_original beats app info's size: it is exact, and app info may
            // not have carried a size at all (a token-gated app returns no depot list, so those depots
            // arrive here as 0 and would otherwise be budgeted as free).
            if (ManifestFile.TryRead(sized.ManifestPath) is { SizeOnDisk: > 0 } info)
                sized = sized with { Size = info.SizeOnDisk };

            resolved.Add(sized);
        }
        return resolved;
    }

    // Resolve the manifest (fetching it into depotcache if Steam doesn't already have it — this is
    // what lets a depot be downloaded at all when the game was added with "Auto Update Apps" on,
    // which comments out the pins and skips the manifest files) and pre-flight its decryption key.
    // Skipped for a depot already finished — its bytes are on disk and nothing will re-read them.
    // `prep` (not the download-phase caption) is the step text here: EnsureManifestAsync appends
    // "· fetching manifest" to whatever it's given, so passing the other string would relabel the
    // row mid-pre-flight as though depots were already downloading.
    private async Task<DepotSelection> EnsureManifestAndKeyAsync(
        DownloadItem item, long appId, DepotSelection sized, Dictionary<long, string> keys,
        string prep, CancellationToken ct)
    {
        if (item.CompletedDepots.Contains(sized.DepotId))
            return sized;

        sized = sized with { ManifestPath = await EnsureManifestAsync(item, sized, prep, ct).ConfigureAwait(false) };

        // Without a key the tool cannot decrypt a single chunk, and a depot that fails aborts the
        // whole job below — so refuse here, before anything is written, naming the depot instead
        // of surfacing the downloader's own "No valid depot key" much later.
        // The CM fallback asks Steam directly (anonymous account — free titles only); a hit is
        // cached into `keys` so the keys file the external tool reads carries it too.
        if (!keys.TryGetValue(sized.DepotId, out string? hex))
            hex = await TryCmDepotKeyAsync(appId, sized, keys, ct).ConfigureAwait(false);

        if (hex is null || !TryParseKey(hex, out byte[] key))
            throw new DownloadAbortedException(
                _strings.Format(StringKey.Depot_Err_NoKeyFor, sized.DepotId));

        // A key that exists but is WRONG can only be caught when the manifest still has its
        // filenames encrypted, which is the small minority — see ManifestFile.KeyLooksValid.
        if (!ManifestFile.KeyLooksValid(sized.ManifestPath, key))
            throw new DownloadAbortedException(
                _strings.Format(StringKey.Depot_Err_BadKey, sized.DepotId));
        return sized;
    }

    /// <summary>Ask CM for a depot key the local providers missed (anonymous logon — free titles
    /// only, so a null is normal for paid games). A hit is validated (64 hex) and cached into
    /// <paramref name="keys"/> so WriteKeysFile carries it to the external tool too.</summary>
    private async Task<string?> TryCmDepotKeyAsync(
        long appId, DepotSelection sel, Dictionary<long, string> keys, CancellationToken ct)
    {
        if (steamKit is null) return null;
        try
        {
            uint owner = checked((uint)(sel.FromAppId ?? appId));
            string? hex = await steamKit.TryGetDepotKeyHexAsync(owner, checked((uint)sel.DepotId), ct)
                .ConfigureAwait(false);
            if (hex is { Length: 64 })
            {
                keys[sel.DepotId] = hex;
                return hex;
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { /* CM key fetch is best-effort — local providers already had their say */ }
        return null;
    }

    // Phase 3 body: one resolved depot through the tool, with free-space recheck, validate-on-resume,
    // per-depot progress relay and phase-driven status text.
    private async Task RunSingleDepotAsync(
        DownloadItem item, long appId, DepotSelection ready, string keysFile, string outDir,
        bool outDirExisted, int index, int total, long baseBytes, long totalSize,
        IProgress<DownloadProgress> progress, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        // Re-checked per depot, not just once up front: the volume is shared with everything else
        // on the machine, so a budget that cleared at the start can be gone by depot 12. Running
        // out mid-download is not reported as a disk error — the tool simply stops printing, and
        // the silence watchdog kills it ten minutes later as a "timeout", which explains nothing.
        if (ready.Size > 0 && DepotDownloaderService.FreeSpaceFor(outDir) is { } left
            && left < ready.Size)
            throw new DownloadAbortedException(string.Format(CultureInfo.CurrentCulture,
                _strings.Get(StringKey.Depot_Err_NoSpace),
                ByteFormat.Size(ready.Size), ByteFormat.Size(left)));

        string step = _strings.Format(StringKey.Downloads_Depots_Progress, index + 1, total);
        OnUi(() => item.Detail = step);

        // Only the FIRST depot after a resume is the partially-written one, so only it needs the
        // (expensive) re-hash. Consume the flag so later depots download at full speed.
        //
        // An existing output folder forces the same treatment even on a fresh item: it means a
        // previous session already wrote here, and CompletedDepots does not survive an app
        // restart. Skipping validation there would hand back a half-written file reported as
        // complete, which is this tool's worst failure mode.
        bool validate = item.NeedsValidate || outDirExisted;
        item.NeedsValidate = false;

        var relay = new ProgressRelay<double>(f =>
            progress.Report(new DownloadProgress(baseBytes + (long)(f * ready.Size), totalSize)));

        var phases = DepotPhaseRelay(item, step);

        // Recorded so a cancel can delete exactly what this download created. Collected off the
        // UI thread on purpose: a big depot reports thousands of files and none of it is visible.
        var created = new ProgressRelay<string>(path => item.CreatedFiles.Add(path));

        var res = await RunDepotEngineAsync(
            item, appId, ready, keysFile, outDir, validate, relay, phases, created,
            baseBytes, totalSize, progress, ct).ConfigureAwait(false);
        if (!res.Ok)
            throw new DownloadAbortedException(string.Equals(res.Error, "tool")
                ? _strings.Get(StringKey.Depot_Err_Tool)
                : _strings.Format(StringKey.Depot_Err_Failed, ready.DepotId, res.Error ?? ""));

        item.CompletedDepots.Add(ready.DepotId);
        progress.Report(new DownloadProgress(baseBytes + ready.Size, totalSize));
    }

    /// <summary>Pick the engine and run one depot. Native-first: SteamKit2 pulls it in-process
    /// when the setting allows; a null from <see cref="SteamKitDepotDownloader.TryRunAsync"/> means
    /// the native path couldn't deliver — stage-1 setup failures, or stage-2 assembly failures
    /// after the downloader deleted everything it touched — so the external tool is ensured
    /// lazily and takes over with a clean dir.</summary>
    private async Task<DepotRunResult> RunDepotEngineAsync(
        DownloadItem item, long appId, DepotSelection ready, string keysFile, string outDir,
        bool validate, IProgress<double> relay, IProgress<DepotPhase> phases, IProgress<string> created,
        long baseBytes, long totalSize, IProgress<DownloadProgress> progress, CancellationToken ct)
    {
        if (settings.UseSteamKitDepots && NativeDepots is { } nd
            && await nd.TryRunAsync(appId, ready, keysFile, outDir, validate,
                relay, phases, created, ct).ConfigureAwait(false) is { } native)
            return native;

        await EnsureDepotToolAsync(item, progress, ct, baseBytes, totalSize).ConfigureAwait(false);
        return await depotTool.RunAsync(
            appId, ready, keysFile, outDir, validate, relay, ct, phases, created).ConfigureAwait(false);
    }

    // The phase is PARSED from the downloader's own output rather than guessed. A big depot
    // pre-allocates every new file at full size before fetching a byte, so the row used to sit
    // at "Downloading - 0 B of 4.49 GB" looking hung for minutes. Reported only on change.
    private ProgressRelay<DepotPhase> DepotPhaseRelay(DownloadItem item, string step) =>
        new(ph => OnUi(() =>
        {
            item.Detail = ph switch
            {
                DepotPhase.PreAllocating => $"{step} · {_strings.Get(StringKey.Downloads_Depot_PreAllocating)}",
                DepotPhase.Validating => $"{step} · {_strings.Get(StringKey.Downloads_Depot_Validating)}",
                DepotPhase.Manifest => $"{step} · {_strings.Get(StringKey.Downloads_Depot_FetchingManifest)}",
                _ => step,
            };

            // Verifying is a real status (it gates Pause and the label), so keep driving it -
            // but from what the tool actually reports, not from "validate was requested and no
            // bytes have arrived yet", which also covered pre-allocation and plain slow starts.
            item.Status = ph == DepotPhase.Validating
                ? DownloadStatus.Verifying
                : DownloadStatus.Downloading;
        }));

    /// <summary>
    /// A depot key as bytes. Keys come from a lua file and from Steam's config.vdf, so a malformed one is
    /// a real possibility and reads the same as having no key at all: the download cannot proceed.
    /// </summary>
    private static bool TryParseKey(string? hex, out byte[] key)
    {
        key = [];
        if (hex is not { Length: 64 }) return false; // AES-256, hex-encoded
        try { key = Convert.FromHexString(hex); return true; }
        catch (FormatException) { return false; }
    }

    /// <summary>
    /// Fill in a shared depot's manifest id and size from the app that actually owns its content.
    /// Returns the selection unchanged for an ordinary depot (one that already declares its own gid).
    /// </summary>
    private async Task<DepotSelection> ResolveSharedAsync(DepotSelection sel, CancellationToken ct)
    {
        if (sel.ManifestId is not null || sel.FromAppId is not { } owner) return sel;

        var info = await depotInfo.GetAsync(owner, ct).ConfigureAwait(false);
        if (info?.Depots.FirstOrDefault(d => d.Id == sel.DepotId) is not { PublicManifestId: not null } owned)
            throw new DownloadAbortedException(_strings.Get(StringKey.Depot_Err_NoManifest));

        return sel with { ManifestId = owned.PublicManifestId, Size = owned.Size };
    }

    /// <summary>
    /// The depotcache path for a depot's manifest, resolved through the registered
    /// <see cref="LuaTools.Application.Sources.IManifestSource"/> chain (RES-001) and fetched+installed if it's
    /// missing. Never returns null — it throws with a user-facing reason instead.
    /// </summary>
    private async Task<string> EnsureManifestAsync(
        DownloadItem item, DepotSelection sel, string step, CancellationToken ct)
    {
        // Cheap probe first: if the manifest is already on disk the fetch detail never flashes.
        if (depotTool.ResolveManifestPath(sel.DepotId, sel.ManifestId!) is { } have) return have;

        OnUi(() => item.Detail = $"{step} · {_strings.Get(StringKey.Downloads_Depot_FetchingManifest)}");

        // RES-001: the chain tries registered sources in priority order; the result carries which
        // source served it, so a future cache/archive source plugs in without touching this method.
        var fetched = await fetchChain.FetchAsync(new(sel.DepotId, sel.ManifestId!, item.AppId), ct).ConfigureAwait(false);

        OnUi(() => item.Detail = step);

        return fetched.ManifestPath;

    }

    /// <summary>Marshal an observable-property write onto the UI thread (this runs on a worker).</summary>
    private readonly LuaTools.Application.Abstractions.IUiMarshaller _ui =
        uiMarshaller ?? new InlineUiMarshaller();

    private void OnUi(Action a) => _ui.Post(a);

    // ── Install phases ───────────────────────────────────────────────

    /// <summary>
    /// Install a downloaded manifest/lua into Steam and turn the result into a user-facing message.
    /// </summary>
    /// <remarks>
    /// The file is always staged as "&lt;appid&gt;.zip", but some sources return a BARE .lua with no zip
    /// wrapper. Unzipping that throws "End of Central Directory record could not be found", so the
    /// bytes are sniffed rather than the extension trusted.
    /// </remarks>
    private JobResult InstallManifest(DownloadedFile file, long appId, string gameName)
    {
        try
        {
            var result = IsZip(file.FilePath)
                ? installer.InstallArchive(file.FilePath, appId)
                : installer.InstallLua(file.FilePath, appId);

            if (result.Error is not null) return new JobResult(false, result.Error);
            if (result.AnyFailed)
                return new JobResult(false,
                    _strings.Format(StringKey.Add_Status_InstallFailed, result.Failed.Count));

            string message = result.ManifestCount > 0
                ? _strings.Format(StringKey.Add_Status_AddedManifests, gameName, result.ManifestCount)
                : _strings.Format(StringKey.Add_Status_AddedFetch, gameName);

            // Where it LANDED, not where it was staged: file.FilePath is deleted by the finally below,
            // so returning it handed callers a path guaranteed not to exist.
            return new JobResult(true, message, installer.ReadInstalledLua(appId));
        }
        finally
        {
            DeleteStaged(file.FilePath); // consumed by the install
        }
    }

    /// <summary>
    /// Denuvo manifest slot: force-locked install (version-pinned so an auto-update can't break the fix).
    /// </summary>
    /// <remarks>
    /// This used to call <c>SteamService.RestartSteam()</c> unconditionally and without asking, which
    /// killed Steam and every running game on each fix install. OpenSteamTools/BetterSteamTools watch
    /// the lua directories listed in <c>opensteamtool.toml</c>'s <c>[lua] paths</c> — which includes the
    /// <c>config/stplug-in</c> we just wrote to — so the write itself applies the change live.
    /// </remarks>
    private JobResult InstallDenuvoManifest(DownloadedFile file, long appId, string gameName)
    {
        try
        {
            bool isZip = file.FileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
            var result = isZip
                ? installer.InstallArchive(file.FilePath, appId, forceLocked: true)
                : installer.InstallLuaFile(file.FilePath, appId, forceLocked: true);

            if (result.AnyFailed)
            {
                string err = result.Error ?? _strings.Get(StringKey.Fixes_Toast_InstallFailed_Body);
                toast.ShowError(_strings.Get(StringKey.Fixes_Toast_InstallFailed), err);
                return new JobResult(false, err);
            }

            string message = _strings.Format(StringKey.Fixes_Toast_FixInstalled_Body, gameName);
            toast.Show(_strings.Get(StringKey.Fixes_Toast_FixInstalled), message);
            return new JobResult(true, message, installer.ReadInstalledLua(appId)); // see InstallManifest
        }
        finally
        {
            DeleteStaged(file.FilePath);
        }
    }

    /// <summary>Denuvo fix slot: extract into the game folder. Only possible if the game is installed.
    /// Existing files are backed up as .bak inside .luatools-fix/ so the fix can be reverted.</summary>
    /// <remarks>
    /// Runs in four phases, because the revert record is the ONLY thing that makes a fix undoable and
    /// <c>FixesViewModel</c> keys the Revert button off that file existing:
    ///
    /// <list type="number">
    /// <item><b>Plan</b> — decide modified-vs-added from <c>File.Exists</c> alone. Nothing is written.</item>
    /// <item><b>Commit</b> — write a provisional record listing every planned entry. If this fails the
    /// apply stops here, untouched. Previously the record was written LAST inside an empty
    /// <c>catch {}</c>, so a locked or unwritable path silently "succeeded" and left .bak files with
    /// nothing indexing them and no Revert button that would ever appear.</item>
    /// <item><b>Apply</b> — back up, extract, and build the real entry list with hashes.</item>
    /// <item><b>Settle</b> — rewrite the record with what actually happened.</item>
    /// </list>
    ///
    /// Phase 4 is not tidiness. The provisional record describes INTENT, and an entry whose backup threw
    /// would claim a <c>.bak</c> that was never written — which the revert now (correctly) treats as a
    /// hard error, making a partial apply permanently un-revertable. It is also the only place
    /// <c>HashAfter</c> can come from, since that is unknowable until the file has been extracted.
    /// So the record starts as a promise and ends as a fact, and a crash in between still leaves
    /// something the user can revert.
    /// </remarks>
    private JobResult ApplyDenuvoFix(DownloadedFile file, long appId, string fixId, string gameName)
    {
        try
        {
            string? installDir = library.GetInstallDir(appId);
            if (installDir is null)
            {
                string err = _strings.Format(StringKey.Fixes_Toast_GameNotFound_Body, gameName);
                toast.ShowError(_strings.Get(StringKey.Fixes_Toast_GameNotFound), err);
                return new JobResult(false, err);
            }

            string fixKey = SafeFixKey(fixId);
            string fixDir = Path.Combine(installDir, FixRecordDir);
            string recordPath = Path.Combine(fixDir, $"{fixKey}.json");

            var record = new DenuvoFixRecord
            {
                AppId = appId,
                FixId = fixId,
                AppliedAt = _clock.UtcNow.ToString("o"),
            };

            // ── Phase 1: plan. File.Exists only; nothing on disk changes yet. ──────────────────────
            using var reader = ArchiveReader.Open(file.FilePath);
            var (plan, failed) = PlanDenuvoFixEntries(reader, installDir, fixKey);

            // ── Phase 2: commit. Nothing has been touched yet, so failing here costs nothing. ──────
            if (TryCommitFixRecord(plan, fixDir, recordPath, record) is { } commitErr)
                return new JobResult(false, commitErr);

            // ── Phase 3: apply, recording what really happened rather than what was planned. ───────
            var (applied, applyFailed) = ApplyDenuvoPlan(plan, fixDir);
            failed += applyFailed;

            // ── Phase 4: settle. Replace the promise with the facts. ───────────────────────────────
            record.Files = applied;
            try { _fs.WriteAllText(recordPath, SerializeRecord(record)); }
            catch { /* the provisional record from phase 2 stands: over-broad, but still revertable */ }

            // Index it even on partial failure, for the same reason the record is written: files were
            // backed up, so the fix IS applied and must be listable and revertable. The index is only a
            // hint, so a failure to update it is not a failure to apply.
            fixIndex.Add(appId, fixId, gameName, installDir, record.AppliedAt, record.Files.Count);

            return ReportApplyOutcome(failed, gameName, installDir);
        }
        catch (Exception ex)
        {
            toast.ShowError(_strings.Get(StringKey.Fixes_Toast_CouldntApply), ex.Message, ex.ToString());
            return new JobResult(false, ex.Message);
        }
        finally
        {
            DeleteStaged(file.FilePath);
        }
    }

    // Phase 2: write the provisional record before any file moves. Returns the error message on
    // failure (caller returns it as a JobResult), null on success.
    private string? TryCommitFixRecord(
        List<(string RelPath, string Dest, string? BakRel, ArchiveEntryDescriptor Entry)> plan,
        string fixDir, string recordPath, DenuvoFixRecord record)
    {
        foreach (var (relPath, _, bakRel, _) in plan)
            record.Files.Add(new DenuvoFixRecordEntry
            {
                RelativePath = relPath,
                Action = bakRel is null ? "added" : "modified",
                BackupPath = bakRel,
            });

        try
        {
            _fs.CreateDirectory(fixDir);
            _fs.WriteAllText(recordPath, SerializeRecord(record));
            return null;
        }
        catch (Exception ex)
        {
            toast.ShowError(_strings.Get(StringKey.Fixes_Toast_CouldntApply), ex.Message, ex.ToString());
            return ex.Message;
        }
    }

    private JobResult ReportApplyOutcome(int failed, string gameName, string installDir)
    {
        if (failed > 0)
        {
            string err = _strings.Format(StringKey.Fixes_Toast_PartiallyApplied_Body, failed);
            toast.ShowError(_strings.Get(StringKey.Fixes_Toast_PartiallyApplied), err);
            return new JobResult(false, err);
        }

        string message = _strings.Format(StringKey.Fixes_Toast_FixApplied_Body, gameName);
        toast.Show(_strings.Get(StringKey.Fixes_Toast_FixApplied), message);
        return new JobResult(true, message, installDir);
    }

    // Phase 1 output: every archive entry mapped to its in-game destination (or counted as failed
    // when it would escape). Backups are keyed by the FULL relative path, not just the file name:
    // fix archives routinely ship the same name in several folders (steam_api64.dll, config.ini),
    // and keying by name alone collapsed them onto one .bak.
    private (List<(string RelPath, string Dest, string? BakRel, ArchiveEntryDescriptor Entry)> Plan, int Failed)
        PlanDenuvoFixEntries(ArchiveReader reader, string installDir, string fixKey)
    {
        var plan = new List<(string RelPath, string Dest, string? BakRel, ArchiveEntryDescriptor Entry)>();
        int failed = 0;
        foreach (var entry in reader.Entries)
        {
            if (entry.IsDirectory) continue;
            // Links and pathless members can't be installed as files — count them, don't write them.
            if (entry.LinkTarget is not null || string.IsNullOrEmpty(entry.Path)) { failed++; continue; }
            string relPath = entry.Path; // already '/'-normalized by the reader

            // A fix archive naming its way out of the game folder is never legitimate; skip it
            // and count it, rather than writing wherever it points. Same hardened validator
            // SafeExtractor uses (device names, ADS, trailing dots — not just '..').
            if (SafeExtractor.ResolveEntryPath(installDir, entry.Path) is not { } dest) { failed++; continue; }

            plan.Add((relPath, dest, _fs.FileExists(dest) ? $"{fixKey}/{relPath}.bak" : null, entry));
        }
        return (plan, failed);
    }

    // Phase 3: apply each planned entry, recording what really happened rather than what was planned.
    private (List<DenuvoFixRecordEntry> Applied, int Failed)
        ApplyDenuvoPlan(List<(string RelPath, string Dest, string? BakRel, ArchiveEntryDescriptor Entry)> plan, string fixDir)
    {
        var applied = new List<DenuvoFixRecordEntry>(plan.Count);
        int failed = 0;
        foreach (var (relPath, dest, bakRel, entry) in plan)
        {
            try
            {
                applied.Add(ApplyDenuvoEntry(relPath, dest, bakRel, entry, fixDir));
            }
            catch { failed++; } // entry stays OUT of `applied`, so the settled record won't claim it
        }
        return (applied, failed);
    }

    private DenuvoFixRecordEntry ApplyDenuvoEntry(
        string relPath, string dest, string? bakRel, ArchiveEntryDescriptor entry, string fixDir)
    {
        DenuvoFixRecordEntry recordEntry;
        if (bakRel is not null)
        {
            string bakAbs = Path.Combine(fixDir, bakRel);
            if (!_fs.FileExists(bakAbs)) // never clobber a known-good .bak
            {
                _fs.CreateDirectory(Path.GetDirectoryName(bakAbs)!);
                _fs.CopyFile(dest, bakAbs, overwrite: false);
            }
            // Hash the ORIGINAL before it is overwritten; there is no second chance.
            recordEntry = new DenuvoFixRecordEntry
            {
                RelativePath = relPath,
                Action = "modified",
                BackupPath = bakRel,
                HashBefore = FileHash.Sha256(dest),
            };
        }
        else
        {
            recordEntry = new DenuvoFixRecordEntry { RelativePath = relPath, Action = "added" };
        }

        _fs.CreateDirectory(Path.GetDirectoryName(dest)!);
        try
        {
            using var dst = _fs.CreateFile(dest);
            ArchiveEntryIO.CopyBounded(entry, dst);
        }
        catch
        {
            // A truncated DLL is worse than a missing one — remove the partial write.
            try { _fs.DeleteFile(dest); } catch { /* best effort */ }
            throw;
        }

        // Hash what we just wrote. This is what a later revert checks the file against to
        // prove nothing has replaced it since — another fix layered on top, a game update, a
        // hand-edit. Set after the extract so it describes the file as it really landed.
        recordEntry.HashAfter = FileHash.Sha256(dest);
        return recordEntry;
    }

    // ── Fix revert ──────────────────────────────────────────────────

    public const string FixRecordDir = FixRecordStore.DirName;

    /// <summary>The revert record's on-disk form. Indented because users do open these by hand.</summary>
    private static string SerializeRecord(DenuvoFixRecord record) =>
        System.Text.Json.JsonSerializer.Serialize(
            record, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });

    /// <summary>
    /// A fix id can carry `/`, `:`, and other characters that are illegal in a Windows path segment
    /// (e.g. "online-fix:5e01e852-..."). Sanitise it for use as a folder/file name while keeping the
    /// raw id in the record itself.
    /// </summary>
    public static string SafeFixKey(string fixId) => FixRecordStore.SafeFixKey(fixId);

    /// <summary>Resolve the revert-record path for a given fix inside a game's install folder.</summary>
    public static string GetFixRecordPath(string installDir, string fixId) =>
        FixRecordStore.GetRecordPath(installDir, fixId);

    /// <summary>
    /// Resolve a relative path against the game folder, or null when it would escape it.
    /// </summary>
    /// <remarks>
    /// Both callers take the relative part from data we do not control: zip entry names on apply, and the
    /// revert record on revert. `Path.Combine(installDir, "../../../Windows/System32/x.dll")` happily
    /// resolves outside the game — the classic zip-slip shape — and the revert path DELETES what it
    /// resolves. The record also lives in a user-writable folder, and a fix archive can plant one for a
    /// different fix key that we would not overwrite. So neither side is trusted; both go through here.
    /// Same containment check as <c>DepotDownloaderService.TryDeleteCreatedFiles</c>.
    /// </remarks>
    private static string? ResolveInside(string root, string relative)
    {
        try
        {
            string rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            string full = Path.GetFullPath(Path.Combine(rootFull, relative));
            return full.StartsWith(rootFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                ? full
                : null;
        }
        catch { return null; } // malformed path (illegal chars, too long): treat as out of bounds
    }

    /// <summary>Read a fix's revert record from disk, or null if it doesn't exist.</summary>
    public static DenuvoFixRecord? ReadFixRecord(string recordPath) =>
        FixRecordStore.TryRead(recordPath);

    /// <summary>
    /// Revert a previously applied Denuvo fix: restore .bak files for modified entries, delete added
    /// files, then clean up the backup directory and the revert record.
    /// </summary>
    /// <remarks>
    /// This method is the SOLE emitter of revert feedback — done, partial, conflict, game-not-found,
    /// no-record and the catch-all — matching the apply path. Callers must not add a toast of their own:
    /// the view model used to show one on any failure, so every partial revert (the common case, from a
    /// locked file while the game is running) fired two toasts for a single action.
    /// </remarks>
    public JobResult RevertDenuvoFix(long appId, string fixId, string gameName)
    {
        try
        {
            string? installDir = library.GetInstallDir(appId);
            if (installDir is null)
            {
                string err = _strings.Format(StringKey.Fixes_Toast_GameNotFound_Body, gameName);
                toast.ShowError(_strings.Get(StringKey.Fixes_Toast_GameNotFound), err);
                return new JobResult(false, err);
            }

            string recordPath = GetFixRecordPath(installDir, fixId);
            var record = ReadFixRecord(recordPath);
            if (record is null)
            {
                string err = _strings.Get(StringKey.Fixes_Revert_NoRecord);
                toast.ShowError(_strings.Get(StringKey.Fixes_Revert_Failed), err);
                return new JobResult(false, err);
            }

            var (restored, deleted, errors, conflicts, conflictFile) =
                RevertDenuvoEntries(record, installDir);

            // Reported before plain errors because it is the only outcome the user can act on, and the
            // action is specific: revert the fix that was applied later, then come back to this one.
            if (conflicts > 0)
            {
                string conflictErr = string.Format(CultureInfo.CurrentCulture,
                    _strings.Get(StringKey.Fixes_Revert_Conflict_Body), conflictFile, conflicts);
                toast.ShowError(_strings.Get(StringKey.Fixes_Revert_Conflict), conflictErr);
                return new JobResult(false, conflictErr);
            }

            if (errors > 0)
            {
                // Backups and record stay put ON PURPOSE. The usual reason a revert fails is a locked
                // file because the game is running, and deleting the .bak files here would leave the user
                // half-reverted with no way to ever finish. Keeping them means the revert is simply
                // retryable once the game is closed. Same principle the apply path already follows: it
                // writes the record even on partial failure so the backups stay recoverable.
                string err = _strings.Format(StringKey.Fixes_Revert_Partial_Body, errors);
                toast.ShowError(_strings.Get(StringKey.Fixes_Revert_Partial), err);
                return new JobResult(false, err);
            }

            return FinishRevert(appId, fixId, installDir, recordPath, restored, deleted);
        }
        catch (Exception ex)
        {
            // "Couldn't revert", not "Couldn't apply" — this is the revert path, and the old title said
            // the opposite of what had just happened.
            toast.ShowError(_strings.Get(StringKey.Fixes_Revert_Failed), ex.Message, ex.ToString());
            return new JobResult(false, ex.Message);
        }
    }

    // ── Helpers ──────────────────────────────────────────────────────

    private enum RevertOutcome { Restored, Deleted, Conflict, Error, Skipped }

    // Fully reverted, so the backups have served their purpose and the record is what makes the
    // Revert button appear — both go, and the fix reads as un-applied again.
    private JobResult FinishRevert(long appId, string fixId, string installDir, string recordPath, int restored, int deleted)
    {
        string backupDir = Path.Combine(installDir, FixRecordDir, SafeFixKey(fixId));
        try { if (_fs.DirectoryExists(backupDir)) _fs.DeleteDirectory(backupDir, recursive: true); }
        catch (Exception ex) { PluginLog.Log($"Fix revert: backup dir '{backupDir}' not removed: {ex.Message}"); }
        try { if (_fs.FileExists(recordPath)) _fs.DeleteFile(recordPath); }
        catch (Exception ex)
        {
            // Leftover record keeps the Revert button visible for a fix that IS reverted —
            // confusing state, so it needs a trace.
            PluginLog.Log($"Fix revert: record '{recordPath}' not removed: {ex.Message}");
        }

        // Drop it from the index last, so the index is never emptier than the truth. If this fails the
        // stale entry is pruned on the next read anyway, since its record file is now gone.
        fixIndex.Remove(appId, fixId);

        string message = _strings.Format(StringKey.Fixes_Revert_Done_Body, restored, deleted);
        toast.Show(_strings.Get(StringKey.Fixes_Revert_Done), message);
        return new JobResult(true, message, installDir);
    }

    private (int Restored, int Deleted, int Errors, int Conflicts, string? ConflictFile)
        RevertDenuvoEntries(DenuvoFixRecord record, string installDir)
    {
        int restored = 0, deleted = 0, errors = 0, conflicts = 0;
        string? conflictFile = null;
        foreach (var entry in record.Files)
        {
            switch (RevertDenuvoEntry(entry, installDir))
            {
                case RevertOutcome.Restored: restored++; break;
                case RevertOutcome.Deleted: deleted++; break;
                case RevertOutcome.Error: errors++; break;
                case RevertOutcome.Conflict:
                    conflicts++;
                    conflictFile ??= entry.RelativePath;
                    break;
                case RevertOutcome.Skipped: break;
            }
        }
        return (restored, deleted, errors, conflicts, conflictFile);
    }

    private RevertOutcome RevertDenuvoEntry(DenuvoFixRecordEntry entry, string installDir)
    {
        // The record sits in a user-writable folder and a fix archive can plant one, so its
        // paths get the same containment check the extract does. This branch DELETES.
        if (ResolveInside(installDir, entry.RelativePath) is not { } dest)
            return RevertOutcome.Error;

        try
        {
            if (string.Equals(entry.Action, "modified") && entry.BackupPath is { } bakRel)
            {
                if (ResolveInside(Path.Combine(installDir, FixRecordDir), bakRel) is not { } bakAbs)
                    return RevertOutcome.Error;
                if (!_fs.FileExists(bakAbs))
                {
                    // The record says this file was modified, so a backup MUST exist. Missing
                    // means it was never written or something removed it, and the original is
                    // gone for good — the one case where the fixed file silently stays in place.
                    // Counting it as an error is the only honest outcome: reporting success here
                    // would tell the user their game is clean when it is still patched.
                    return RevertOutcome.Error;
                }

                // Only put the original back if the file on disk is still the one THIS fix wrote.
                // Two hashes count as ours: HashAfter (untouched since we applied) and HashBefore
                // (an earlier attempt already restored it, so a retry must not treat it as
                // foreign). Anything else means something replaced the file after us — most
                // likely a second fix layered on top, whose own backup holds our version — and
                // restoring would throw that away. Both hashes null is an old record, and
                // FileHash.Matches reads null as "nothing to check", so those revert as before.
                if (_fs.FileExists(dest)
                    && !FileHash.Matches(dest, entry.HashAfter)
                    && !FileHash.Matches(dest, entry.HashBefore))
                    return RevertOutcome.Conflict;

                // The .bak is NOT deleted here, deliberately. Backups are removed as a group once
                // the whole revert succeeds (see below). Deleting per-file would make a retry
                // after a partial failure impossible to tell apart from a lost backup: every
                // already-restored entry would come back as a missing .bak and fail forever.
                // Leaving them means a retry just re-copies, which is idempotent.
                _fs.CopyFile(bakAbs, dest, overwrite: true);
                return RevertOutcome.Restored;
            }

            if (string.Equals(entry.Action, "added") && _fs.FileExists(dest))
            {
                // This fix created the file, so deleting it is normally right — but not if
                // someone has since replaced it. Then the file is theirs, not ours.
                if (!FileHash.Matches(dest, entry.HashAfter))
                    return RevertOutcome.Conflict;
                _fs.DeleteFile(dest);
                return RevertOutcome.Deleted;
            }

            return RevertOutcome.Skipped;
        }
        catch { return RevertOutcome.Error; }
    }

    /// <summary>
    /// True if the file begins with the ZIP local-file-header magic (PK\x03\x04). A bare .lua (or any
    /// non-zip a source returned under a .zip name) returns false, so it installs as a loose lua.
    /// </summary>
    public static bool IsZip(string path)
    {
        try
        {
            using var stream = StaticFs.OpenRead(path);
            Span<byte> sig = stackalloc byte[4];
            return stream.Read(sig) == 4 && sig[0] == 0x50 && sig[1] == 0x4B && sig[2] == 0x03 && sig[3] == 0x04;
        }
        catch { return false; }
    }

    /// <summary>
    /// True if the file starts with Steam's depot-manifest magic (0x71F617D0, little-endian on disk).
    /// A cheap guard against storing something that merely arrived under a .manifest name.
    /// </summary>
    public static bool IsSteamManifest(string path)
    {
        try
        {
            using var stream = StaticFs.OpenRead(path);
            Span<byte> sig = stackalloc byte[4];
            return stream.Read(sig) == 4 &&
                   sig[0] == 0xD0 && sig[1] == 0x17 && sig[2] == 0xF6 && sig[3] == 0x71;
        }
        catch { return false; }
    }

    /// <summary>Best-effort delete of a staged download once it has been consumed.</summary>
    public static void DeleteStaged(string path)
    {
        try { if (StaticFs.FileExists(path)) StaticFs.DeleteFile(path); } catch { /* best effort */ }
    }
}
