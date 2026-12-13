using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LuaTools.Domain;
using LuaTools.Presentation.Services;
using LuaTools.Infrastructure.Downloads;
using LuaTools.Infrastructure.FileSystem;
using LuaTools.Domain.Downloads;
using LuaTools.Infrastructure.Sources;
using LuaTools.Application.Abstractions;

using System.Globalization;
namespace LuaTools.Presentation.ViewModels;

public sealed partial class AddViewModel : ObservableObject, IDisposable
{
    // ── Search ──────────────────────────────────────────────────────

    partial void OnSearchTextChanged(string value)
    {
        if (_suppressSearch) return;

        ResetResults();
        Details = null;

        // Cleared the box → back to the idle/featured state: dismiss the leftover install banner
        // (ResetResults already cleared Error). Otherwise HasInstallResult keeps the featured strips hidden.
        if (string.IsNullOrWhiteSpace(value))
            InstallStatus = null;

        string? appid = ExtractAppId(value);
        if (appid is not null)
        {
            IsResultsOpen = false;
            _ = FetchDetailsDebouncedAsync(appid);
            return;
        }

        _ = SearchDebouncedAsync(value);
    }

    private async Task SearchDebouncedAsync(string query)
    {
        var cts = _searchGate.Reset();
        try
        {
            await Task.Delay(350, cts.Token);
            if (string.IsNullOrWhiteSpace(query) || query.Length > 100)
            {
                SearchResults.Clear();
                IsResultsOpen = false;
                return;
            }

            // RES-004: game search is a lua.tools-backend call — when it can't be reached,
            // say so instead of running a request that fails into the generic "no results"
            // label (which would blame the query, not the connectivity).
            if (!_net.BackendReachable)
            {
                SearchResults.Clear();
                IsResultsOpen = false;
                SearchReturnedEmpty = true;
                NoResultsLabel = Resources.Strings.Add_OfflineSearch;
                return;
            }

            IsSearching = true;
            var results = await _api.SearchAsync(query.Trim(), cts.Token);
            if (cts.Token.IsCancellationRequested) return;

            SearchResults.Clear();
            // ADD-003: dedupe by appid — the storefront search occasionally returns the same
            // app twice (name variants), and a duplicate pick-list just looks broken.
            var seen = new HashSet<long>();
            foreach (var r in results)
            {
                r.HighlightTerm = query.Trim(); // ADD-003: match highlighting in the dropdown rows
                if (seen.Add(r.AppId) && !_hardware.IsBlacklisted(r.AppId))
                    SearchResults.Add(r); // hide Steam hardware
            }
            IsResultsOpen = SearchResults.Count > 0;
            // ADD-002: an empty result set used to close the dropdown silently — surface it instead.
            SearchReturnedEmpty = SearchResults.Count == 0;
            NoResultsLabel = SearchReturnedEmpty
                ? string.Format(CultureInfo.CurrentCulture, Resources.Strings.Add_NoResults, query.Trim())
                : null;
        }
        catch (OperationCanceledException) { /* superseded by newer input */ }
        catch (ApiException ex) { Error = ex.Message; }
        catch { /* network hiccup during typing. Ignore */ }
        finally
        {
            if (_searchGate.Owns(cts)) IsSearching = false;
        }
    }

    private async Task FetchDetailsDebouncedAsync(string appid)
    {
        var cts = _detailsGate.Reset();
        try
        {
            await Task.Delay(400, cts.Token);
            Details = await _api.GetDetailsAsync(appid, cts.Token);
            OnPropertyChanged(nameof(GenresText));
        }
        catch (OperationCanceledException) { /* superseded by a newer selection */ }
        catch { Details = null; /* details are a cosmetic side-panel — a failed fetch just stays empty */ }
    }

    [RelayCommand]
    private async Task SelectResultAsync(SteamSearchResult result)
    {
        _suppressSearch = true;
        SearchText = result.Name;
        _suppressSearch = false;

        IsResultsOpen = false;
        ResetResults();

        var cts = _detailsGate.Reset();
        try
        {
            Details = await _api.GetDetailsAsync(result.AppId.ToString(CultureInfo.InvariantCulture), cts.Token);
            OnPropertyChanged(nameof(GenresText));
        }
        catch (OperationCanceledException) { /* superseded by a newer selection */ }
        catch { Details = null; /* details are a cosmetic side-panel — a failed fetch just stays empty */ }
    }

    /// <summary>Click a featured-strip card → load that game's details (same path as a search result).</summary>
    [RelayCommand]
    private async Task SelectFeaturedAsync(FeaturedItem item)
    {
        if (item is null) return;
        _suppressSearch = true;
        SearchText = item.Name;
        _suppressSearch = false;

        IsResultsOpen = false;
        ResetResults();

        var cts = _detailsGate.Reset();
        try
        {
            Details = await _api.GetDetailsAsync(item.AppId.ToString(CultureInfo.InvariantCulture), cts.Token);
            OnPropertyChanged(nameof(GenresText));
        }
        catch (OperationCanceledException) { /* superseded by a newer selection */ }
        catch { Details = null; /* details are a cosmetic side-panel — a failed fetch just stays empty */ }
    }

    /// <summary>"Your games not yet added": locally-INSTALLED games first (from the appmanifests —
    /// the actionable set: no key, no network, instant), then owned-not-installed from GetOwnedGames
    /// when a steam-webapi key + steamid64 resolve, sorted by lifetime playtime. Opportunistic:
    /// no sources/failure → the strip just doesn't render.</summary>
    public async Task LoadLibraryMissingAsync()
    {
        if (LibraryMissing.Count > 0 || _libraryMissingTried) return; // once per session
        _libraryMissingTried = true;
        try
        {
            var dir = _steam?.StPlugInDir;
            var luas = dir is null || !_fs.DirectoryExists(dir) ? new HashSet<long>()
                : await Task.Run(() => LuaInstaller.EnumerateInstalled(dir).Select(i => i.AppId).ToHashSet());
            var local = await Task.Run(() =>
                _lib?.EnumerateInstalled().Where(g => !luas.Contains(g.AppId)).ToList() ?? []);
            await _hardware.EnsureFreshAsync();

            var seen = new HashSet<long>();
            foreach (var g in local.Where(g => !NonGameAppIds.Contains(g.AppId)
                && !_hardware.IsBlacklisted(g.AppId) && seen.Add(g.AppId)))
                LibraryMissing.Add(new FeaturedItem(g.AppId, g.Name,
                    Infrastructure.Caching.SteamAppInfoCache.GuessHeaderImageUrl(g.AppId),
                    LibrarySubtitle(g)));

            var key = _settings.KeyFor("steam-webapi");
            var steamId = _steam?.TryGetMostRecentSteamId64();
            if (_steamApi is not null && !string.IsNullOrEmpty(key) && steamId is not null
                && await _steamApi.GetOwnedGamesAsync(key, steamId) is { Count: > 0 } owned)
            {
                foreach (var g in owned
                    .Where(g => !luas.Contains(g.AppId) && !seen.Contains(g.AppId) && !_hardware.IsBlacklisted(g.AppId))
                    .OrderByDescending(g => g.PlaytimeForeverMin)
                    .Take(60)) // cap the API tail — a huge library doesn't need hundreds of cards
                {
                    LibraryMissing.Add(new FeaturedItem(g.AppId, g.Name,
                        Infrastructure.Caching.SteamAppInfoCache.GuessHeaderImageUrl(g.AppId)));
                }
            }
            OnPropertyChanged(nameof(HasLibraryMissing));
            OnPropertyChanged(nameof(ShowFeatured));
        }
        catch { /* opportunistic strip — failure just leaves it hidden */ }
    }

    /// <summary>"45 GB · 12 nov 2025" under a library card — install size plus the last-played date,
    /// both straight from the appmanifest. Either piece drops out when the manifest doesn't carry it
    /// (size unknown / never played), and both missing means no subtitle at all.</summary>
    private static string? LibrarySubtitle(Infrastructure.Platform.SteamLibraryService.InstalledGame g)
    {
        string? size = g.SizeOnDiskBytes > 0
            ? string.Format(CultureInfo.CurrentCulture, "{0:0.#} GB", g.SizeOnDiskBytes / (1024.0 * 1024 * 1024))
            : null;
        string? played = g.LastPlayedUnix > 0
            ? DateTimeOffset.FromUnixTimeSeconds(g.LastPlayedUnix).LocalDateTime.ToString("d MMM yyyy", CultureInfo.CurrentCulture)
            : null;
        return (size, played) switch
        {
            (not null, not null) => $"{size} · {played}",
            (not null, null) => size,
            (null, not null) => played,
            _ => null,
        };
    }

    /// <summary>Fetch the Steam featured strips once (top sellers + new releases). Best-effort: on failure
    /// the collections stay empty and the strips simply don't render. Steam hardware (Deck, Index, …) is
    /// filtered out via the hardware blacklist.</summary>
    public async Task LoadFeaturedAsync()
    {
        _ = LoadLibraryMissingAsync(); // same idle trigger; independent fetch
        if (TopSellers.Count > 0 || NewReleases.Count > 0) return; // already loaded
        // ADD-002: track the load so the idle page can show progress + a retryable failure instead of
        // looking empty. Best-effort: a failure only empties the strips, it never blocks the page.
        IsFeaturedLoading = true;
        FeaturedFailed = false;
        try
        {
            await _hardware.EnsureFreshAsync(); // make sure the blacklist is current before filtering
            var (top, fresh) = await _api.GetFeaturedAsync(CancellationToken.None);
            foreach (var i in top.Where(i => !_hardware.IsBlacklisted(i.Id)))
                TopSellers.Add(new FeaturedItem(i.Id, i.Name, i.LargeCapsuleImage));
            foreach (var i in fresh.Where(i => !_hardware.IsBlacklisted(i.Id)))
                NewReleases.Add(new FeaturedItem(i.Id, i.Name, i.LargeCapsuleImage));
        }
        catch { FeaturedFailed = true; }
        finally
        {
            IsFeaturedLoading = false;
            OnPropertyChanged(nameof(HasTopSellers));
            OnPropertyChanged(nameof(HasNewReleases));
            OnPropertyChanged(nameof(ShowFeatured));
        }
    }

    /// <summary>ADD-002: single "Retry" affordance next to any error — re-runs whichever operation
    /// produced it (fetch when a game is loaded, the last search, or the featured strips).</summary>
    [RelayCommand]
    private void Retry()
    {
        Error = null;
        if (HasDetails) { _ = FetchCommand.ExecuteAsync(null); return; }
        if (!string.IsNullOrWhiteSpace(SearchText)) { OnSearchTextChanged(SearchText); return; }
        _ = LoadFeaturedAsync();
    }

    [RelayCommand]
    private void CloseResults() => IsResultsOpen = false;

    // ── Fetch (sources or DLC info, depending on app type) ─────────

    private bool CanFetch() => HasDetails && !IsChecking;

    // Non-DLC path: source selection rules live in ManifestSourceSelector (ARCH-002) — ordering,
    // synthesized Hubcap row, keyless lock and the FastFetch pick all come back typed.
    private async Task FetchSourcesAsync()
    {
        var details = Details!;
        var res = await _selector.ResolveAsync(details.AppId, CancellationToken.None);
        // PERF-003: the user may have picked another game while ResolveAsync was in flight —
        // the stale fetch must not repopulate Sources with the old app's rows.
        if (!ReferenceEquals(Details, details)) return;
        foreach (var c in res.Rows)
            Sources.Add(new SourceRowViewModel(this, c));

        await ApplyHubcapStateAsync();

        if (FastFetch)
        {
            var pick = await _selector.FastPickAsync(res, CancellationToken.None);
            var best = pick is null ? null : Sources.FirstOrDefault(s => string.Equals(s.Name, pick.Pick.Name));
            if (best is null || !best.CanDownload)
            {
                Error = Resources.Strings.Add_FastFetch_NoSource;
                return;
            }
            _fastFetchSource = best.DisplayName;
            await DownloadFromSourceAsync(best);
        }
        else
        {
            SourcesLoaded = true;
            await RefreshStandardUsageAsync();
        }
    }

    [RelayCommand(CanExecute = nameof(CanFetch))]
    private async Task FetchAsync()
    {
        if (Details is null) return;
        ResetResults();
        IsChecking = true;
        try
        {
            if (Details.IsDlc)
            {
                if (Details.BaseAppId is null)
                {
                    Error = Resources.Strings.Add_Err_BaseGame;
                    return;
                }
                var details = Details;
                string appid = details.AppId.ToString(CultureInfo.InvariantCulture);
                // Keyless first: steamcmd's public appinfo describes the DLC's depots for guests too.
                // The login-only API is just the fallback for when steamcmd can't describe either app.
                DlcInfo = await _api.GetDlcInfoLocalAsync(appid, details.BaseAppId, CancellationToken.None);
                if (DlcInfo is null && await PromptSignInIfGuestAsync(Resources.Strings.Add_SignIn_Dlc)) return;
                DlcInfo ??= await _api.GetDlcInfoAsync(appid, details.BaseAppId, CancellationToken.None);
                // PERF-003: same stale-write guard as FetchSourcesAsync — don't repopulate
                // after the user moved to another game.
                if (!ReferenceEquals(Details, details)) return;
                DlcDepots.Clear();
                // Included depots first, then missing: mirrors the website ordering
                foreach (var d in DlcInfo?.Depots.OrderByDescending(d => d.Included) ?? Enumerable.Empty<DlcDepot>())
                    DlcDepots.Add(d);
            }
            else
            {
                var detailsSnapshot = Details;
                await FetchSourcesAsync();
                // PR40: fix banner lookup fires alongside/after the fetch, never blocking it.
                if (detailsSnapshot is not null)
                    CheckFixesAfterFetch(detailsSnapshot.AppId, detailsSnapshot);
            }
        }
        catch (ApiException ex)
        {
            Error = ex.Message;
        }
        catch (Exception)
        {
            Error = Resources.Strings.Add_Err_Generic;
        }
        finally
        {
            IsChecking = false;
        }
    }

    private async Task ApplyHubcapStateAsync()
    {
        var keyRows = Sources.Where(s => s.NeedsKey).ToList();
        if (keyRows.Count == 0) return;

        // Keyless rows came back locked from the selector already; with a key set the real lock
        // state comes from the Hubcap quota ("12/25" badge + out-of-quota lock).
        if (string.IsNullOrEmpty(_settings.HubcapApiKey)) return;
        var stats = await _selector.GetHubcapQuotaAsync(CancellationToken.None);
        foreach (var row in keyRows)
        {
            row.IsLocked = stats?.CanMakeRequests != true;
            if (stats is not null)
                row.StatsText = UsageBadge.Format(stats.DailyUsage, stats.DailyLimit);
        }
    }

    /// <summary>
    /// Refresh the standard "X/25" daily usage badge on every non-Hubcap source row (those count
    /// toward the lua.tools daily limit; Hubcap sources show their own X/800 instead). Signed-in only.
    /// </summary>
    public async Task RefreshStandardUsageAsync()
    {
        // Pack rows are excluded: they fetch straight from their declared url, never counting toward
        // the lua.tools daily limit this badge reports. Local-folder rows likewise — bytes already
        // on disk can't spend a quota.
        var standardRows = Sources.Where(s => !s.NeedsKey && !s.IsPack && !s.IsLocal).ToList();
        if (standardRows.Count == 0) return;
        if (_auth.IsGuest) return;

        var usageTask = _api.GetStandardUsageAsync(CancellationToken.None);
        var supporterTask = _api.GetSupporterStatusAsync(CancellationToken.None);
        // The server count spans devices and wins whenever it answers; the local counter — written
        // by the API client on every real manifest/denuvo download — is the fallback for a signed-in
        // user whose usage read failed (backend down, Supabase unreachable).
        var usage = await usageTask
            ?? (_usage is null ? null : new StandardUsage(_usage.TodayCount, AppConfig.DailyDownloadLimit));
        bool isSupporter = (await supporterTask)?.IsSupporter == true;

        foreach (var row in standardRows)
        {
            row.IsSupporter = isSupporter;
            if (usage is null) continue;
            row.StatsText = UsageBadge.Format(usage.Used, usage.Limit, isSupporter);
        }
    }

    // ── Downloads ───────────────────────────────────────────────────

    /// <summary>
    /// Base-game manifest zip. Builds a job and hands it to the shared queue; the download, the
    /// overwrite confirmation and the install all happen there.
    /// </summary>
    /// <remarks>
    /// Returns as soon as the item is queued, so several games can be added back to back. The old
    /// "one at a time" behaviour came from a <c>Sources.Any(s =&gt; s.IsDownloading)</c> gate; duplicate
    /// suppression is now the queue's DedupeKey, and the queue's concurrency cap (default 1) decides
    /// how many actually run at once.
    /// </remarks>
    public async Task<DownloadItem?> DownloadFromSourceAsync(SourceRowViewModel source)
    {
        if (Details is null) return null;

        // Hubcap downloads use the user's OWN key and never touch lua.tools, so a guest with a key
        // configured can download without signing in. Ryuu with the user's own auth key behaves the
        // same way — it goes direct to generator.ryuu.lol. A pack source is fetched straight from
        // the url its file names and never touches lua.tools either, so a lua.tools account has no
        // bearing on it. Every other source still needs a lua.tools account.
        bool ownKeySource =
            (source.NeedsKey && !string.IsNullOrEmpty(_settings.HubcapApiKey))
            || (string.Equals(source.Name, LuaTools.Infrastructure.Sources.RyuuService.SourceName, StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrEmpty(_settings.RyuuApiKey));
        if (!ownKeySource && !source.IsPack && !source.IsLocal
            && await PromptSignInIfGuestAsync(Resources.Strings.Add_SignIn_Download)) return null;

        Error = null;
        LastDownload = null;
        InstallStatus = null;

        // Captured now, not read from Details later: once the download is backgrounded the user can load
        // a different game before the confirmation appears, and the dialog must still name THIS one.
        long appId = Details.AppId;
        string gameName = Details.Name;
        bool needsKey = source.NeedsKey;

        var job = _jobs.CreateManifestJob(
            appId, gameName, source.Name, needsKey,
            // Silent/headless installs have no surfaced window to confirm on, so they skip the gate.
            confirm: _silentInstall ? null : (file, _, ct) => ConfirmOverwriteAsync(file, appId, gameName, ct),
            onFinished: (item, result) => OnManifestFinished(item, result, needsKey),
            onReveal: () => NavigateToGame?.Invoke(appId));

        var queued = _queue.Enqueue(job);
        source.QueueItem = queued;
#pragma warning disable IDISP003 // queue-owned item reference, not ours to dispose
        _lastEnqueued = queued;
#pragma warning restore IDISP003
        return queued;
    }

    /// <summary>DLC lua: download and install silently (it's just an unlock, no confirm).</summary>
    /// <remarks>No sign-in gate: the job builds the lua keylessly first (pack luaFile source or a
    /// minimal addappid), and only falls back to the account-gated API generator when those can't
    /// answer — a guest gets the local build rather than a sign-in wall.</remarks>
    [RelayCommand]
    private void GenerateDlc()
    {
        if (Details?.BaseAppId is null) return;

        Error = null;
        LastDownload = null;
        InstallStatus = null;

        long appId = Details.AppId;
        var job = _jobs.CreateDlcJob(
            appId, Details.BaseAppId, Details.Name,
            onFinished: (item, result) => OnManifestFinished(item, result, needsKey: false),
            onReveal: () => NavigateToGame?.Invoke(appId));

#pragma warning disable IDISP003 // queue-owned item references, not ours to dispose
        DlcQueueItem = _lastEnqueued = _queue.Enqueue(job);
#pragma warning restore IDISP003
    }

    /// <summary>
    /// Terminal callback for a manifest/DLC job: drive the install banner and refresh the usage badge.
    /// Runs on the dispatcher.
    /// </summary>
    private void OnManifestFinished(DownloadItem item, JobResult? result, bool needsKey)
    {
        _installedAppId = item.AppId; // the banner's "Reveal" target, even after the search is cleared

        if (result is null)
        {
            // Cancelled, or failed before the install phase. item.Message already holds the reason.
            if (item.Status == DownloadStatus.Failed) Error = item.Message;
            else { InstallStatus = item.Message; InstallFailed = false; }
        }
        else
        {
            InstallFailed = !result.Ok;
            InstallStatus = result.Message;
            if (result.Ok && _fastFetchSource is not null)
            {
                InstallStatus += " " + string.Format(Resources.Strings.Add_FastFetch_Via, _fastFetchSource);
                _fastFetchSource = null;
            }
        }

        // Usage just changed: Hubcap against the key's own quota, everything else against the 25/day.
        _ = needsKey ? ApplyHubcapStateAsync() : RefreshStandardUsageAsync();
    }
}
