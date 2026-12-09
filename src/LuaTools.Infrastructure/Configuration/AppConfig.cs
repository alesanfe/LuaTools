// Compiled-in endpoints live here BY DESIGN: this file IS the single place they may be
// defined (see CloudRedirectRepo's note — a settings.json override would let a tampered
// local config point exe/dll downloads at an attacker repo). S1075 suppressed file-wide
// because "extract the literal" would just move the same URL into a less-safe location.
#pragma warning disable S1075 // Hardcoded URIs are the point of the central config file
namespace LuaTools.Infrastructure.Configuration;

/// <summary>
/// Compiled-in client configuration. The Supabase URL and anon key are public
/// client values (they also ship in the lua.tools web bundle).
/// </summary>
public static class AppConfig
{
    public const string SupabaseUrl = "https://db.lua.tools";

    public const string SupabaseAnonKey =
        "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.eyJpYXQiOjE3NzYwMzkzNzYsImV4cCI6MTg5MzQ1NjAwMCwicm9sZSI6ImFub24iLCJpc3MiOiJzdXBhYmFzZSJ9.f_-K38u3odjltP-g_67FVmG32Vg-_-k-lNBvIaVUVBM";

    public const string ApiBaseUrl = "https://lua.tools";
    public const string LuaCloudUrl = "https://lua.tools/cloud";

    // Bot-provisioned (Discord /login placeholder) accounts use this email domain. Detecting it on
    // startup lets the app prompt the user to re-link their full lua.tools account.
    public const string BotAccountEmailDomain = "@bot.lua.tools";

    // Hubcap (hubcapmanifest.com): the app talks to this directly with the user's own API key
    // (no lua.tools proxy). Key + stats are managed in Settings; key-gated source downloads hit it.
    public const string HubcapBaseUrl = "https://hubcapmanifest.com";

    // Ryuu's Manifests (generator.ryuu.lol): the source "Ryuu" also reaches the picker through the
    // lua.tools proxy at a shared 25/day — but its real public API takes the user's OWN auth key
    // (X-Auth-Key header, issued via their Discord) at ~50/day. With Settings.RyuuApiKey set, Ryuu
    // downloads go direct here and never touch lua.tools.
    public const string RyuuBaseUrl = "https://generator.ryuu.lol";

    // manifest.steam.run: keyless depot-manifest API — /api/depot/{appid} enumerates depots and
    // /api/download_manifest?depot_id=&manifest_id= serves the .manifest itself (old ids included).
    // Covers the whole /api/givemethemanifestpunk residual without an account.
    public const string SteamRunBaseUrl = "https://manifest.steam.run";

    // ManifestDeX developer API (api.manifestdex.com): keyed (X-Manifestdex-Key, Pro membership) —
    // search/info/keys/manifestfile plus online-fix and bypass download links.
    public const string ManifestDexBaseUrl = "https://api.manifestdex.com";
    public const string ManifestDexSiteUrl = "https://manifestdex.com";

    // SteamGridDB API v2 — keyed (Bearer, user-supplied). Cover-art fallback only: consulted when
    // Steam's CDN + appdetails both fail to produce a header for an appid.
    public const string SteamGridDbBaseUrl = "https://www.steamgriddb.com/api/v2";
    public const string SteamGridDbKeyPageUrl = "https://www.steamgriddb.com/profile/preferences/api";

    /// <summary>Where users mint a Steam Web API key (domain + appid registration form).</summary>
    public const string SteamWebApiKeyPageUrl = "https://steamcommunity.com/dev/apikey";

    // Steam Web API — keyed (key= query param, user-supplied). Only used for ISteamUserStats
    // GetSchemaForGame (Goldberg achievement/stat schemas); never for store data.
    public const string SteamWebApiBaseUrl = "https://api.steampowered.com";

    /// <summary>Must be registered in Supabase Auth → Redirect URLs.</summary>
    public const int OAuthCallbackPort = 53789;
    public const string OAuthCallbackUrl = "http://localhost:53789/callback";

    // The standard lua.tools daily download cap (Hubcap-keyed downloads are exempt). Hardcoded here
    // because the web app enforces it inline with no API field exposing it; change in one place if it moves.
    public const int DailyDownloadLimit = 25;

    // Public upstream APIs the app calls directly (no lua.tools proxy needed for guest browsing).
    public const string SteamStoreSearchUrl = "https://store.steampowered.com/api/storesearch/";
    // Steam's storefront "featured categories" (top sellers, new releases, etc.). Drives the Add page's
    // featured strips. Public, no auth.
    public const string SteamFeaturedUrl = "https://store.steampowered.com/api/featuredcategories";

    // Community list of Steam "hardware" appids (Steam Deck, Index, controllers, VR headsets). Fetched
    // via GithubProxy (raw.githubusercontent.com → mirror fallback) and cached ~14 days, to filter
    // hardware out of featured/search. Array of { "appid": <long>, "name": ... } objects.
    public const string HardwareAppIdListUrl =
        "https://raw.githubusercontent.com/jsnli/steamappidlist/master/data/hardware_appid.json";

    // Steamless (atom0s): strips SteamStub DRM from a game's .exe. Downloaded via GithubProxy and
    // cached locally; the "Remove Steam DRM" Manage action runs Steamless.CLI.exe against the game's exe.
    public const string SteamlessRepo = "atom0s/Steamless";

    // CloudRedirect: the madoiscool fork carries fixes for current Steam builds (upstream
    // crghofficial/cloudredirect doesn't sync on them, and Selectively11 now redirects there).
    // The add-on installs/updates cloud_redirect.dll from its latest release, and the Mode page
    // "Manage" button downloads its CloudRedirect.exe GUI manager. Startup migration replaces any
    // dll that isn't a build of this repo (fork builds embed their own releases URL and would
    // otherwise only ever update from the repo they came from). Lookups iterate this ordered
    // candidate list — primary first, the older community forks as fallback.
    // Code-defined ONLY: a settings.json override would let a tampered local config point exe/dll
    // downloads at an attacker repo.
    public const string CloudRedirectRepo = "madoiscool/CloudRedirect";
    public static readonly string[] CloudRedirectRepoCandidates =
        [CloudRedirectRepo, "Vigno04/CloudRedirect"];

    // SteamAutoCrack: the Downloads page button fetches this release and launches its GUI.
    //
    // Three facts about the shipped asset drive how SteamAutoCrackService handles it:
    //   * GUI ONLY. The release contains a single exe and no SteamAutoCrack.CLI.exe, and that GUI parses
    //     no command-line arguments, so we can open it and nothing more. There is no way to drive a
    //     crack from here; the user does everything in their own window.
    //   * FRAMEWORK-DEPENDENT net10.0-windows. It is a single-file bundle but the runtime is NOT inside
    //     it (no hostpolicy/coreclr/System.Private.CoreLib, no includedFrameworks), so the .NET 10
    //     DESKTOP runtime must be present. We install it on demand via Velopack's Runtimes API.
    //   * Its zip has a real directory TREE (Goldberg/, TEMP/ beside the exe), unlike the flat zip
    //     DepotDownloaderService expects. Their exe resolves those paths from its own base directory,
    //     so extract without flattening.
    public const string SteamAutoCrackRepo = "SteamAutoCracks/Steam-auto-crack";

    // App-list providers (Manage page "all apps" catalog): Steam's public GetAppList plus the
    // Morrenus community mirror used as a richer fallback source. No auth on either.
    public const string SteamAppListUrl = "https://api.steampowered.com/ISteamApps/GetAppList/v2/";
    public const string MorrenusAppListUrl = "https://applist.morrenus.xyz/";

    // BetterSteamTools upstream manifest: the unlocker checks this .toml for the latest
    // opensteamtool build before downloading. Served from our fork's `updates` branch —
    // the signed manifest (SEC-002) is published there; GithubProxy still maps this
    // raw URL onto the jsDelivr mirror for blocked/throttled regions.
    public const string BstManifestUrl =
        "https://raw.githubusercontent.com/alesanfe/BetterSteamTools/refs/heads/updates/opensteamtool/latest.toml";

    // lancache-pics depot→app mappings (regix1/lancache-pics): ~300k depot ownership records built
    // hourly from Steam PICS. Stable release URL — always the latest dataset; DepotAppIndex compacts
    // it to a few MB local index. Lets pack depot-manifest urls resolve {appid} when the caller
    // can't name the game (CLI 'manifests fetch').
    public const string DepotMappingsUrl =
        "https://github.com/regix1/lancache-pics/releases/latest/download/pics_depot_mappings.json";

    // DepotDownloaderMod: downloads raw depot content from Steam's CDN using depot keys + a local manifest.
    // Powers the Depots page "Download" action.
    //
    // This is a RE-PACK we host ourselves, NOT the upstream SteamAutoCracks/DepotDownloaderMod repo, for two
    // reasons: upstream ships its assets as `Release.rar` (System.IO.Compression cannot read RAR), and its
    // build is framework-dependent net9.0 while this app is net8.0-windows, so users without the .NET 9
    // runtime couldn't run it. Note that adding a RAR reader would fix only the FIRST of those.
    //
    // The re-pack is produced automatically by the `repack.yml` workflow in that repo: on each upstream
    // release it rebuilds their source at that tag as a SELF-CONTAINED win-x64 publish and uploads a FLAT
    // zip. Both properties are load-bearing for DepotDownloaderService.EnsureToolAsync, which takes the
    // first `.zip` asset, extracts it straight into ToolDir, and then expects DepotDownloaderMod.exe at the
    // archive ROOT (unlike PluginInstallerService, it has no single-top-level-folder hoisting).
    public const string DepotDownloaderRepo = "mendy-tools/DepotDownloaderMod";
#pragma warning disable S5332 // SEC-001: backend is HTTP-only today; HTTPS migration is server-side pending
    public const string ManifestBackendUrl = "http://167.235.229.108";
#pragma warning restore S5332
    public const string ManifestBackendUserAgent = "secretgoonpoon";

    // The donate-keys endpoint gates on a DIFFERENT User-Agent than the manifest backend (it 403s
    // otherwise). This matches the LuaTools plugin's config.USER_AGENT.
    public const string DonateKeysUserAgent = "discord(dot)gg/luatools";

    // ── Umami analytics (anonymous app-launch counting) ──────────────
    public const string UmamiHost = "https://analytics.lua.tools";
    public const string UmamiWebsiteId = "820d782c-a434-424f-9f90-dee83dc6032e";
    public const string UmamiHostname = "desktop.lua.tools";

    /// <summary>
    /// Public GitHub repos hosting Velopack release assets, in priority order. The auto-updater reads its
    /// feed from the FIRST repo; if that whole repo is unreachable or gone (e.g. banned / DMCA'd / account
    /// removed. A failure the GitHub proxy mirrors can't fix, since they'd still point at a dead repo), it
    /// falls through to the next. Mirror repos are populated MANUALLY (re-upload the same Velopack assets to
    /// the backup only if the primary goes down). Each is still individually proxied for blocked regions.
    /// The backup slot below is a RESERVED placeholder — create that repo + upload only on failover need.
    /// </summary>
    public static readonly string[] GithubReleasesRepos =
    [
        "https://github.com/madoiscool/LuaTools",   // primary
        "https://github.com/mendy-tools/LuaTools",  // backup. Create this repo + re-upload the Velopack
                                                    // assets ONLY if the primary goes down (404s harmlessly
                                                    // until then; UpdateService just falls through past it).
    ];

    /// <summary>The primary releases repo (first in <see cref="GithubReleasesRepos"/>).</summary>
    public static string GithubReleasesRepo => GithubReleasesRepos[0];

    // ── Plugin releases (the store-page plugin manager fetches these) ──────────────
    // Separate from the app's own Velopack self-update repo above. Each release of this repo carries
    // `plugin.zip` (the frontend) + `winmm.dll` (the loader); the tag is the version (e.g. "v1.2").
    // Fetched + verified (by asset sha256 digest) through GithubProxy like everything else.
    public const string PluginReleasesOwner = "madoiscool";
    public const string PluginReleasesRepo = "LTSP";

    // ── GitHub proxy mirrors (for blocked/throttled regions, e.g. China) ──────────────
    // github.com / api.github.com are often unreachable in some countries. Any GitHub request is tried
    // DIRECT first, then prefixed onto the MATCHING mirrors ("<mirror>https://<github-url>") until one works.
    // Two capability classes: GithubProxy.Candidates picks by URL so we never make a guaranteed-wasted hop
    // (an API mirror 400s a download; a download mirror 403s the API):
    //   • API metadata (api.github.com): ONLY our self-hosted lua.tools/gh proxy can serve it. Server-side
    //     PAT (60→5000/hr) + cache. No PUBLIC proxy serves the REST API (they all 403 it), so there's no
    //     public backup here. Fixes the plugin release-metadata lookup in China / under rate-limit. 404s
    //     harmlessly until the /api/gh route is deployed, then lights up automatically.
    //   • Downloads (github.com releases / raw / objects): the public download proxies. lua.tools/gh is
    //     API-only (its route 400s downloads) so it is deliberately NOT in this list.
    public static readonly string[] GithubApiMirrors =
    [
        "https://lua.tools/api/gh/",   // self-hosted route (src/app/api/gh/[...rest]): proxies api.github.com with our PAT
    ];
    public static readonly string[] GithubDownloadMirrors =
    [
        "https://ghproxy.net/",    // download-only (verified live 2026-07)
        "https://ghfast.top/",     // download-only
        "https://gh.ddlc.top/",    // download-only
    ];
}
