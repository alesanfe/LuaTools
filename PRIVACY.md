# Privacy — what LuaTools stores, sends, and never does

This document is the data-flow contract for LuaTools (LT-DOC-004). It describes the
*current* behavior of the code — not aspirations. If a change adds a new data flow,
this file must be updated in the same commit.

## What stays on your machine

| Data | Where | Notes |
|---|---|---|
| Settings | `%AppData%\LuaToolsGui\settings.json` | Plain JSON. **Never contains secrets** — sensitive fields are stripped on write and rejected on read (defense in depth). |
| Credentials & API keys | `%AppData%\LuaToolsGui\` secure store | DPAPI-protected, per Windows user: `hubcap`, `manifestdex`, `ryuu`, `steam-webapi`, `steamgriddb`. Never written to settings.json, logs, or child-process command lines. |
| Download queue | `%AppData%\LuaToolsGui\queue.json` | Job specs + depot checkpoints; resumes after restart. |
| Tool provenance | `%AppData%\LuaToolsGui\<tool>.provenance.json` | SHA-256 of downloaded tools, used to refuse tampered binaries. |
| Logs | `%LocalAppData%\LuaTools\logs` | Sanitized by `LogRedactor` — key/token/secret/password/cookie/auth-shaped values are masked before hitting disk. |
| Metrics | in-process only | `MetricsService` counters/timings exist only in memory; they leave the machine only inside a diagnostics export **you** trigger. |

## What leaves the machine, and when

| Destination | Data | When |
|---|---|---|
| `api.lua.tools` / `db.lua.tools` | App manifests queries, `check_apis?appid=`, OAuth sign-in | Feature use (manifest fetch, account login). |
| `hubcapmanifest.com` | Manifest requests, with **your** Hubcap API key | Only if you configure the key. |
| Manifest backend (`167.235.229.108`) | `check_apis` lookups; **depot decryption keys** (`donatekeys/send`) | Lookups: feature use. **Donations: only when the "Donate Keys" setting is ON** (opt-in) — it reads `config.vdf` and uploads depot→key pairs not yet donated. Disable in Settings to stop all donations; the local key *reading* toggle (`LocalDepotKeys`) is separate. |
| GitHub releases | Update checks + DepotDownloader download | App update checks; first depot download (tool install). |
| Steam (`steampowered.com`, `steamcdn`) | App list, store search, steamcmd.zip, depot downloads | Feature use. Depot downloads authenticate with **your** Steam login via SteamCMD/SteamKit — password goes to steamcmd's stdin, never to LuaTools argv or logs. Steam enforces ownership; downloads for unowned content are refused by Steam itself. |
| `localhost:53789` | OAuth callback | Loopback only — the sign-in browser redirects here; nothing leaves the machine. |

## What the app never does

- **No remote telemetry or analytics.** No usage beacons, crash reporters, or fingerprinting. The only "metrics" are in-process counters included in a diagnostics export you explicitly create.
- **No credential harvesting.** LuaTools never reads Steam session files, browser cookies, or other apps' data. The only credentials it stores are ones you type into it, DPAPI-protected.
- **No key exfiltration by default.** Depot keys are read locally for depot downloads (consent: `LocalDepotKeys`, default ON — reading your own `config.vdf` for your own downloads). They are *uploaded* only via the separate "Donate Keys" opt-in.
- **No secrets in logs/diagnostics.** `LogRedactor` masks key-like values before they reach a log line; the diagnostics export lists its contents *and* exclusions in `inventory.txt` and filters sensitive config properties.
- **No ownership bypass.** Nothing in this project unlocks DLC, spoofs ownership, or uses keys/credentials for content you don't own.

## Diagnostics export

`diagnostics export` (or the UI) writes a zip containing `report.json`,
sanitized `logtail.log`, and `inventory.txt` — which enumerates exactly what's
included and what's excluded and why. Review it before sharing the file.

## Read-only second instance

A second instance launched with `--read-only` (or `LUATOOLS_READONLY=1`) opens as
a viewer: every write path (settings, queue, vault index, manifest
watch, store repair) is a no-op. It cannot mutate your data.
