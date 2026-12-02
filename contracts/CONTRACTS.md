# Contracts — shared artifacts between the GUI, the DLL and external tools (ARCH-005)

Everything here describes bytes on disk that **someone else also reads or writes**.
Versioning rules apply to all of them:

- Every JSON artifact carries (or tolerates) a `schemaVersion` integer. Files written
  before versioning are **v0/v1-compatible** — readers must treat a missing field as
  the earliest schema, not an error.
- **Higher schemaVersion than the reader knows → do not write.** Load as empty,
  degrade, but never clobber: losing unknown fields is worse than running with
  stale metadata. Implemented in `LuaVault.LoadIndex`/`SaveIndex` (per-appId
  rejection set).
- Unknown *fields* inside a known schemaVersion are ignored (STJ default) —
  forward-compatible additions never need a version bump.
- Canonical examples live in `examples/`; JSON Schemas in `schemas/` (draft 2020-12,
  informative — the app's own writers are the conformance test).

## 1. stplug-in lua files — `config/stplug-in/<appid>.lua`

**Producer:** LuaTools (`LuaInstaller`), other manifest tools, hand edits.
**Consumer:** BetterSteamTools/OpenSteamTools DLL inside Steam.

Lua DSL, one statement per line. The DLL also tolerates `--` line comments.

| Statement | Required args | Optional args | Meaning |
|---|---|---|---|
| `addappid(appid)` | `appid` int | — | Unlock the app itself |
| `addappid(depotid, 1, "key")` | depot id, flag `1` | — | Depot with decryption key |
| `setManifestid(depotid, "gid", size)` | depot id, manifest gid | `size` int | Pin depot to a manifest version |

Rules the writers follow: `setManifestid` is **commented out** by
`LuaInstaller.CommentOutManifestPins` when "Auto Update Apps" is on (pins freeze
the game version), and **kept** for Denuvo fixes (`forceLocked`). Commented lines
start with `--`; `LuaFileParser` must read both forms (pinned = active when
uncommented, disabled variant when commented).

## 2. `opensteamtool.toml` — `<Steam>/opensteamtool.toml`

**Producer:** LuaTools (`UnlockerService.EnsureLuaPathRegistered`), user.
**Consumer:** OpenSteamTools.

```toml
schema_version = 1

[lua]
paths = ["config/stplug-in"]
```

`schema_version` is a top-level integer (REL-005): writers emit `1`; readers must
ignore unknown top-level keys and treat a *higher* value as "written by a newer
tool" — preserve the file, don't rewrite it. `[lua].paths` is the only required
table; `[cloud].enabled` is optional. LuaTools only ever adds our path — it
never removes paths another tool owns.

## 3. LuaVault `index.json` — `%AppData%/LuaToolsGui/luavault/<appid>/index.json`

**Producer/consumer:** LuaTools only. PascalCase fields (System.Text.Json default).

| Field | Req | Meaning |
|---|---|---|
| `SchemaVersion` | writes | = `VaultIndex.CurrentSchemaVersion` (1) |
| `AppId` | yes | the game this index covers |
| `Variants` | yes | array of stored lua builds (see schema) |
| `EditBaseHash` | no | hash of the variant the live edit diverged from |
| `Revision` | yes | REL-005 generation marker, bumped every save |
| `Signature` | no | RES-004/UX-001 base64 Ed25519 over the index with this field cleared; key seed in `luavault/signing.key` at the vault root, **DPAPI-protected (CurrentUser)** on Windows — not portable to another user/machine. Absent in pre-signing files (accepted); present-but-invalid ⇒ index ignored |

The `<sha256>.lua` payloads next to it are the source of truth; the index is
metadata — a newer schema is *preserved* (never overwritten), never read.

## 4. `tool.provenance.json` — next to each external tool binary

**Producer:** LuaTools (`ToolProvenanceStore.Write`).
**Consumer:** support/diagnostics, future LuaTools builds.

Fields: `Tool`, `SourceUrl`, `Version?`, `ArchiveSha256?`, `SignatureStatus`,
`InstalledAt`, `SchemaVersion` (1). One file per tool: `<tool>.provenance.json`.

> The mod-manager artifacts that used to live here (`installed-mods.json`,
> `game-profiles/*.json` + their schemas/examples) were removed together with
> the feature — see CONTEXT.md §5.
