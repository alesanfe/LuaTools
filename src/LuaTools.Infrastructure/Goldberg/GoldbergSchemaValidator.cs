using System.Text.Json;

namespace LuaTools.Infrastructure.Goldberg;

/// <summary>
/// Shallow structural check for a "complete" Goldberg stats/achievements schema. Deliberately
/// does NOT validate per-field content — the consumers (steam_settings writer, stat UI) own
/// deep validation. This gate only answers: "is this JSON recognizably a schema at all?"
/// </summary>
/// <remarks>
/// Recognized shapes (any one suffices):
/// <list type="bullet">
///   <item>Goldberg file shape — top-level <c>achievements</c> and/or <c>stats</c> keys
///   (object or array; empty collections are legitimate — a game may have no achievements).</item>
///   <item>Steam Web API envelope — <c>available_game_stats</c>/<c>availableGameStats</c> at root,
///   under <c>game</c>, or under <c>response.game</c> (raw GetSchemaForGame responses are
///   accepted verbatim so a manual import can be the unmodified API payload; the live API
///   returns <c>{game:{availableGameStats:{achievements,stats}}}</c> — no response wrapper).</item>
///   <item>A <c>{"schema": …}</c> wrapper around either of the above — one unwrap level.</item>
/// </list>
/// Anything else (truncated JSON, an array, an unrelated object, HTML error pages saved as
/// .json) is <see cref="GoldbergSchemaStatus.InvalidSchema"/> material.
/// </remarks>
internal static class GoldbergSchemaValidator
{
    private const int MaxDepth = 4;

    public static bool IsCompleteSchema(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return false;
        try
        {
            using var doc = JsonDocument.Parse(json);
            return IsSchemaNode(doc.RootElement, 0);
        }
        catch (JsonException) { return false; }
    }

    private static bool IsSchemaNode(JsonElement el, int depth)
    {
        if (el.ValueKind != JsonValueKind.Object || depth > MaxDepth) return false;
        if (el.TryGetProperty("achievements", out _) || el.TryGetProperty("stats", out _)
            || el.TryGetProperty("available_game_stats", out _) || el.TryGetProperty("availableGameStats", out _))
            return true;
        foreach (string key in WrapperKeys)
            if (el.TryGetProperty(key, out var child) && IsSchemaNode(child, depth + 1))
                return true;
        return false;
    }

    private static readonly string[] WrapperKeys = ["schema", "game", "response"];
}
