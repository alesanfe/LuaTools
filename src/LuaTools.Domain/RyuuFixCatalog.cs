using System.Text.Json;
using System.Text.Json.Serialization;

namespace LuaTools.Domain;


/// <summary>
/// Ryuu's public fixes catalog (generator.ryuu.lol/files/fixes.json — keyless). One game per entry,
/// each listing the fix zips it hosts. Downloads themselves are keyed (X-Auth-Key, same as their
/// manifest API), but the catalog lets the app show what's available and synthesize fix rows that
/// merge with the lua.tools listing.
/// </summary>
public sealed class RyuuFixEntry
{
    [JsonPropertyName("href")] public string Href { get; set; } = "";
    [JsonPropertyName("filename")] public string Filename { get; set; } = "";
    [JsonPropertyName("size")] public long Size { get; set; }
    [JsonPropertyName("badges")] public List<string> Badges { get; set; } = [];
}

public sealed class RyuuFixGame
{
    [JsonPropertyName("appid")] public long AppId { get; set; }
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("fixes")] public List<RyuuFixEntry> Fixes { get; set; } = [];
}

public static class RyuuFixCatalog
{
    /// <summary>Parse fixes.json. Never throws — a malformed body yields null so the caller falls
    /// back to its cached snapshot.</summary>
    public static List<RyuuFixGame>? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<List<RyuuFixGame>>(json); }
        catch (JsonException) { return null; }
    }

    /// <summary>The game-row shape the Fixes listing binds to — synthesized so Ryuu-only games
    /// appear in the same grid as lua.tools-listed ones.</summary>
    public static DenuvoGameListing ToListing(RyuuFixGame g) => new()
    {
        AppId = g.AppId.ToString(System.Globalization.CultureInfo.InvariantCulture),
        Name = g.Name,
        // The catalog carries no artwork — Steam's CDN serves the same header image lua.tools
        // listings use, keyed by appid alone. Keyless.
        HeaderImage = $"https://cdn.akamai.steamstatic.com/steam/apps/{g.AppId}/header.jpg",
        FixCount = g.Fixes.Count,
        Tags = g.Fixes.SelectMany(f => f.Badges).Distinct(StringComparer.Ordinal)
            .Select(b => new DenuvoTag { Id = "ryuu:" + b, Name = b, Slug = "ryuu:" + b }).ToList(),
    };

    /// <summary>The fix-row shape the flyout binds to. Id carries the source prefix so it can't
    /// collide with backend fix ids and so revert records stay namespaced per source.</summary>
    public static DenuvoFix ToFix(RyuuFixEntry f)
    {
        string baseName = string.IsNullOrWhiteSpace(f.Filename) ? f.Href : f.Filename;
        return new DenuvoFix
        {
            Id = "ryuu:" + Path.GetFileNameWithoutExtension(baseName),
            Title = baseName,
            Description = null,
            Tags = f.Badges.Select(b => new DenuvoTag { Id = "ryuu:" + b, Name = b, Slug = "ryuu:" + b }).ToList(),
            HasManifest = false,
            HasFix = true,
            FixFilename = baseName,
        };
    }
}
