# Manifest sources as JSON

Extra manifest sources can be declared in `.json` files under
`%AppData%\LuaToolsGui\sources\`. A source declared this way appears as a row on the **Add** page and
installs through the same pipeline as any other.

Settings → *Manifest sources* lists the files found, what each contributed, and why anything was
refused. Files are re-read whenever that page is opened, so there is nothing to restart.

## Why

The sources the app can fetch from are otherwise fixed at build time. Following a repo that moved, or
adding a community one, means cutting a release. This makes it a line of JSON.

## The local folder (always on)

`%AppData%\LuaToolsGui\sources\local\{appid}\` is a permanent provider that needs no pack file —
drop files in and they're found on the next resolution:

| File | Serves |
|---|---|
| `{appid}.zip` | The full bundle (lua + key.vdf + manifests) — preferred. |
| `{appid}.lua` | A bare lua when no zip exists. |
| `{depotid}_{manifestid}.manifest` | A depot manifest, fed into the depot download chain. |

A game with a zip or lua shows a **"Local folder"** row on the Add page, ranked ahead of every
network source — files on disk beat any fetch. Depot manifests are tried right after Steam's own
depotcache. Files are verified like any remote payload: a `.manifest` must parse as a real Steam
manifest before it is installed, and a DLC lua must actually declare its appid.

This is deliberately *not* expressible as a pack: a downloaded JSON file must never gain filesystem
reach. The folder is code-level, user-managed, and can't be shadowed — `local-files` is a reserved
source name.

## Built-in pack

One pack ships inside the app — **SteamTools Hub mirrors** — and loads through the exact same vetting
path as user files (it is data, not code). It declares the three ManifestHub-family GitHub repos that
share one layout: a branch per AppID holding `{appid}.lua` (depot keys + manifestids embedded) and
`{depotid}_{manifestid}.manifest` binaries:

| Repo | Sources |
|---|---|
| `steamtoolsapp/ManifestHub` | `steamtoolsapp-lua`, `steamtoolsapp-depot` |
| `steamtools-games/ManifestHub3` | `manifesthub3-lua`, `manifesthub3-depot` |
| `SSMG64/ManifestHub2` | `manifesthub2-lua`, `manifesthub2-depot` |
| archive.org `manifest-hub-repo` | `manifesthub-archive-lua` (lua only — the archive's `branches.zip` carries `.lua`/`key.vdf`/`.json` but not the `.manifest` binaries) |

Each GitHub url goes to `raw.githubusercontent.com` (branch = appid) with a `cdn.jsdelivr.net` mirror.
No account, no quota. The lua sources appear on the Add page; the depot sources back depot downloads.
A user file can extend this — it just can't reuse the built-in names.

### archive.org items as sources

Archive.org needs no special handling — an item that stores a ManifestHub-style tree is just an
`https` url with the usual tokens. Two url shapes serve the same bytes:

```json
{ "name": "ia-lua", "kind": "luaFile",
  "url": "https://archive.org/download/<item>/<inner>.zip/branches/{appid}/{appid}.lua" }
```

- `…/download/{item}/{archive}.zip/{inner-path}` — inner-path syntax reaches files inside a stored
  zip (this is what the built-in `manifest-hub-repo` source uses: `branches.zip/branches/{appid}/…`).
- `…/view_archive.php?archive={item}&file={inner-path}` — the alternate shape; `%2F`-encode the path.

Notes: a miss answers `503`, not `404` — the probe falls back to a ranged GET and still resolves
correctly, just one request slower. There is no jsDelivr-style mirror for archive.org; the item
itself is the alternate failure domain, so it sits last in the built-in order.

## Data only

A file can say **where** manifests are fetched from. It cannot supply code, a binary, or a fetch routine
of its own: it names one of the shapes the app already knows how to consume, and the app does the
fetching. Installing one of these files cannot execute anything.

## Format

`%AppData%\LuaToolsGui\sources\example.json`:

```json
{
  "schema": 1,
  "name": "Example sources",
  "author": "you",
  "sources": [
    {
      "name": "example-zip",
      "displayName": "Example",
      "kind": "manifestZip",
      "url": "https://raw.githubusercontent.com/someone/some-repo/main/{appid}.zip",
      "mirrors": ["https://cdn.jsdelivr.net/gh/someone/some-repo@main/{appid}.zip"],
      "badge": "Free"
    }
  ]
}
```

| Field | |
|---|---|
| `kind` | `manifestZip` — one `<appid>.zip` holding the lua and its `.manifest` files.<br>`luaFile` — one `<appid>.lua`, entitlements and depot keys only.<br>`depotManifest` — one `<depotid>_<manifestid>.manifest` per depot (see below). |
| `url` | Must be `https` and contain `{appid}` (`depotManifest`: `{depotid}` and `{manifestid}`). |
| `mirrors` | Tried in order when the primary is unreachable. Optional. |
| `displayName` | Row label. Defaults to `name`. |
| `badge` | Short label on the row. Cosmetic. Optional. |

A source is refused, with the reason shown in Settings, if it uses a name the app already uses, is not
`https`, misses its required url tokens, or names a `kind` that does not exist. One bad entry never
takes the file's good ones down with it.

### `depotManifest` sources

These do **not** appear on the Add page — they back depot downloads. When a depot needs its
`.manifest` file and Steam's depotcache doesn't have it, the app tries every `depotManifest` source
(between the local cache and the authenticated API) with no account and no rate budget. The url may
also contain `{appid}` when the host addresses files per game:

```json
{
  "name": "manifesthub3-depot",
  "kind": "depotManifest",
  "url": "https://raw.githubusercontent.com/manilua-hub/ManifestHub3/{appid}/{depotid}_{manifestid}.manifest"
}
```

GitHub urls go through the app's existing mirror fallback, the availability check included. A host that
refuses `HEAD` is probed with a one-byte ranged `GET` instead.

### Keyed sources (`auth`)

A host that serves through a per-user key (Ryuu's `X-Auth-Key`, DepotBox-style tokens) can be declared
with an `auth` block. The pack names **where the key goes** and **which secret slot supplies it** —
the key itself lives in the user's credential store (Settings), never in the pack file, so sharing a
pack can never leak a credential:

```json
{
  "name": "ryuu-pack",
  "kind": "manifestZip",
  "url": "https://generator.ryuu.lol/api/download/{appid}?file_type=manifest",
  "auth": { "header": "X-Auth-Key", "key": "ryuu" }
}
```

| `auth` field | |
|---|---|
| `header` | Send the key as this request header. |
| `query` | Send the key as this query parameter (`"auth_key"` → `?auth_key=<key>`). |
| `key` | Named secret slot the key is read from (e.g. `"ryuu"`). |

Exactly one of `header`/`query` is required, plus `key`. The slot is filled in Settings (built-in
slots like `ryuu` have their own section; any other slot name is stored on demand). Until the user
configures a key, the source's row shows as locked — "needs a key", never a failed download. The key
rides on the source's urls and mirrors alike (a mirror of a keyed source is the same service, opted
into by the pack author), and headers are only attached to requests to hosts the pack itself names —
a credential can never leak onto a third-party redirect target.