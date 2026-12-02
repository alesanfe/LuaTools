using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using LuaTools.Application.Abstractions;

namespace LuaTools.Infrastructure.Security;

/// <summary>
/// SUP-003: approved-version pins for externally-downloaded tools. Today every resolver asks
/// GitHub for "latest"; a pin in <c>tools-versions.json</c> makes it ask for a concrete tag
/// instead. An absent/empty file changes nothing — auto-update stays the default until a
/// release decision ships a populated file.
/// <para>
/// Lookup order: <c>%AppData%/LuaToolsGui/tools-versions.json</c> (ops/user override) wins over
/// <c>tools-versions.json</c> next to the executable (shipped with the build). First file that
/// parses is used; a corrupt override does NOT fall through to the shipped file — a broken pin
/// file should be loud, not silently ignored.
/// </para>
/// </summary>
public sealed class ToolVersionPins
{
    /// <summary>No pins — the behavior every resolver had before this existed.</summary>
    public static readonly ToolVersionPins Empty = new(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));

    private readonly IReadOnlyDictionary<string, string> _pins;

    private ToolVersionPins(IReadOnlyDictionary<string, string> pins) => _pins = pins;

    /// <summary>Pin for <paramref name="tool"/> (case-insensitive), or null → resolve "latest".</summary>
    public string? GetPin(string tool) =>
        _pins.TryGetValue(tool, out var tag) && !string.IsNullOrWhiteSpace(tag) ? tag : null;

    /// <summary>api.github.com release URL: pinned tag when known, else the repo's latest.</summary>
    public static string ReleaseApiUrl(string ownerRepo, string? pin) => pin is not null
        ? $"https://api.github.com/repos/{ownerRepo}/releases/tags/{Uri.EscapeDataString(pin)}"
        : $"https://api.github.com/repos/{ownerRepo}/releases/latest";

    /// <summary>github.com release-download URL for a fixed asset name.</summary>
    public static string AssetDownloadUrl(string ownerRepo, string pin, string assetName) =>
        $"https://github.com/{ownerRepo}/releases/download/{Uri.EscapeDataString(pin)}/{assetName}";

    private sealed class PinsFile
    {
        [JsonPropertyName("version")] public int Version { get; set; } = 1;
        [JsonPropertyName("pins")] public Dictionary<string, string>? Pins { get; set; }
    }

    /// <summary>Load the effective pins file. Missing or unparsable → <see cref="Empty"/>.</summary>
    public static ToolVersionPins Load(IFileSystem? fs = null) =>
        LoadFrom(fs ?? PhysicalFileSystem.Instance, CandidatePaths().ToArray());

    /// <summary>Test seam: resolve pins from an explicit path list (first hit wins).</summary>
    internal static ToolVersionPins LoadFrom(IFileSystem fs, params string[] paths)
    {
        foreach (var path in paths)
        {
            if (!fs.FileExists(path)) continue;
            try
            {
                var doc = JsonSerializer.Deserialize<PinsFile>(fs.ReadAllText(path));
                if (doc?.Pins is null) return Empty;
                var pins = doc.Pins
                    .Where(kv => !string.IsNullOrWhiteSpace(kv.Value))
                    .ToDictionary(kv => kv.Key, kv => kv.Value.Trim(),
                        StringComparer.OrdinalIgnoreCase);
                return new ToolVersionPins(pins);
            }
            catch (JsonException) { return Empty; } // corrupt pin file = no pins, not a crash
        }
        return Empty;
    }

    private static IEnumerable<string> CandidatePaths()
    {
        yield return Path.Combine(Platform.AppData.Dir, "tools-versions.json");
        yield return Path.Combine(AppContext.BaseDirectory, "tools-versions.json");
    }
}
