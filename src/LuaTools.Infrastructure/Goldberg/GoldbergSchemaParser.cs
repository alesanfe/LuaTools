using System.Text.Json;
using System.Text.Json.Nodes;

namespace LuaTools.Infrastructure.Goldberg;

/// <summary>
/// Reduces any validated Goldberg schema payload to the typed achievement list the
/// steam_settings writer needs. Accepts every shape <see cref="GoldbergSchemaValidator"/>
/// admits: the canonical <c>{achievements, stats}</c>, a raw GetSchemaForGame body
/// (<c>{game:{availableGameStats:{…}}}</c>), or the same under <c>response</c>/<c>schema</c>
/// wrappers — so a manual import can be the unmodified API response.
/// </summary>
/// <remarks>
/// Field coercion mirrors what the Goldberg/GBE dlls actually read: <c>hidden</c> accepts
/// bool/number/string, text fields accept a plain string or a per-language object (the
/// emulator's own fallback order: requested language → english → first available →
/// "token"). Entries without a usable <c>name</c> are dropped — the emulator discards them
/// too. Stats are parsed but intentionally NOT emitted: see
/// <see cref="GoldbergSchemaFiles"/> for why stats.txt stays unwritten.
/// </remarks>
internal static class GoldbergSchemaParser
{
    internal sealed record Achievement(
        string Name, string DisplayName, string Description, bool Hidden,
        string? IconUrl, string? IconGrayUrl);

    internal sealed record Data(IReadOnlyList<Achievement> Achievements);

    /// <summary>Parse <paramref name="schemaJson"/>; null when it carries no achievement
    /// section at all or isn't JSON. An empty result is still a valid <see cref="Data"/> —
    /// "schema exists, game has zero achievements".</summary>
    public static Data? TryParse(string? schemaJson, string language = "english")
    {
        if (string.IsNullOrWhiteSpace(schemaJson)) return null;
        JsonNode? root;
        try { root = JsonNode.Parse(schemaJson); }
        catch (JsonException) { return null; }

        var stats = FindStatsNode(root);
        if (stats?["achievements"] is not { } achievementsNode) return null;
        return new Data(ParseAchievements(achievementsNode, language));
    }

    // ── Shape normalization ─────────────────────────────────────────

    /// <summary>The node holding <c>achievements</c>/<c>stats</c>: the root itself when it
    /// already is the stats payload, else game.availableGameStats under any tolerated
    /// envelope, unwrapping one <c>schema</c> level.</summary>
    private static JsonObject? FindStatsNode(JsonNode? node, int depth = 0)
    {
        if (node is not JsonObject o || depth > 2) return null;
        if (o.ContainsKey("achievements") || o.ContainsKey("stats")) return o;
        if (o["schema"] is JsonObject inner
            && FindStatsNode(inner, depth + 1) is { } viaSchema) return viaSchema;
        foreach (var game in Games(o))
            foreach (var key in new[] { "availableGameStats", "available_game_stats" })
                if (game[key] is JsonObject stats) return stats;
        return null;
    }

    /// <summary>Every plausible <c>game</c> object: root.game and root.response.game.</summary>
    private static IEnumerable<JsonObject> Games(JsonObject root)
    {
        if (root["game"] is JsonObject direct) yield return direct;
        if (root["response"] is JsonObject response && response["game"] is JsonObject wrapped)
            yield return wrapped;
    }

    // ── Achievement extraction ──────────────────────────────────────

    /// <summary>achievements may be an array (Web API / Goldberg example / SAC output) or an
    /// object keyed by API name (GSE-Generator shape) — both reduce to the same list.</summary>
    private static List<Achievement> ParseAchievements(JsonNode node, string language)
    {
        var list = new List<Achievement>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(JsonObject? entry, string? keyName)
        {
            if (entry is null) return;
            string? name = Text(entry["name"]) ?? keyName;
            if (string.IsNullOrWhiteSpace(name) || !seen.Add(name)) return;
            list.Add(new Achievement(
                name,
                Localized(entry["displayName"], language) ?? "",
                Localized(entry["description"], language) ?? "",
                Truthy(entry["hidden"]),
                Text(entry["icon"]),
                Text(entry["icongray"])));
        }

        switch (node)
        {
            case JsonArray array:
                foreach (var item in array)
                    if (item is JsonObject o) Add(o, null);
                break;
            case JsonObject keyed:
                foreach (var (key, value) in keyed)
                    Add(value as JsonObject, key);
                break;
        }
        return list;
    }

    // ── Value coercion ──────────────────────────────────────────────

    private static string? Text(JsonNode? node) =>
        node is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s)
            ? s : null;

    /// <summary>hidden arrives as 0/1 (Web API), true/false, or "0"/"1" (hand-written
    /// files) depending on the source — all collapse to bool.</summary>
    private static bool Truthy(JsonNode? node) => node switch
    {
        null => false,
        JsonValue v when v.TryGetValue<bool>(out var b) => b,
        JsonValue v when v.TryGetValue<long>(out var n) => n != 0,
        JsonValue v when v.TryGetValue<double>(out var d) => d != 0,
        JsonValue v when v.TryGetValue<string>(out var s) =>
            s is "1" || string.Equals(s, "true", StringComparison.OrdinalIgnoreCase),
        _ => false,
    };

    /// <summary>Text field that may be a plain string or a {language: text} object. Fallback
    /// order mirrors the emulator: requested language → english → first string → "token".</summary>
    private static string? Localized(JsonNode? node, string language)
    {
        if (node is null) return null;
        if (Text(node) is { } plain) return plain;
        if (node is not JsonObject map) return null;

        foreach (var key in new[] { language, "english", "token" })
            foreach (var (k, v) in map)
                if (string.Equals(k, key, StringComparison.OrdinalIgnoreCase) && Text(v) is { } hit)
                    return hit;
        foreach (var (_, v) in map)
            if (Text(v) is { } first) return first;
        return null;
    }

    // ── Icon planning (shared by downloader and writer) ─────────────

    /// <summary>Map every distinct icon URL to the local filename it will be staged as.
    /// Deterministic — the downloader and <see cref="GoldbergSchemaFiles"/> both derive the
    /// same mapping from the same parsed data, so a file staged under one name is found
    /// under that name at write time. Colliding filenames get a numeric suffix in schema
    /// order.</summary>
    public static IReadOnlyDictionary<string, string> PlanIconFiles(Data data)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var url in data.Achievements.SelectMany(a => new[] { a.IconUrl, a.IconGrayUrl }))
        {
            if (url is null || map.ContainsKey(url)) continue;
            string? file = IconFileName(url);
            if (file is null) continue;
            string candidate = file;
            int n = 2;
            while (taken.Contains(candidate))
                candidate = Suffix(file, n++);
            taken.Add(candidate);
            map[url] = candidate;
        }
        return map;
    }

    private static string Suffix(string file, int n) =>
        $"{Path.GetFileNameWithoutExtension(file)}-{n}{Path.GetExtension(file)}";

    /// <summary>Safe local filename for an icon URL — last path segment, invalid chars
    /// folded to '_'. Null for non-http(s) or filename-less URLs (data: URIs, bare paths).</summary>
    public static string? IconFileName(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)
            || !Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https"))
            return null;

        string name = Path.GetFileName(uri.LocalPath);
        if (string.IsNullOrWhiteSpace(name) || name is "." or "..") return null;
        var chars = name.Select(c =>
            char.IsLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_').ToArray();
        return new string(chars);
    }
}
