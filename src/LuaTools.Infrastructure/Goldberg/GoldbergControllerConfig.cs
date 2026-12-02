using System.Text.Json;
using LuaTools.Application.Abstractions;
using SteamKit2;

namespace LuaTools.Infrastructure.Goldberg;

/// <summary>
/// Steam Input controller configs for <c>steam_settings/controller/*.txt</c> — the third
/// piece of the SAC Generate* family, and the only one that needs NO credential:
/// <list type="number">
/// <item>PICS appinfo <c>config.steamcontrollerconfigdetails</c> names the published-file id
/// of the game's controller config (anonymous CM — already fetched for languages/depots).</item>
/// <item><c>ISteamRemoteStorage/GetPublishedFileDetails</c> (keyless POST) resolves it to a
/// <c>file_url</c> on Steam's CDN.</item>
/// <item>The downloaded text VDF is converted by <see cref="GoldbergControllerVdf"/>.</item>
/// </list>
/// </summary>
internal static class GoldbergControllerConfig
{
    /// <summary>Controller types in SAC's preference order — first match wins. Types not in
    /// this list are ignored even when the game ships them.</summary>
    private static readonly string[] PreferredTypes =
    [
        "controller_xbox360",
        "controller_xboxone",
        "controller_steamcontroller_gordon",
        "controller_ps4",
        "controller_ps5",
        "controller_switch_pro",
        "controller_neptune",
    ];

    /// <summary>Published-file id of the controller config to deploy, or null when the app
    /// has none (or appinfo wasn't available). Selection mirrors SAC: the child must enable
    /// the "default" branch and its <c>controller_type</c> must be in
    /// <see cref="PreferredTypes"/>.</summary>
    public static ulong? SelectPublishedFileId(KeyValue? appInfo)
    {
        var config = FindChild(appInfo, "config");
        var details = FindChild(config, "steamcontrollerconfigdetails");
        if (details is null) return null;

        // Collect the enabled candidates once, then walk preference order.
        var enabled = new List<KeyValue>();
        foreach (var child in details.Children)
        {
            if (child.Name is null) continue;
            var branches = FindChild(child, "enabled_branches")?.Value;
            if (branches is null) continue;
            if (!branches.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Any(b => string.Equals(b, "default", StringComparison.OrdinalIgnoreCase)))
                continue;
            enabled.Add(child);
        }
        if (enabled.Count == 0) return null;

        foreach (var type in PreferredTypes)
            foreach (var con in enabled)
                if (string.Equals(FindChild(con, "controller_type")?.Value, type,
                        StringComparison.OrdinalIgnoreCase)
                    && ulong.TryParse(con.Name, out ulong id) && id != 0)
                    return id;
        return null;
    }

    /// <summary>Full pipeline: published-file id → details → file_url → VDF → preset texts.
    /// Null on every expected miss — controller configs are enrichment.</summary>
    public static async Task<IReadOnlyDictionary<string, string>?> FetchPresetsAsync(
        ulong publishedFileId, HttpClient http, CancellationToken ct = default)
    {
        string? fileUrl = await GetFileUrlAsync(publishedFileId, http, ct).ConfigureAwait(false);
        if (fileUrl is null) return null;

        byte[] vdfBytes;
        try
        {
            using var res = await http.GetAsync(fileUrl, ct).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode) return null;
            // Controller configs are tens of KB; cap at 8 MB so a hostile URL can't stream forever.
            if (res.Content.Headers.ContentLength is > 8L * 1024 * 1024) return null;
            vdfBytes = await res.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            if (vdfBytes.Length > 8 * 1024 * 1024) return null;
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; }

        string vdfText;
        try { vdfText = System.Text.Encoding.UTF8.GetString(vdfBytes); }
        catch { return null; }

        var presets = GoldbergControllerVdf.ConvertPresets(vdfText);
        return presets.Count == 0 ? null : presets;
    }

    /// <summary>Keyless published-file details — the endpoint serves sharedfiles metadata to
    /// anyone (verified: no key param required). Returns the non-empty file_url or null.</summary>
    private static async Task<string?> GetFileUrlAsync(ulong publishedFileId, HttpClient http, CancellationToken ct)
    {
        try
        {
            using var content = new FormUrlEncodedContent(new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["itemcount"] = "1",
                ["publishedfileids[0]"] = publishedFileId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            });
            using var res = await http.PostAsync(
                "/ISteamRemoteStorage/GetPublishedFileDetails/v1/", content, ct).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode) return null;

            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            if (!doc.RootElement.TryGetProperty("response", out var response)
                || !response.TryGetProperty("publishedfiledetails", out var details)
                || details.ValueKind != JsonValueKind.Array
                || details.GetArrayLength() == 0)
                return null;

            var first = details[0];
            if (!first.TryGetProperty("file_url", out var url)) return null;
            var s = url.GetString();
            return string.IsNullOrWhiteSpace(s) ? null : s;
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
    }

    /// <summary>Write <c>controller/{preset}.txt</c> files. Preset names come from game VDFs —
    /// sanitize to filename-safe chars so a hostile config can't path-traverse out of the
    /// settings dir (SAC writes them raw; we don't inherit that).</summary>
    public static void Write(string settingsDir, IReadOnlyDictionary<string, string> presets, IFileSystem fs)
    {
        string dir = Path.Combine(settingsDir, "controller");
        fs.CreateDirectory(dir);
        foreach (var (preset, content) in presets)
        {
            string safe = SanitizeFileName(preset);
            if (safe.Length == 0) continue;
            fs.WriteAllText(Path.Combine(dir, safe + ".txt"), content);
        }
    }

    private static string SanitizeFileName(string name)
    {
        var chars = name.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray();
        var s = new string(chars).Trim('_');
        return s.Length > 64 ? s[..64] : s;
    }

    private static KeyValue? FindChild(KeyValue? parent, string name) =>
        parent?.Children.FirstOrDefault(c =>
            string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
}
