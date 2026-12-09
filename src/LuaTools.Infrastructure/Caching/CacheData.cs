using System.IO;
using System.Text.Json;

namespace LuaTools.Infrastructure.Caching;


/// <summary>App-tracked bookkeeping (not user settings). Install fingerprints, cached digests, etc.</summary>
public class CacheData
{
    // ── OpenSteamTools install fingerprint (Mode page up-to-date check) ──
    public string? OpenSteamToolsInstalledVersion { get; set; }
    public string? OpenSteamToolsInstalledZipDigest { get; set; }

    // ── Steam appdetails rate-limit window (rolling ~200 req / ~200s per IP) ──
    // Unix-ms timestamps of recent requests, so the sliding window survives restarts and we don't
    // burst fresh into a still-counting window.
    public IList<long> SteamApiRequestTimes { get; set; } = [];

    // ── Donate Keys dedup (permanent) ────────────────────────────────
    // Appids whose decryption keys have already been donated. The backend accepts each depot only
    // once per IP, so this is permanent. A donated appid is never re-sent.
    public IList<string> DonatedAppIds { get; set; } = [];

    // ── Hardware appid blacklist (refreshed from GitHub, ~14-day TTL) ──
    // Steam "hardware" appids (Deck, Index, controllers, VR) to hide from featured/search.
    public IList<long> HardwareAppIds { get; set; } = [];
    public long HardwareAppIdsFetchedAtMs { get; set; } // Unix-ms of last successful fetch; 0 = never

    // ── Loaded-apps notification list (dismissable) ──────────────────
    // Appids the plugin surfaces as "recently loaded" on the store page; cleared on dismiss.
    // Replaces the old Lua backend's loadedappids.txt.
    public IList<long> LoadedAppIds { get; set; } = [];

    // ── First-run onboarding ─────────────────────────────────────────
    // True once the user has seen (and dismissed) the welcome overlay, or the app decided they're
    // already set up. Kept in cache (not settings). It's app bookkeeping, not a user preference.
    public bool OnboardingComplete { get; set; }

    // True from the moment a stored "Ost" mode is rewritten to Bst until BST's files are installed over
    // the OST ones. Survives restarts so an offline launch retries.
    public bool OstMigrationPending { get; set; }

    // ── Downloads tab history ────────────────────────────────────────
    // Finished downloads shown in the Downloads tab, newest first, capped. Records only: a queued job
    // holds delegates and can't be serialized, so nothing here is resumable.
    public IList<DownloadHistoryRecord> DownloadHistory { get; set; } = [];

    // ── Downloaded tool fingerprints (DepotDownloader, Steamless, SteamAutoCrack) ──
    // The release tag last installed, plus when we last asked GitHub. Without these the tools were
    // fetched once by a bare File.Exists check and then pinned forever, which matters now that the
    // DepotDownloader re-pack republishes on every upstream release. CheckedAtMs is Unix-ms; 0 = never.
    public string? DepotDownloaderVersion { get; set; }
    public long DepotDownloaderCheckedAtMs { get; set; }
    public string? SteamlessVersion { get; set; }
    public long SteamlessCheckedAtMs { get; set; }
    public string? SteamAutoCrackVersion { get; set; }
    public long SteamAutoCrackCheckedAtMs { get; set; }
}
