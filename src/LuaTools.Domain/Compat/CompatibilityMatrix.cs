using System.IO;
using System.Text.Json;

namespace LuaTools.Domain.Compat;


/// <summary>PORT-003: the versioned compatibility contract (compatibility.json, shipped per
/// release). Unknown/newer fields are ignored; a schema from the future falls back to defaults.</summary>
public sealed record CompatibilityMatrix(
    int SchemaVersion,
    int MinWindowsBuild,
    string RequiredArch,
    int DotNetMajor,
    long MinFreeDiskBytes,
    string? BstMinVersion);
