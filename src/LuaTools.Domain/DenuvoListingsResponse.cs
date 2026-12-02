using System.Text.Json.Serialization;

namespace LuaTools.Domain;

// ── /api/denuvo/listings (public). The game grid ───────────────────

public class DenuvoListingsResponse
{
    [JsonPropertyName("games")] public List<DenuvoGameListing> Games { get; set; } = [];
    [JsonPropertyName("tags")] public List<DenuvoTag> Tags { get; set; } = [];
}

// ── /api/denuvo/fixes?appid= (public). Per-game fix detail ──────────

// ── /api/denuvo/download?fix=&slot= (auth). Returns a signed URL ────

// ── Fix revert record (written to .luatools-fix/ inside the game folder) ──
//
// Deliberately NOT called a manifest: in this app that word means a Steam depot manifest (depotcache,
// ResolveManifestPath, the Fixes page's own Manifest button), and having a second meaning made people
// read "no record of this fix" as "your depot manifests are gone". The JsonPropertyName values below
// are the on-disk contract and must not change with the type names.

// ── Applied-fix index (%AppData%\LuaToolsGui\applied-fixes.json) ──
//
// A HINT, never the truth. The per-game .luatools-fix/<key>.json inside the install folder is
// authoritative; this is one flat list so "what fixes are applied?" doesn't have to walk every game
// folder on every library drive (measured at ~10s cold across three drives, versus reading one small
// file). Safe to delete: a missing or stale index rebuilds from a scan, and every entry is confirmed
// against its real record before being shown. It must never be the only place a fix is recorded, or
// deleting it would strand backups with nothing pointing at them.

