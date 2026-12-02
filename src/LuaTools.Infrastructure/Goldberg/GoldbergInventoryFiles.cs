using System.Text.Json;
using System.Text.Json.Nodes;
using LuaTools.Application.Abstractions;

namespace LuaTools.Infrastructure.Goldberg;

/// <summary>
/// Writes the inventory pair the Goldberg emulator reads under <c>steam_settings/</c>:
/// <c>items.json</c> (definition objects, consumed by GetItemDefinitionProperty AND — because
/// the emulator prefers it — as the default inventory, one of each def) and
/// <c>default_items.json</c> (the GBE <c>{itemId: {definition, quantity}}</c> fallback used
/// only when items.json is absent).
/// </summary>
internal static class GoldbergInventoryFiles
{
    /// <summary>Emit both files from the canonical <c>{defid: {prop: "value"}}</c> payload.
    /// Writes nothing when the payload is empty or unparseable — the emulator treats missing
    /// files as "no inventory", which is the honest state.</summary>
    public static void Write(string settingsDir, string? itemsJson, IFileSystem fs)
    {
        if (string.IsNullOrWhiteSpace(itemsJson)) return;
        JsonObject? defs;
        try { defs = JsonNode.Parse(itemsJson) as JsonObject; }
        catch (JsonException) { return; }
        if (defs is null || defs.Count == 0) return;

        fs.WriteAllText(Path.Combine(settingsDir, "items.json"), defs.ToJsonString());

        var fallback = new JsonObject();
        foreach (var defId in defs.Select(p => p.Key))
        {
            // definition must be numeric for the emulator's stoi(); quantity 1 = "one of each",
            // the same effective inventory items.json-as-user_items already produces.
            if (!int.TryParse(defId, System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out int id) || id <= 0)
                continue;
            fallback[defId] = new JsonObject
            {
                ["definition"] = id,
                ["quantity"] = 1,
            };
        }
        if (fallback.Count > 0)
            fs.WriteAllText(Path.Combine(settingsDir, "default_items.json"), fallback.ToJsonString());
    }
}
