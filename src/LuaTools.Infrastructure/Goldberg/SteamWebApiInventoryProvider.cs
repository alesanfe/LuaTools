using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using LuaTools.Application.Abstractions;
using LuaTools.Infrastructure.Configuration;
using LuaTools.Infrastructure.Network;

namespace LuaTools.Infrastructure.Goldberg;

/// <summary>
/// Inventory item definitions via Steam's keyed Web API — the same
/// <c>"steam-webapi"</c> credential slot the schema provider uses, no new secret.
/// Two calls, mirroring SteamAutoCrack's GenerateInventory and Goldberg's own
/// generate_game_infos:
/// <list type="number">
/// <item><c>GET /IInventoryService/GetItemDefMeta/v1</c> → <c>{response:{digest}}</c></item>
/// <item><c>GET /IGameInventory/GetItemDefArchive/v0001?appid=&digest=</c> → item def array</item>
/// </list>
/// </summary>
/// <remarks>
/// The archive is reduced to the canonical <c>{itemdefid: {prop: "value"}}</c> object — every
/// property stringified, which is what the emulator's <c>defined_items</c> lookups expect.
/// Null on every expected miss (no key, 403, no digest, empty archive, transport failure):
/// inventory is enrichment, never an apply error.
/// </remarks>
public sealed class SteamWebApiInventoryProvider : IGoldbergInventoryProvider
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly HttpClient _http;
    private readonly IProviderSecrets _secrets;

    public SteamWebApiInventoryProvider(IProviderSecrets secrets)
        : this(AppHttp.Create(Timeout, new Uri(AppConfig.SteamWebApiBaseUrl)), secrets) { }

    internal SteamWebApiInventoryProvider(HttpClient http, IProviderSecrets secrets)
    {
        _http = http;
        _secrets = secrets;
    }

    public string Source => "webapi";

    public async Task<string?> GetItemsJsonAsync(long appId, CancellationToken ct = default)
    {
        string? key = _secrets.KeyFor(SteamWebApiSchemaProvider.KeyId);
        if (string.IsNullOrWhiteSpace(key)) return null;

        string? digest;
        string? archive;
        try
        {
            digest = await GetDigestAsync(appId, key, ct).ConfigureAwait(false);
            if (digest is null) return null;
            archive = await GetArchiveAsync(appId, digest, ct).ConfigureAwait(false);
            if (archive is null) return null;
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; }

        return Canonicalize(archive);
    }

    /// <summary><c>response.digest</c> from GetItemDefMeta — null when Steam has no inventory
    /// for the app (or the key was rejected).</summary>
    private async Task<string?> GetDigestAsync(long appId, string key, CancellationToken ct)
    {
        using var res = await _http.GetAsync(
            $"/IInventoryService/GetItemDefMeta/v1/?key={Uri.EscapeDataString(key)}&appid={appId}",
            ct).ConfigureAwait(false);
        if (res.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
            || !res.IsSuccessStatusCode)
            return null;

        var body = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        try
        {
            var root = JsonNode.Parse(body) as JsonObject;
            return root?["response"]?["digest"]?.GetValue<string>();
        }
        catch (JsonException) { return null; }
        catch (InvalidOperationException) { return null; } // digest wasn't a string
    }

    /// <summary>The raw GetItemDefArchive body — a top-level JSON array (tolerates a
    /// <c>{response:[…]}</c> wrap). Null on any non-success or unparseable body.</summary>
    private async Task<string?> GetArchiveAsync(long appId, string digest, CancellationToken ct)
    {
        using var res = await _http.GetAsync(
            $"/IGameInventory/GetItemDefArchive/v0001/?appid={appId}&digest={Uri.EscapeDataString(digest.Trim())}",
            ct).ConfigureAwait(false);
        if (!res.IsSuccessStatusCode) return null;
        var body = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        try
        {
            var node = JsonNode.Parse(body.Trim('\0', ' ', '\t', '\r', '\n'));
            return node switch
            {
                JsonArray => body,
                JsonObject o when o["response"] is JsonArray => o["response"]!.ToJsonString(),
                _ => null,
            };
        }
        catch (JsonException) { return null; }
    }

    /// <summary>Archive array → <c>{itemdefid: {prop: "value"}}</c>. Every leaf property is
    /// stringified (numbers keep invariant text, bools "true"/"false") — the emulator reads
    /// them as strings. Null when the archive holds no usable definitions.</summary>
    internal static string? Canonicalize(string archiveJson)
    {
        JsonArray? items;
        try { items = JsonNode.Parse(archiveJson) as JsonArray; }
        catch (JsonException) { return null; }
        if (items is null || items.Count == 0) return null;

        var defs = new JsonObject();
        foreach (var item in items)
        {
            if (item is not JsonObject obj) continue;
            var defId = obj["itemdefid"]?.ToString();
            if (string.IsNullOrEmpty(defId)) continue;

            var props = new JsonObject();
            foreach (var (key, value) in obj)
            {
                if (value is null) continue;
                props[key] = Stringify(value);
            }
            defs[defId] = props;
        }
        return defs.Count == 0 ? null : defs.ToJsonString();
    }

    /// <summary>SAC's <c>t.Value.ToString()</c> semantics, made explicit: primitives become their
    /// text form (numbers keep their literal, bools lowercase like the reference items.json),
    /// nested structures keep compact JSON (item defs don't carry any today).</summary>
    private static JsonNode? Stringify(JsonNode value)
    {
        if (value is JsonValue v && v.TryGetValue<JsonElement>(out var el))
            return el.ValueKind switch
            {
                JsonValueKind.String => JsonValue.Create(el.GetString()),
                JsonValueKind.Number => JsonValue.Create(el.GetRawText()),
                JsonValueKind.True => JsonValue.Create("true"),
                JsonValueKind.False => JsonValue.Create("false"),
                JsonValueKind.Null => null,
                _ => JsonValue.Create(el.GetRawText()),
            };
        return JsonValue.Create(value.ToJsonString());
    }
}
