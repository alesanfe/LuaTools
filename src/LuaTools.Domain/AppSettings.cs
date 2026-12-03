using System.IO;
using System.Text.Json;

namespace LuaTools.Domain;


public class AppSettings
{
    public string? SteamPathOverride { get; set; }

    // ── Unlocker mode (Mode page). User's chosen backend ────────────
    // "Ost" | "Bst" | "Custom". Older builds wrote "SteamTools" | "OpenSteamTools" |
    // "OpenSteamToolsNightly" | "CloudRedirect"; see ModeMigration, which rewrites those on startup.
    public string? SelectedMode { get; set; }

    // ── Install behavior ─────────────────────────────────────────────
    // When true (default), installs comment out setManifestid() lines and skip copying .manifest
    // files, so games aren't pinned to a version and Steam keeps them updated. Nullable so we can
    // tell "never set" (→ default ON) from an explicit user choice.
    public bool? AutoUpdateApps { get; set; }

    // When true (default), donate spare Steam decryption keys to the community pool. Nullable so
    // "never set" (→ default ON) is distinguishable from an explicit user choice.
    public bool? DonateKeys { get; set; }

    // When true (default), depot-key resolution may read keys from the user's own Steam config.vdf
    // (LT-KEYS-002 consent). Independent from DonateKeys: donating uploads keys; this only reads a
    // local file the user's client already wrote. OFF → that source reports Disabled, not error.
    public bool? LocalDepotKeys { get; set; }

    // Manage-page results-per-page. 0 = "All" (single infinite scroll). Nullable so "never set"
    // (→ default 24) is distinguishable from an explicit choice.
    public int? ManagePageSize { get; set; }

    // Fixes-page results-per-page. 0 = "All" (single infinite scroll). Nullable so "never set"
    // (→ default 24) is distinguishable from an explicit choice.
    public int? FixesPageSize { get; set; }

    // Builds-page game-list results-per-page. 0 = "All". Kept separate from ManagePageSize. The Builds
    // list is a narrow sidebar, so a size that suits the Manage grid rarely suits both.
    public int? BuildsPageSize { get; set; }

    // UI language as a BCP-47 tag ("en", "zh-Hans"). Null = follow the Windows display language.
    public string? Language { get; set; }

    /// <summary>UX-THEME-001: "system" (default) | "light" | "dark". See <see cref="ThemeModes"/>.</summary>
    public string? ThemeMode { get; set; }

    // ── LT-UNLOCK-013 feature flags ──────────────────────────────────
    // Independent per capability, ALL default-off. A flag only gates inspection/
    // recognition surfaces — no flag can lift an LT-UNLOCK-016 application block,
    // and no user setting bypasses a compile/distribution-level block. The
    // effective state surfaces in diagnostics without revealing secrets.
    public bool? LinuxSlssteamIntegration { get; set; }
    public bool? UnlockTicketInspection { get; set; }
    public bool? UnlockTicketExtraction { get; set; }
    public bool? UnlockDenuvoCompatibility { get; set; }
    public bool? UnlockSteamStubCompatibility { get; set; }
    public bool? UnlockFamilySharing { get; set; }
    public bool? UnlockOnlineFix { get; set; }
    public bool? LuaSetAppTicket { get; set; }
    public bool? LuaSetLegacyCdKey { get; set; }
    public bool? LuaRestrictedRoundTrip { get; set; }

    // The user's own Hubcap (hubcapmanifest.com) API key ("smm_…"). Null = not configured; key-gated
    // sources stay locked until set. Stored locally. The app calls Hubcap directly with it.
    public string? HubcapApiKey { get; set; }

    // When true, register the app to launch on Windows sign-in (HKCU …\Run). Nullable so "never set"
    // (→ default OFF) is distinguishable from an explicit choice.
    public bool? StartWithWindows { get; set; }

    // When true, minimizing hides the window to the system tray instead of the taskbar. Nullable so
    // "never set" (→ default OFF) is distinguishable from an explicit choice.
    public bool? MinimizeToTray { get; set; }

    // When true, FastFetch auto-picks the first available source and downloads immediately.
    // Nullable so "never set" (→ default OFF) is distinguishable from an explicit choice.
    public bool? FastFetch { get; set; }

    // How host names are resolved: "Auto" (default), "Always" or "Never". Stored in English because
    // it is matched in code; the Settings page localizes the display only. Null = never set → "Auto".
    // See AppHttp for what each mode does.
    public string? DnsMode { get; set; }

    // LuaVault size cap in bytes (CACHE-002). Null = never set → 2 GB default.
    public long? LuaVaultMaxBytes { get; set; }

    // LT-QUEUE-001: download parallelism caps. Null = never set → defaults below. 0 = unlimited.
    // Depot defaults to 1 because DepotDownloaderService serializes runs internally anyway —
    // the cap keeps the second row honest ("Queued") instead of lying "Downloading".
    public int? MaxConcurrentDownloads { get; set; }
    public int? MaxConcurrentDepotDownloads { get; set; }
    public int? MaxConcurrentPerDrive { get; set; }

    /// <summary>LT-QUEUE-001: cap on concurrent downloads from the same source host family. Null = unlimited.</summary>
    public int? MaxConcurrentPerHost { get; set; }

    // LT-UPDATE-001: release channel. Null/"stable" = tagged releases only; "beta" = prereleases too.
    public string? UpdateChannel { get; set; }

    // Native SteamKit2 depot downloads (CM+CDN in-process, no external tool). Null = never set → ON;
    // false forces the external DepotDownloaderMod path even when the native engine could serve it.
    public bool? UseSteamKitDepots { get; set; }

}
