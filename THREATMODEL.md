# Threat model — LuaTools (SEC-004)

Method: STRIDE per asset, severity × likelihood, mapped mitigations, residual
risk. Review required for any change touching authentication, updates, or
process execution (see "Review gate" at the end).

## Trust boundaries

```
                    ┌─────────── untrusted network ───────────┐
 manifests/index│mirror feeds (lua.tools, R2, GitHub,     │
 downloads ──►  │hubcap, Steam APIs, tool/update feeds)   │
                    └───────────────┬─────────────────────────┘
                                    │ HTTPS + redirect guard
                                    ▼            TB1
┌──────────────── LuaToolsGui.exe (user desktop) ────────────────┐
│  DownloadQueue ─► PayloadVerifier ─► SafeExtractor ─► Installer │
│        │              │                    │            │      │
│        ▼              ▼                    ▼            ▼      │
│  history/queue   hash check          disk staging   backup/    │
│  persistence     (fail-closed)       (temp dir)     rollback   │
│                                        │                     │
│  settings.json   SecureCredentialStore │  logs/diagnostics   │
│  (non-secret)    (DPAPI, CurrentUser)  │  (redacted)         │
└────────────────────────────────────────┼─────────────────────┘
                                         │ TB2: process exec
                                         ▼
              steamcmd.exe / DepotDownloaderMod.exe / Steam
                                         │ TB3: file ownership
                                         ▼
                 Steam folders, game dirs, LuaVault
                  + BetterSteamTools DLL (external, unsigned feed)
```

TB1 network→app: anything fetched is attacker-influenced until verified.
TB2 app→process: argument and cwd construction for external tools.
TB3 app→steam/game files: writes into directories the user and other
tools (Steam, game mods) also own.

## Asset register

| Asset | Primary threats (STRIDE) | Severity | Likelihood | Mitigations in code | Residual |
|---|---|---|---|---|---|
| Lua configs / installed files | Tampering via malicious manifest or archive | High | Medium | `PayloadVerifier` SHA-256 fail-closed when hash present; `SafeExtractor` (Zip Slip, symlink, ratio/count caps) | **Medium** — hashless manifests install unverified (SEC-002 pending) |
| Manifest index/packages | Tampering + downgrade over HTTP mirror | High | Medium | `RequireHttps`, `SecureRedirectHandler` rejects HTTPS→HTTP; circuit breaker isolates a poisoned origin | **Medium-High** — index unsigned; HTTP backend `167.235.229.108` still reachable where configured (SEC-001/002 blocked server-side) |
| Credentials (Hubcap, Steam Web API, SteamGridDB keys) | Information disclosure via disk/logs/args | High | Medium | DPAPI `SecureCredentialStore`; keys only in HTTP headers/query params to their own APIs; `LogRedactor` + `DiagnosticsSanitizer`; migration test asserts no plaintext in settings.json | **Low** |
| Signed links / download URLs | Spoofed host serving payloads | High | Low-Med | `RequireHttps` on download URLs; provenance recorded per item (`Source`/`Verification`) | Low-Med |
| App updates / unlocker DLL | Supply-chain: compromised release feed | Critical | Low-Med | Release assets resolved via `GithubProxy` with candidate fallback; SBOM + vulnerable-package gate in CI; gitleaks | **Medium** — DLL hash pinning/Authenticode check = SUP-001/003 pending |
| GUI↔DLL channel | Tampering via file placement the DLL loads | Medium | Medium | Install path ownership tracked; drift check flags changed files | Medium — no authenticated IPC (REL-005) |
| Local caches | Poisoned cache entries reused | Medium | Low | Negative cache bounded + TTL; vault corruption quarantine; `ICacheAdmin` clears | Low |
| External tools (steamcmd, DepotDownloader) | Elevation of privilege via args/cwd; malicious substitute | High | Low-Med | `ProcessRunner` argv array (no shell); tool dir inside app dir, not temp; **SUP-003:** `ToolProvenance.ExeSha256` pinned at install + `VerifyManagedExe` before every run (Mismatch → refuse); `SteamCmdLocator.Verify` — managed copy hash-pinned, foreign copy must be Authenticode-signed by Valve (blocks in provider + login) | Low-Med — process-tree/child reaping hardening pending |
| Archives (packs/downloads) | Zip Slip / bomb → DoS or overwrite | High | Medium | `SafeExtractor` canonical-path checks, entry count + ratio caps, reserved names | Low |
| Queue/history persistence | DoS via corrupt json blocking startup | Low | Low | Atomic writes + corrupt-file quarantine + .bak fallback | Low |
| Diagnostics export | Leak of user paths/keys | Medium | Medium | `DiagnosticsSanitizer` scrubs profile paths, usernames, key fragments; `DescribeContents`/`DescribeExclusions` preview + exclusion list travels inside the bundle (`inventory.txt`) | Low |
| User confirmation gates | Repudiation: "I never approved that overwrite/destructive action" | Medium | Medium | Explicit UI confirmation on destructive flows (uninstall, clear history, file-overwrite on dropped installs); dormant `AwaitingConfirmation` job gate for future opt-ins | Low |
| Steam app manifests (ACF) | TOCTOU vs Steam rewriting mid-edit; corrupt manifest → wrong depot bookkeeping | Medium | Medium | `AppManifestStore`: exclusive `ResourceLock` per path → parse+validate → dry-run diff → pre-write sha256 compare (`AcfConcurrencyException` on external mutation) → versioned backup → atomic replace → post-write re-validate → auto-rollback. `ManifestReconciler` diffs baseline for external Steam changes; corrupt manifest keeps baseline (never a false Removed) | Low |
| Store plugin (frontend + loader DLL) | Supply-chain: tampered release assets placed inside Steam's context | High | Low-Med | Assets fetched via `GithubProxy` and verified by published sha256 before placement; loader DLL digest re-checked on every status poll (`dllMatches`); legacy slots swept; CDP junction self-heals | Medium — "sandboxing" the plugin itself isn't possible (it runs inside Steam/webhelper); the boundary is supply-chain verification, not isolation |
| SteamCMD credentials | Password capture via argv/logs; Guard phishing | High | Low | Password only on stdin (`RunInteractiveAsync`), never argv; output sanitized before surfacing; DPAPI opt-in storage (`steam-user`/`steam-password`); anonymous-first, authenticated retry only on Steam's own ownership refusal | Low |
| Second GUI instance | Concurrent writers corrupting shared stores | Medium | Medium | Named mutex → later instance is read-only (`ReadOnlySession`): settings/queue/registry/vault-index/reconcile/repair writes all no-op | Low |

## STRIDE coverage check

- **Spoofing**: TB1 origin auth (HTTPS + redirect guard); user auth = DPAPI keys. ✔
- **Tampering**: payload hashing, drift records, corrupt-file quarantine. ✔
- **Repudiation**: provenance fields, correlation IDs in logs, history. ✔
- **Information disclosure**: redaction pipeline, secrets policy (SECURITY.md). ✔
- **Denial of service**: extraction caps, circuit breaker, degraded-mode flag. ✔
- **Elevation of privilege**: no shell invocation, no unsigned auto-run of
  extracted executables (ExplicitConfirm gate), no temp-dir exec. ✔

## Review gate (SDL)

A PR touching any of the following must update this document or justify why
not — enforce via code review, listed in CONTRIBUTING/SECURITY.md:

- Authentication / credential storage (`SecureCredentialStore`, providers'
  key handling).
- Update or download verification (`PayloadVerifier`, release feeds).
- Process execution (`ProcessRunner`, external tool invocation).
- Archive handling (`SafeExtractor`) and anything writing under Steam dirs.
