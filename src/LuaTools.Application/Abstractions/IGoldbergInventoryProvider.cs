namespace LuaTools.Application.Abstractions;

/// <summary>
/// Source of Goldberg inventory item definitions (<c>items.json</c>/<c>default_items.json</c>
/// under <c>steam_settings/</c>). Unlike the achievement schema there is exactly one real
/// source today — Steam's keyed inventory endpoints — so this is a single-provider contract,
/// not a chain: null means "no inventory data", never an error.
/// </summary>
public interface IGoldbergInventoryProvider
{
    /// <summary>Stable identifier for logs/diagnostics ("webapi").</summary>
    string Source { get; }

    /// <summary>Canonical items payload for <paramref name="appId"/>: a JSON object keyed by
    /// item definition id whose values are objects of string properties — the shape
    /// <c>IGameInventory/GetItemDefArchive</c> returns and the Goldberg emulator's
    /// <c>defined_items</c> table consumes. Null when the app publishes no inventory or the
    /// source is unavailable (no key, offline, upstream error).</summary>
    Task<string?> GetItemsJsonAsync(long appId, CancellationToken ct = default);
}
