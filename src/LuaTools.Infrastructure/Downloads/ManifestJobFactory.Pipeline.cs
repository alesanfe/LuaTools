using System.IO;
using LuaTools.Application.Sources;
using LuaTools.Domain;
using Microsoft.Extensions.Logging;

using System.Globalization;
namespace LuaTools.Infrastructure.Downloads;

public partial class ManifestJobFactory {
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
        // LT-DL-TOKEN-001: the token is resolved here, at the external boundary, rather than threaded
        // from the job layer — resolution is one small lua parse, and the native path needs no token:
        // when it can't serve a depot it returns null and this same fallback chain takes over.
        return await depotTool.RunAsync(
            appId, ready, keysFile, outDir, validate, relay, ct, phases, created,
            depotTool.ResolveAppToken(appId)).ConfigureAwait(false);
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
}
