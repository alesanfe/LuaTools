using System.Text.Json.Serialization;

namespace LuaTools.Domain;


/// <summary>One published build, as described by a mode's <c>latest.toml</c> update manifest.</summary>
/// <param name="Version">Release tag, e.g. "v1.0.0". Also builds the zip download URL.</param>
/// <param name="File">Bare filename the hash belongs to, e.g. "OpenSteamTool.dll".</param>
/// <param name="Sha256">Lowercase hex digest of that file.</param>
/// <param name="MinLuaToolsVersion">INT-002: minimum LuaTools version this build requires, or
/// null when the build works with every supported client. Covered by the manifest signature
/// when present — it cannot be stripped or injected without invalidating the signature.</param>
/// <param name="MinBstVersion">INT-002: same gate for BST's self-updater; ignored by LuaTools.</param>
public sealed record UpdateManifest(
    string Version, string File, string Sha256,
    string? MinLuaToolsVersion = null, string? MinBstVersion = null);
