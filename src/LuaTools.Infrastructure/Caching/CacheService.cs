using System.IO;
using System.Text.Json;

namespace LuaTools.Infrastructure.Caching;

/// <summary>
/// Persists internal app state to %AppData%\LuaToolsGui\cache.json. Distinct from user-facing
/// settings (SettingsService). Use this for values the app records about itself (versions/hashes
/// of installed components, cached lookups), not for choices the user makes.
/// </summary>
public class CacheService
{
    private static readonly string Dir =
        Path.Combine(Platform.AppData.Dir);

    private readonly string _dir;
    private readonly string _filePath;
    private readonly string _tmpPath;

    /// <summary>
    /// Serializes every read-modify-write of the cache.
    /// </summary>
    /// <remarks>
    /// Writers now come from several threads at once: the download queue persists history from the
    /// dispatcher whenever an item finishes, while DepotDownloaderService and SteamlessService record
    /// tool versions from background threads mid-download. Two unsynchronized writers could interleave
    /// the file write or lose each other's field, and <see cref="Load"/> silently resets to an empty
    /// cache on a parse failure — which would quietly wipe DonatedAppIds, a list that is permanent by
    /// design because the backend accepts each depot only once per IP.
    /// </remarks>
    private readonly object _gate = new();
    private readonly IFileSystem _fs;

    private CacheData _cache = new();

    public CacheService(IFileSystem? fs = null)
        : this(Path.Combine(Dir, "cache.json"), fs)
    { }

    /// <summary>Test seam: persist to an isolated cache file instead of the shared per-user cache.</summary>
    internal CacheService(string filePath, IFileSystem? fs = null)
    {
        _fs = fs ?? PhysicalFileSystem.Instance;
        _filePath = filePath;
        _tmpPath = filePath + ".tmp";
        _dir = Path.GetDirectoryName(filePath) is { Length: > 0 } dir ? dir : Dir;
        Load();
    }

    /// <summary>OpenSteamTools: the release tag last installed (for the up-to-date check).</summary>
    public string? OpenSteamToolsInstalledVersion
    {
        get => _cache.OpenSteamToolsInstalledVersion;
        set { _cache.OpenSteamToolsInstalledVersion = string.IsNullOrWhiteSpace(value) ? null : value; Save(); }
    }

    /// <summary>OpenSteamTools: sha256 of the release zip last installed (inner DLL hashes aren't published).</summary>
    public string? OpenSteamToolsInstalledZipDigest
    {
        get => _cache.OpenSteamToolsInstalledZipDigest;
        set { _cache.OpenSteamToolsInstalledZipDigest = string.IsNullOrWhiteSpace(value) ? null : value; Save(); }
    }

    /// <summary>Unix-ms timestamps of recent Steam appdetails requests (rolling rate-limit window).</summary>
    public IReadOnlyList<long> GetSteamApiRequestTimes() => _cache.SteamApiRequestTimes.ToList();

    /// <summary>Persist the current rate-limit window (called periodically by the limiter, not per request).</summary>
    public void SaveSteamApiRequestTimes(IEnumerable<long> times)
    {
        _cache.SteamApiRequestTimes = times.ToList();
        Save();
    }

    // ── Donate Keys dedup (permanent) ────────────────────────────────

    /// <summary>Appids whose keys have already been donated (never re-sent).</summary>
    public IReadOnlyCollection<string> GetDonatedAppIds() => _cache.DonatedAppIds.ToList();

    public void SaveDonatedAppIds(IEnumerable<string> appIds)
    {
        _cache.DonatedAppIds = appIds.Distinct(StringComparer.Ordinal).ToList();
        Save();
    }

    // ── Hardware appid blacklist ─────────────────────────────────────

    /// <summary>Cached hardware appids to filter out of featured/search.</summary>
    public IReadOnlyList<long> GetHardwareAppIds() => _cache.HardwareAppIds.ToList();

    /// <summary>Unix-ms of the last successful blacklist fetch (0 = never), for the TTL check.</summary>
    public long GetHardwareAppIdsFetchedAt() => _cache.HardwareAppIdsFetchedAtMs;

    public void SaveHardwareAppIds(IEnumerable<long> ids, long fetchedAtMs)
    {
        _cache.HardwareAppIds = ids.Distinct().ToList();
        _cache.HardwareAppIdsFetchedAtMs = fetchedAtMs;
        Save();
    }

    // ── Loaded-apps notification list ────────────────────────────────

    /// <summary>Appids surfaced as "recently loaded" on the store page (dismissable).</summary>
    public IReadOnlyList<long> GetLoadedAppIds() => _cache.LoadedAppIds.ToList();

    public void SaveLoadedAppIds(IEnumerable<long> ids)
    {
        _cache.LoadedAppIds = ids.Distinct().ToList();
        Save();
    }

    // ── Downloads tab history ────────────────────────────────────────

    /// <summary>Finished downloads, newest first.</summary>
    public IReadOnlyList<DownloadHistoryRecord> GetDownloadHistory() => _cache.DownloadHistory.ToList();

    /// <summary>Replace the history, keeping only the newest <paramref name="cap"/> entries.</summary>
    public void SaveDownloadHistory(IEnumerable<DownloadHistoryRecord> records, int cap = 100)
    {
        _cache.DownloadHistory = records
            .OrderByDescending(r => r.CompletedAtMs)
            .Take(cap)
            .ToList();
        Save();
    }

    // ── Downloaded tool fingerprints ─────────────────────────────────

    /// <summary>Release tag of the installed DepotDownloader, or null if never recorded.</summary>
    public string? DepotDownloaderVersion
    {
        get => _cache.DepotDownloaderVersion;
        set { _cache.DepotDownloaderVersion = string.IsNullOrWhiteSpace(value) ? null : value; Save(); }
    }

    /// <summary>Unix-ms of the last successful DepotDownloader release check; 0 = never.</summary>
    public long DepotDownloaderCheckedAtMs
    {
        get => _cache.DepotDownloaderCheckedAtMs;
        set { _cache.DepotDownloaderCheckedAtMs = value; Save(); }
    }

    /// <summary>Release tag of the installed Steamless, or null if never recorded.</summary>
    public string? SteamlessVersion
    {
        get => _cache.SteamlessVersion;
        set { _cache.SteamlessVersion = string.IsNullOrWhiteSpace(value) ? null : value; Save(); }
    }

    /// <summary>Unix-ms of the last successful Steamless release check; 0 = never.</summary>
    public long SteamlessCheckedAtMs
    {
        get => _cache.SteamlessCheckedAtMs;
        set { _cache.SteamlessCheckedAtMs = value; Save(); }
    }

    /// <summary>Release tag of the installed SteamAutoCrack, or null if never recorded.</summary>
    public string? SteamAutoCrackVersion
    {
        get => _cache.SteamAutoCrackVersion;
        set { _cache.SteamAutoCrackVersion = string.IsNullOrWhiteSpace(value) ? null : value; Save(); }
    }

    /// <summary>Unix-ms of the last successful SteamAutoCrack release check; 0 = never.</summary>
    public long SteamAutoCrackCheckedAtMs
    {
        get => _cache.SteamAutoCrackCheckedAtMs;
        set { _cache.SteamAutoCrackCheckedAtMs = value; Save(); }
    }

    /// <summary>Clear the loaded-apps notification list (ReadLoadedApps → DismissLoadedApps).</summary>
    public void ClearLoadedAppIds()
    {
        _cache.LoadedAppIds = [];
        Save();
    }

    /// <summary>Remove a single appid from the loaded-apps notification list (e.g. after its Lua is
    /// removed) so a removed game doesn't linger in the "recently added" popup.</summary>
    public void RemoveLoadedAppId(long id)
    {
        if (_cache.LoadedAppIds.Remove(id))
            Save();
    }

    /// <summary>True once the first-run onboarding overlay has been completed (or auto-skipped because the
    /// user is already set up). Persisted so it shows at most once.</summary>
    public bool OnboardingComplete
    {
        get => _cache.OnboardingComplete;
        set { _cache.OnboardingComplete = value; Save(); }
    }

    /// <summary>An ex-OST install still needs BST's files. See UnlockerService.MigrateLegacyOstAsync.</summary>
    public bool OstMigrationPending
    {
        get => _cache.OstMigrationPending;
        set { _cache.OstMigrationPending = value; Save(); }
    }

    private void Load()
    {
        try
        {
            if (_fs.FileExists(_filePath))
                _cache = JsonSerializer.Deserialize<CacheData>(_fs.ReadAllText(_filePath)) ?? new CacheData();
        }
        catch
        {
            _cache = new CacheData();
        }
    }

    private void Save()
    {
        lock (_gate) { SaveLocked(); }
    }

    private void SaveLocked()
    {
        bool empty = _cache.OpenSteamToolsInstalledVersion is null
            && _cache.OpenSteamToolsInstalledZipDigest is null
            && _cache.SteamApiRequestTimes.Count == 0
            && _cache.DonatedAppIds.Count == 0
            && _cache.HardwareAppIds.Count == 0
            && _cache.HardwareAppIdsFetchedAtMs == 0
            && _cache.LoadedAppIds.Count == 0
            && !_cache.OnboardingComplete
            && !_cache.OstMigrationPending
            && _cache.DownloadHistory.Count == 0
            && _cache.DepotDownloaderVersion is null
            && _cache.DepotDownloaderCheckedAtMs == 0
            && _cache.SteamlessVersion is null
            && _cache.SteamlessCheckedAtMs == 0
            && _cache.SteamAutoCrackVersion is null
            && _cache.SteamAutoCrackCheckedAtMs == 0;
        if (empty)
        {
            try { if (_fs.FileExists(_filePath)) _fs.DeleteFile(_filePath); } catch { /* best effort */ }
            return;
        }

        _fs.CreateDirectory(_dir);

        // Write-then-move, the same shape SettingsService uses. A bare WriteAllText that is interrupted
        // (crash, power loss, or a second writer) leaves truncated JSON, and Load() answers that by
        // resetting to an empty cache — silently discarding everything, including the permanent
        // DonatedAppIds list. File.Move over an existing file is atomic on NTFS.
        string json = JsonSerializer.Serialize(_cache, new JsonSerializerOptions { WriteIndented = true });
        _fs.WriteAllText(_tmpPath, json);
        _fs.MoveFile(_tmpPath, _filePath, overwrite: true);
    }
}
