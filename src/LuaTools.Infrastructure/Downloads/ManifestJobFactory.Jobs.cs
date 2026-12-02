using System.IO;
using LuaTools.Application.Sources;
using LuaTools.Domain;
using Microsoft.Extensions.Logging;

using System.Globalization;
namespace LuaTools.Infrastructure.Downloads;

public partial class ManifestJobFactory {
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
}
