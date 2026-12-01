# Portability — BetterSteamTools and LuaTools (PORT-002)

## BetterSteamTools (the DLL, external to this repo)

| Dependency | Detail |
|---|---|
| `steamclient64.dll` | The loader (`winmm.dll` proxy) is loaded BY steam.exe — it must live in the Steam root next to the real `winmm.dll`. It depends on the installed Steam client's exports. |
| Architecture | **x64 only.** Steam has been x64-only for years; the DLL ships a single x64 build. |
| Pattern scanning | Locates code inside `steamclient64.dll` by byte signatures, not exported symbols. Any client update that reorders/recompiles the target functions can break it. |
| VTable hooks | Patches the steamclient interface vtables at runtime; the ABI (interface layout, calling convention) is expected, not negotiated. |
| Compatible clients | Works against the current stable Steam client. Beta clients churn the steamclient binary frequently — signatures may silently miss (no match = feature off, not a crash). |
| Unknown version behavior | Fail-closed by design of the upstream: a signature that doesn't match simply doesn't hook — the unlocker becomes inert rather than crashing Steam. (Verified indirectly: breakage reports are "does nothing", not "crashes".) |
| Why Linux is not a port | Steam on Linux uses `steamclient.so`, ELF, no `winmm.dll` DLL-search-order mechanism, different calling conventions and a different binary layout — it needs a separate injector (LD_PRELOAD + new signatures), i.e. a rewrite, not a port. |

## LuaTools (this repo, the GUI)

Windows-only today, by design:

- **WPF** — the entire UI is Windows Presentation Foundation.
- **Registry** — Steam install detection reads `HKCU\Software\Valve\Steam` (PORT-001).
- **DPAPI** — local secret storage (`SecureCredentialStore`) is per-Windows-user.
- **Authenticode** — executable inspection uses `WinVerifyTrust`.
- **Shell/OS** — tray icon, single-instance mutex, `explorer` "show in folder",
  process execution of steamcmd/DepotDownloader (Windows builds).
- **Paths** — `%AppData%\LuaToolsGui`, NTFS junction assumptions, case-insensitive
  path comparisons.

Portable layers already separated for testability: HTTP (`AppHttp`), downloads
(`DownloadQueue`), extraction (`SafeExtractor`), verification (`PayloadVerifier`,
`AssetHash`), parsing (`BinaryVdf`, `TextVdf`),
settings/queue persistence (`IAtomicFileWriter`). A future non-WPF host (CLI —
CLI-001/002) can reuse all of it, but the *runtime* stays Windows while
BetterSteamTools is the payload.

The split is now physical, not just logical: `LuaTools.Domain` holds the
dependency-free types (no other solution assembly, no HttpClient/Process/WPF),
`LuaTools.Application` holds the ports (`Abstractions/` — provider, catalog,
dialog, registry, paths, tray, UI-marshalling, process, secrets, clock,
filesystem, atomic-writer, credential-store interfaces), and
`LuaTools.Infrastructure` holds the implementations (`FileSystem/`,
`Processes/`, `Platform/`, `Network/`, `Downloads/`, `Security/`, `Time/`,
`Logging/`, `Telemetry/`, `Caching/`, `Configuration/` — everything that
touches disk, sockets, child processes, registry or DPAPI). The GUI references
all three; `ArchitectureTests` gates the arrow direction at assembly level
across all four assemblies (Infra can never reach WPF, GUI namespaces or
`Resources.Strings`).

### Verified on real Linux (LT-LINUX-002)

Built with the .NET SDK inside WSL Ubuntu (SDK 9.0.320):

| Assembly | Target | Linux build |
|---|---|---|
| `LuaTools.Domain` | `net8.0` | ✅ compiles clean |
| `LuaTools.Application` | `net8.0` | ✅ compiles clean |
| `LuaTools.Infrastructure` | `net8.0` + `net8.0-windows` | ✅ compiles clean on `net8.0` — the neutral target declares the whole assembly `[SupportedOSPlatform("windows")]` (`PlatformBoundary.cs`), so CA1416 gates every Registry/DPAPI/Velopack call site instead of letting Windows APIs drift in unmarked |
| `LuaTools.Cli`, `LuaTools.Presentation.Wpf`, `LuaTools.Tests` | `net8.0-windows` | Windows-only (console attach, WPF, UIA) |

The neutral-target gate means the port boundary is now **enforced by the
compiler**: a new un-annotated platform API fails `dotnet build -f net8.0`
instead of being discovered later. The remaining platform surface a Linux
host would have to reimplement — all behind ports already:

- `IRegistry`/`WindowsRegistryService`, `WindowsProtocolRegistrationService` —
  Steam detection (Linux: `~/.steam/steam` + vdf files).
- `ProtectedData`/DPAPI (`SecureCredentialStore`, `AuthService`) —
  Linux: libsecret/gnome-keyring or a `0600` file store.
- Velopack updater (`UpdateService`) — Windows installer only.
- `SteamAutoCrackService` + BetterSteamTools payload itself — Windows PE
  injection, no Linux equivalent (see the DLL section above).
- `steamcmd`/DepotDownloader child exes — would need Linux builds.

A Linux *product* still needs a non-WPF host (the CLI is the natural one) —
that remains a design decision, not a technical blocker.

## Compatibility matrix (PORT-003)

The machine-readable matrix ships as `compatibility.json` next to the exe and is
versioned with each release (`schemaVersion` bumps if its shape changes — a newer
schema is safely ignored by older apps). `CompatibilityService.Preflight()` runs
at startup: **blocking** findings show a dialog before operating, **warnings**
surface as a toast while the app keeps running in degraded mode.

| Check | Severity | Fix shown |
|---|---|---|
| Windows build < `minWindowsBuild` (17763 = Win10 1809) | Blocking | install a supported Windows 10+ |
| Architecture ≠ `requiredArch` (x64) | Blocking | 64-bit Windows required |
| .NET runtime major ≠ `dotNetMajor` (8) | Blocking | install the .NET 8 Desktop Runtime |
| Steam not detected | Warning | core download/install flows need Steam; vault/settings still work |
| Free disk < `minFreeDiskBytes` (512 MB) | Warning | free space for downloads/staged extracts |
| BetterSteamTools < `bstMinVersion` (when pinned) | Blocking | update the app |

Findings are also exported in the diagnostics ZIP (`compat` section) so support
can see the exact mismatch. The matrix itself is a release artifact — bump
`minWindowsBuild`/`bstMinVersion` alongside the change that raises the floor.
