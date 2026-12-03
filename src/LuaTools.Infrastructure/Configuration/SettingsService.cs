using System.IO;
using System.Reflection;
using System.Text.Json;

namespace LuaTools.Infrastructure.Configuration;

public class SettingsService : IProviderSecrets
{
    // PORT-001/TEST-006: honors LUATOOLS_DATA_DIR like IPlatformPaths does, so an isolated
    // profile redirects settings.json too (evaluated once at type init — set it before launch).
    private static readonly string Dir =
        Environment.GetEnvironmentVariable("LUATOOLS_DATA_DIR") is { Length: > 0 } override_
            ? override_
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LuaToolsGui");
    private static readonly string FilePath = Path.Combine(Dir, "settings.json");

    private readonly string _filePath;
    private readonly string _tmpPath;
    private readonly string _bakPath;
    private AppSettings _settings = new();
    private readonly SecureCredentialStore _creds;
    private readonly IFileSystem _fs;

    public SettingsService(IFileSystem? fs = null) : this(FilePath, fs: fs) { }

    /// <summary>Test seam: settings + credentials under a caller-chosen directory.</summary>
    internal SettingsService(string settingsFilePath, string? secretsDir = null, IFileSystem? fs = null)
    {
        _fs = fs ?? PhysicalFileSystem.Instance;
        _filePath = settingsFilePath;
        _tmpPath = settingsFilePath + ".tmp";
        _bakPath = settingsFilePath + ".bak";
        _creds = secretsDir is null ? new SecureCredentialStore() : new SecureCredentialStore(secretsDir);
        Load();
    }

    /// <summary>User-chosen Steam folder. Null = auto-detect from registry. Persisted only when set.</summary>
    public string? SteamPathOverride
    {
        get => _settings.SteamPathOverride;
        set
        {
            _settings.SteamPathOverride = string.IsNullOrWhiteSpace(value) ? null : value;
            Save();
        }
    }

    /// <summary>Selected unlocker backend ("SteamTools" | "OpenSteamTools"), or null if never chosen.</summary>
    public string? SelectedMode
    {
        get => _settings.SelectedMode;
        set { _settings.SelectedMode = string.IsNullOrWhiteSpace(value) ? null : value; Save(); }
    }

    /// <summary>When true (default), installs don't lock manifests so apps keep auto-updating.</summary>
    public bool AutoUpdateApps
    {
        get => _settings.AutoUpdateApps ?? true; // default ON
        set { _settings.AutoUpdateApps = value; Save(); }
    }

    /// <summary>When true (default), donate spare Steam decryption keys to the community pool.</summary>
    public bool DonateKeys
    {
        get => _settings.DonateKeys ?? true; // default ON
        set { _settings.DonateKeys = value; Save(); }
    }

    /// <summary>When true (default), depot-key resolution may read the user's own Steam
    /// config.vdf keys. Independent from <see cref="DonateKeys"/> — local read only, nothing
    /// leaves the machine.</summary>
    public bool LocalDepotKeys
    {
        get => _settings.LocalDepotKeys ?? true; // default ON
        set { _settings.LocalDepotKeys = value; Save(); }
    }

    // ── LT-UNLOCK-013 flags: read-only here, default OFF, surfaced in diagnostics ──
    // Diagnostics reflect over these properties (CollectConfig) — booleans only, no secrets.
    // None of them can lift an LT-UNLOCK-016 application block.
    public bool UnlockTicketInspection => _settings.UnlockTicketInspection == true;
    public bool UnlockTicketExtraction => _settings.UnlockTicketExtraction == true;
    public bool UnlockDenuvoCompatibility => _settings.UnlockDenuvoCompatibility == true;
    public bool UnlockSteamStubCompatibility => _settings.UnlockSteamStubCompatibility == true;
    public bool UnlockFamilySharing => _settings.UnlockFamilySharing == true;
    public bool UnlockOnlineFix => _settings.UnlockOnlineFix == true;
    public bool LuaSetAppTicket => _settings.LuaSetAppTicket == true;
    public bool LuaSetLegacyCdKey => _settings.LuaSetLegacyCdKey == true;
    public bool LuaRestrictedRoundTrip => _settings.LuaRestrictedRoundTrip == true;

    /// <summary>Global download cap: how many items may be in Downloading at once. 0 = unlimited
    /// (default — the historical no-cap behavior).</summary>
    public int MaxConcurrentDownloads
    {
        get => _settings.MaxConcurrentDownloads ?? 0;
        set { _settings.MaxConcurrentDownloads = Math.Max(0, value); Save(); }
    }

    /// <summary>Cap on concurrent Depot downloads (default 1 — the downloader serializes depot
    /// runs anyway, so this just keeps extra rows honest). 0 = unlimited.</summary>
    public int MaxConcurrentDepotDownloads
    {
        get => _settings.MaxConcurrentDepotDownloads ?? 1;
        set { _settings.MaxConcurrentDepotDownloads = Math.Max(0, value); Save(); }
    }

    /// <summary>Cap on concurrent downloads writing to the same drive root. 0 = unlimited (default).</summary>
    public int MaxConcurrentPerDrive
    {
        get => _settings.MaxConcurrentPerDrive ?? 0;
        set { _settings.MaxConcurrentPerDrive = Math.Max(0, value); Save(); }
    }

    /// <summary>Cap on concurrent downloads from the same source host family
    /// (the job's <c>Source</c>: "lua.tools", "hubcap", "depot"…). 0 = unlimited (default).</summary>
    public int MaxConcurrentPerHost
    {
        get => _settings.MaxConcurrentPerHost ?? 0;
        set { _settings.MaxConcurrentPerHost = Math.Max(0, value); Save(); }
    }

    /// <summary>Native SteamKit2 depot downloads (default ON). Verified live end-to-end against
    /// real CM/CDN (depot 440: session → manifest → depot key → chunks → assembled files).
    /// Stage-1 failures (session, manifest request, keys) return null and the job falls back to
    /// DepotDownloaderMod automatically; stage-2 chunk failures are final errors — chunk
    /// integrity is checksum-verified per block by SteamKit, so a failure means the CDN or
    /// content genuinely failed, which the external tool would hit too. Set false to force the
    /// external tool unconditionally.</summary>
    public bool UseSteamKitDepots
    {
        get => _settings.UseSteamKitDepots ?? true;
        set { _settings.UseSteamKitDepots = value; Save(); }
    }

    /// <summary>LT-UPDATE-001: release channel — "stable" (default) or "beta" (prereleases
    /// included). Any unrecognized value reads back as "stable" so a typo never silently
    /// opts a user into prereleases.</summary>
    public string UpdateChannel
    {
        get => UpdateChannels.Normalize(_settings.UpdateChannel);
        set { _settings.UpdateChannel = UpdateChannels.Normalize(value); Save(); }
    }

    /// <summary>UX-THEME-001: appearance — "system" (default, follows Windows incl. high
    /// contrast) | "light" | "dark". Anything unrecognized normalizes to "system".</summary>
    public string ThemeMode
    {
        get => ThemeModes.Normalize(_settings.ThemeMode);
        set { _settings.ThemeMode = ThemeModes.Normalize(value); Save(); }
    }

    /// <summary>Manage-page results-per-page (default 24). 0 = "All" (single infinite scroll).</summary>
    public int ManagePageSize
    {
        get => _settings.ManagePageSize ?? 24; // default 24
        set { _settings.ManagePageSize = value; Save(); }
    }

    /// <summary>Fixes-page results-per-page (default 24). 0 = "All" (single infinite scroll).</summary>
    public int FixesPageSize
    {
        get => _settings.FixesPageSize ?? 24; // default 24
        set { _settings.FixesPageSize = value; Save(); }
    }

    /// <summary>Builds-page game-list results-per-page (default 10). 0 = "All". Smaller than the other
    /// pages' 24. This list is a narrow sidebar next to the build detail, not a full-width grid.</summary>
    public int BuildsPageSize
    {
        get => _settings.BuildsPageSize ?? 17; // default 17 — fills the rail height on 900px windows
        set { _settings.BuildsPageSize = value; Save(); }
    }

    /// <summary>UI language tag ("en" | "zh-Hans"), or null to follow the Windows display language.</summary>
    public string? Language
    {
        get => _settings.Language;
        set { _settings.Language = string.IsNullOrWhiteSpace(value) ? null : value; Save(); }
    }

    /// <summary>The user's Hubcap API key ("smm_…"), or null if not configured. Stored via DPAPI
    /// (SecureCredentialStore), never in settings.json — legacy plaintext values are migrated on Load.</summary>
    public string? HubcapApiKey
    {
        get => _creds.Get("hubcap") ?? _settings.HubcapApiKey;
        set
        {
            if (string.IsNullOrWhiteSpace(value)) _creds.Delete("hubcap");
            else _creds.Set("hubcap", value);
            _settings.HubcapApiKey = null;
            Save();
        }
    }

    /// <summary>The user's Ryuu auth key (from generator.ryuu.lol — Discord-issued), or null. With it
    /// set, Ryuu manifest downloads go DIRECT to their API under the user's own daily quota instead
    /// of the lua.tools proxy's shared one.</summary>
    public string? RyuuApiKey
    {
        get => _creds.Get("ryuu");
        set
        {
            if (string.IsNullOrWhiteSpace(value)) _creds.Delete("ryuu");
            else _creds.Set("ryuu", value.Trim());
            Save();
        }
    }

    /// <summary>The user's ManifestDeX Pro key (api.manifestdex.com → X-Manifestdex-Key), or null.
    /// With it set, ManifestDeX bypass/online-fix rows appear in the Fixes catalog and download
    /// through their short-lived links under the user's own membership — no lua.tools account.</summary>
    public string? ManifestDexApiKey
    {
        get => _creds.Get("manifestdex");
        set
        {
            if (string.IsNullOrWhiteSpace(value)) _creds.Delete("manifestdex");
            else _creds.Set("manifestdex", value.Trim());
            Save();
        }
    }

    /// <summary>The user's SteamGridDB API key (steamgriddb.com → Bearer), or null. With it set,
    /// cover resolution gains a third fallback for appids whose CDN header doesn't exist.</summary>
    public string? SteamGridDbApiKey
    {
        get => _creds.Get("steamgriddb");
        set
        {
            if (string.IsNullOrWhiteSpace(value)) _creds.Delete("steamgriddb");
            else _creds.Set("steamgriddb", value.Trim());
            Save();
        }
    }

    /// <summary>The user's Steam Web API key (steamcommunity.com/dev/apikey). Optional — with it,
    /// emulator applies fetch real achievement schemas and inventory defs for the game; without
    /// it those enrichments are skipped and the emu still works. Stored under the same
    /// <c>"steam-webapi"</c> slot the Goldberg providers read via <see cref="KeyFor"/>.</summary>
    public string? SteamWebApiKey
    {
        get => _creds.Get("steam-webapi");
        set
        {
            if (string.IsNullOrWhiteSpace(value)) _creds.Delete("steam-webapi");
            else _creds.Set("steam-webapi", value.Trim());
            Save();
        }
    }

    /// <inheritdoc/>
    public string? KeyFor(string keyId) => keyId switch
    {
        "hubcap" => HubcapApiKey,
        "ryuu" => RyuuApiKey,
        _ => _creds.Get(keyId), // any other slot a keyed pack source names
    };

    /// <summary>Write or clear the credential under an arbitrary <paramref name="keyId"/> slot —
    /// for keyed pack sources that have no dedicated Settings field. Whitespace-only clears.</summary>
    public void SetProviderKey(string keyId, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) _creds.Delete(keyId);
        else _creds.Set(keyId, value.Trim());
    }

    /// <summary>Every credential slot with a stored secret — the five known keys plus any
    /// arbitrary provider slot a keyed pack source named. Presence only, never values.</summary>
    public IReadOnlyList<string> ConfiguredKeyNames => _creds.ConfiguredSlots();

    /// <summary>When true, the app is registered to launch on Windows sign-in (default OFF).</summary>
    public bool StartWithWindows
    {
        get => _settings.StartWithWindows ?? false; // default OFF
        set { _settings.StartWithWindows = value; Save(); }
    }

    /// <summary>When true, minimizing hides the window to the system tray (default OFF).</summary>
    public bool MinimizeToTray
    {
        get => _settings.MinimizeToTray ?? false; // default OFF
        set { _settings.MinimizeToTray = value; Save(); }
    }

    /// <summary>When true, FastFetch auto-picks the first available source and downloads immediately (default OFF).</summary>
    public bool FastFetch
    {
        get => _settings.FastFetch ?? false; // default OFF
        set { _settings.FastFetch = value; Save(); }
    }

    /// <summary>
    /// How host names are resolved: "Auto" (default), "Always" or "Never". See <see cref="AppHttp"/>.
    /// </summary>
    /// <remarks>
    /// Defaults to Auto rather than off on purpose. A user whose ISP DNS-blocks lua.tools cannot reach
    /// anything in the app to discover that a setting would fix it, so an opt-in toggle would be found
    /// by everyone except the people who need it. Auto costs unaffected users nothing: the system
    /// resolver is still tried first and DoH only engages once it has actually failed.
    /// </remarks>
    public string DnsMode
    {
        get => _settings.DnsMode is "Always" or "Never" ? _settings.DnsMode : "Auto";
        set { _settings.DnsMode = value; Save(); }
    }

    // ── SET-006: settings export/import ──────────────────────────────
    private const int ExportVersion = 1;

    /// <summary>SET-006: settings snapshot as JSON under a versioned envelope. Secrets are excluded
    /// BY CONSTRUCTION — API keys live in the DPAPI credential store, never in this object; the
    /// legacy HubcapApiKey slot and the per-machine validation stamps are stripped defensively.</summary>
    public string ExportJson()
    {
        var clean = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(
            JsonSerializer.Serialize(_settings)) ?? [];
        clean.Remove(nameof(AppSettings.HubcapApiKey));
        var envelope = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["kind"] = "LuaToolsSettings",
            ["version"] = ExportVersion,
            ["settings"] = clean,
        };
        return JsonSerializer.Serialize(envelope, new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>SET-006: parse an export for preview — returns the settings + the property names it
    /// would apply, without touching live state. Accepts both the versioned envelope and a bare
    /// settings object (forward/backward tolerance). Secrets in the payload are dropped.</summary>
    public static bool TryParseImport(string json, out AppSettings? settings, out IList<string> applied, out string? error)
    {
        settings = null; applied = []; error = null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = "root is not a JSON object";
                return false;
            }
            var payload = root.TryGetProperty("settings", out var s) && s.ValueKind == JsonValueKind.Object
                ? s : root;
            var parsed = JsonSerializer.Deserialize<AppSettings>(payload.GetRawText());
            if (parsed is null)
            {
                error = "settings payload is empty";
                return false;
            }
            // Never import secrets or another machine's validation stamps.
            parsed.HubcapApiKey = null;
            settings = parsed;
#pragma warning disable IDISP004 // JsonElement enumerators are value-type no-op disposables; the parent JsonDocument is disposed
            applied = payload.EnumerateObject()
#pragma warning restore IDISP004
                .Where(p => p.Name is not ("kind" or "version"))
                .Select(p => p.Name).ToList();
            return true;
        }
        catch (JsonException ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>SET-006: apply a parsed import wholesale — secrets keep their current values — and persist.</summary>
    public void ApplyImport(AppSettings s)
    {
        s.HubcapApiKey = null;
        _settings = s;
        Save();
    }

    /// <summary>SET-004: restore every preference to its built-in default (null = "use default").
    /// Setup values — Steam path, unlocker mode, language, API keys, validation stamps — are kept:
    /// they are configuration, not preferences, and wiping them would break the install.</summary>
    public void ResetPreferences()
    {
        _settings.AutoUpdateApps = null;
        _settings.DonateKeys = null;
        _settings.ManagePageSize = null;
        _settings.FixesPageSize = null;
        _settings.BuildsPageSize = null;
        _settings.StartWithWindows = null;
        _settings.MinimizeToTray = null;
        _settings.FastFetch = null;
        _settings.DnsMode = null;
        _settings.LuaVaultMaxBytes = null;
        _settings.UseSteamKitDepots = null;
        Save();
    }

    // ── LuaVault cap (CACHE-002) ─────────────────────────────────────
    public const long VaultLimitMinBytes = 256L * 1024 * 1024;      // 256 MB
    public const long VaultLimitMaxBytes = 20L * 1024 * 1024 * 1024; // 20 GB
    public const long VaultLimitDefaultBytes = 2L * 1024 * 1024 * 1024; // 2 GB

    /// <summary>LuaVault size cap in bytes. Setting outside [256 MB, 20 GB] clamps to the range;
    /// a null/default read returns 2 GB.</summary>
    public long LuaVaultMaxBytes
    {
        get => _settings.LuaVaultMaxBytes is { } v
            ? Math.Clamp(v, VaultLimitMinBytes, VaultLimitMaxBytes)
            : VaultLimitDefaultBytes;
        set { _settings.LuaVaultMaxBytes = Math.Clamp(value, VaultLimitMinBytes, VaultLimitMaxBytes); Save(); }
    }

    private void Load()
    {
        // Prefer the primary file; fall back to the last-good .bak. Crucially, NEVER silently reset a
        // corrupt-but-present file to defaults (a later Save would then overwrite it and lose real data).
        // Move it aside to .corrupt so it's preserved and can't be clobbered.
        if (TryLoad(_filePath)) { MigrateLegacySecrets(); return; }
        PreserveCorrupt(_filePath);
        if (TryLoad(_bakPath)) { MigrateLegacySecrets(); return; }
        _settings = new AppSettings();
    }

    /// <summary>SEC-005: API keys predating the DPAPI store sit in settings.json as plaintext. Move them
    /// into the credential store once and scrub the JSON field; the following Save drops them from disk.</summary>
    private void MigrateLegacySecrets()
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(_settings.HubcapApiKey))
            {
                _creds.Set("hubcap", _settings.HubcapApiKey);
                _settings.HubcapApiKey = null;
                Save();
            }
        }
        catch { /* DPAPI unavailable → leave the value readable via the getter's legacy fallback */ }

        // Slot alias: the Steam Web API key was once storable under "steamwebapi" (no hyphen);
        // the Goldberg providers read "steam-webapi". Move it once so the stored key is usable.
        try
        {
            if (_creds.Get("steam-webapi") is null && _creds.Get("steamwebapi") is { } alias)
            {
                _creds.Set("steam-webapi", alias);
                _creds.Delete("steamwebapi");
            }
        }
        catch { /* undecryptable/DPAPI unavailable → retry on next load */ }
    }

    private bool TryLoad(string path)
    {
        try
        {
            if (!_fs.FileExists(path)) return false;
            if (JsonSerializer.Deserialize<AppSettings>(_fs.ReadAllText(path)) is { } loaded)
            {
                _settings = loaded;
                return true;
            }
        }
        catch { /* missing / truncated / invalid JSON → caller falls through */ }
        return false;
    }

    /// <summary>A present-but-unparseable settings file is moved aside (not deleted) so its contents survive
    /// for manual recovery and a subsequent Save can't overwrite it.</summary>
    private void PreserveCorrupt(string path)
    {
        try
        {
            if (_fs.FileExists(path) && _fs.GetFileLength(path) > 0)
                _fs.MoveFile(path, path + ".corrupt", overwrite: true);
        }
        catch { /* best effort */ }
    }

    private static readonly PropertyInfo[] PersistedProperties =
        typeof(AppSettings).GetProperties(BindingFlags.Public | BindingFlags.Instance);

    /// <summary>
    /// True when no setting has been set. Derived from every public property rather than a hand-kept
    /// list: a field missing from such a list made a user whose ONLY change was that setting lose it on
    /// the next save (FixesPageSize, then DnsMode).
    /// </summary>
    internal static bool IsEmpty(AppSettings settings) =>
        PersistedProperties.All(p => p.GetValue(settings) is null);

    // Every setter saves, and setters run on the UI thread and on background services alike. All of them
    // share one .tmp path, so two unsynchronized saves race on the final File.Move.
    private readonly object _saveGate = new();

    private void Save()
    {
        lock (_saveGate)
        {
            try { SaveCore(); }
            // A failed write must not throw out of a property setter into whatever UI changed it. The
            // in-memory value still applies for this session, and the .bak/.tmp scheme keeps the
            // previous file intact.
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                PluginLog.Log($"Settings save failed: {ex.Message}");
            }
        }
    }

    private void SaveCore()
    {
        // LT-LOCK-002: a viewer instance keeps changes in memory only — writing would race
        // the owning instance's file. Property setters still work for the session.
        if (Platform.ReadOnlySession.Enabled) return;

        // Nothing worth persisting → don't leave a settings file behind.
        if (IsEmpty(_settings))
        {
            foreach (var p in new[] { _filePath, _bakPath, _tmpPath })
                try { if (_fs.FileExists(p)) _fs.DeleteFile(p); } catch { /* best effort */ }
            return;
        }

        _fs.CreateDirectory(Path.GetDirectoryName(_filePath)!);
        string json = JsonSerializer.Serialize(_settings, new JsonSerializerOptions { WriteIndented = true });

        // Atomic write: fill a temp file, then rename it over the target. A crash/kill mid-write can only
        // ever truncate the .tmp. The live settings.json is replaced by an atomic move (same-volume rename)
        // and is therefore never left half-written. (This class of loss is exactly what a forced kill during
        // a plain WriteAllText caused.) A .bak of the last good file is kept as a second recovery source.
        _fs.WriteAllText(_tmpPath, json);
        try { if (_fs.FileExists(_filePath)) _fs.CopyFile(_filePath, _bakPath, overwrite: true); } catch { /* best effort */ }
        _fs.MoveFile(_tmpPath, _filePath, overwrite: true);
    }
}
