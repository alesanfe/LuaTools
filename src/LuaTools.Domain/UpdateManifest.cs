using System.Text.Json.Serialization;

namespace LuaTools.Domain;


/// <summary>One published build, as described by a mode's <c>latest.toml</c> update manifest.</summary>
/// <param name="Version">Release tag, e.g. "v1.0.0". Also builds the zip download URL.</param>
/// <param name="File">Bare filename the hash belongs to, e.g. "OpenSteamTool.dll".</param>
/// <param name="Sha256">Lowercase hex digest of that file.</param>
public sealed record UpdateManifest(string Version, string File, string Sha256);
