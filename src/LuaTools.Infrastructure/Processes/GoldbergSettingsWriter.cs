using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using LuaTools.Application.Abstractions;
using LuaTools.Infrastructure.Goldberg;
using SteamKit2;

namespace LuaTools.Infrastructure.Processes;

/// <summary>
/// Generates the <c>steam_settings/</c> folder the Goldberg emulator reads beside its DLL —
/// the same files SteamAutoCrack's EMUGameInfo produces, but sourced from the CM PICS appinfo
/// we can already reach through <see cref="LuaTools.Infrastructure.Downloads.ISteamKitGateway"/>
/// instead of a keyed Web API.
/// </summary>
/// <remarks>
/// <para>Honest scope: only files derivable from public appinfo are written — appid, generic
/// configs, supported languages, depot ids, branches and the DLC list. Per-game achievement/
/// stat schemas, item definitions, inventory and controller glyphs all need the keyed
/// GetSchemaForGame API or published-file downloads, so they are deliberately absent: Goldberg
/// treats missing files as "no data" and keeps working.</para>
///
/// <para>The KV-derived files are only written when the data exists — e.g. <c>configs.app.ini</c>
/// with an explicit DLC list is skipped entirely without appinfo, leaving Goldberg's own
/// <c>unlock_all=1</c> default (report every DLC unlocked) rather than a wrong explicit list.</para>
/// </remarks>
internal static class GoldbergSettingsWriter
{
    /// <summary>Branch entry for branches.json (depots.branches children).</summary>
    internal sealed record BranchInfo(string Name, string Description, bool IsProtected, uint BuildId, uint TimeUpdated);

    /// <summary>Everything steam_settings can truthfully say about one app, pulled from PICS
    /// appinfo sections (common / extended / depots).</summary>
    internal sealed record AppInfo(
        IReadOnlyList<string> Languages,
        IReadOnlyList<uint> DepotIds,
        IReadOnlyList<uint> DlcIds,
        IReadOnlyList<BranchInfo> Branches);

    // ── Extraction ─────────────────────────────────────────────────

    /// <summary>Walk the PICS appinfo KV into the flat <see cref="AppInfo"/> the writer needs.
    /// Null when there's no tree to read (session down, app unknown, PICS denied).</summary>
    public static AppInfo? TryExtract(KeyValue? root)
    {
        if (root is null) return null;

        var common = FindChild(root, "common");
        var extended = FindChild(root, "extended");
        var depots = FindChild(root, "depots");

        var languages = ExtractLanguages(common);
        var (depotIds, dlcIds, branches) = ExtractDepots(depots);
        ExtractListOfDlc(extended, dlcIds);

        if (languages.Count + depotIds.Count + dlcIds.Count + branches.Count == 0) return null;
        return new AppInfo(languages, depotIds, [.. dlcIds.Distinct()], branches);
    }

    /// <summary>common.supported_languages: children are language codes; each carries
    /// supported="1"/"true".</summary>
    private static List<string> ExtractLanguages(KeyValue? common)
    {
        var languages = new List<string>();
        var langsNode = FindChild(common, "supported_languages");
        if (langsNode is null) return languages;
        foreach (var lang in langsNode.Children)
        {
            if (lang.Name is null) continue;
            bool supported = lang.Children.Any(c =>
                string.Equals(c.Name, "supported", StringComparison.OrdinalIgnoreCase) && IsTruthy(c.Value));
            if (supported) languages.Add(lang.Name);
        }
        return languages;
    }

    /// <summary>depots: numeric children are depot ids; "branches" is a sibling holding branch
    /// info. A depot child can also declare the DLC appid it belongs to (dlcappid).</summary>
    private static (List<uint> DepotIds, List<uint> DlcIds, List<BranchInfo> Branches) ExtractDepots(KeyValue? depots)
    {
        var depotIds = new List<uint>();
        var dlcIds = new List<uint>();
        var branches = new List<BranchInfo>();
        if (depots is null) return (depotIds, dlcIds, branches);

        foreach (var child in depots.Children)
        {
            if (child.Name is null) continue;
            if (string.Equals(child.Name, "branches", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var b in child.Children)
                {
                    if (b.Name is null) continue;
                    branches.Add(new BranchInfo(
                        b.Name,
                        FindChild(b, "description")?.Value ?? "",
                        IsTruthy(FindChild(b, "pwdrequired")?.Value),
                        ParseU32(FindChild(b, "buildid")?.Value),
                        ParseU32(FindChild(b, "timeupdated")?.Value)));
                }
                continue;
            }
            if (!uint.TryParse(child.Name, NumberStyles.Integer, CultureInfo.InvariantCulture, out uint depotId))
                continue;
            depotIds.Add(depotId);
            if (FindChild(child, "dlcappid")?.Value is { } dlcRaw &&
                uint.TryParse(dlcRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out uint dlcId) && dlcId != 0)
                dlcIds.Add(dlcId);
        }
        return (depotIds, dlcIds, branches);
    }

    /// <summary>extended.listofdlc is the authoritative comma-separated DLC id list — merged
    /// with the per-depot dlcappid hints into the caller's list.</summary>
    private static void ExtractListOfDlc(KeyValue? extended, List<uint> dlcIds)
    {
        if (extended is null || FindChild(extended, "listofdlc")?.Value is not { } csv) return;
        foreach (var part in csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (uint.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out uint id) && id != 0)
                dlcIds.Add(id);
    }

    // ── Writing ────────────────────────────────────────────────────

    /// <summary>Write the steam_settings tree into <paramref name="settingsDir"/> (created if
    /// missing). <paramref name="dlcName"/> resolves a DLC appid to its store name — null means
    /// "no catalog", and the writer falls back to SAC's "Unknown Steam app {id}" convention.</summary>
    public static void Write(
        string settingsDir, uint appId, AppInfo? info,
        string language, Func<uint, string?>? dlcName, IFileSystem fs)
    {
        fs.CreateDirectory(settingsDir);

        fs.WriteAllText(Path.Combine(settingsDir, "steam_appid.txt"),
            appId.ToString(CultureInfo.InvariantCulture));

        // configs.user.ini — account identity + language the game is told to use.
        WriteIni(fs, Path.Combine(settingsDir, "configs.user.ini"),
            ("user::general", new (string, string)[]
            {
                ("account_name", "LuaTools"),
                ("account_steamid", "76561197960287930"), // fixed fake id, same as SAC's default
                ("language", language),
            }));

        WriteIni(fs, Path.Combine(settingsDir, "configs.main.ini"),
            ("main::connectivity", new (string, string)[]
            {
                ("disable_networking", "0"),
                ("listen_port", "47584"),
                ("offline", "0"),
            }));

        WriteIni(fs, Path.Combine(settingsDir, "configs.overlay.ini"),
            ("overlay::general", new (string, string)[] { ("enable_experimental_overlay", "0") }));

        if (info is not null) WriteAppInfoFiles(settingsDir, info, dlcName, fs);
    }

    /// <summary>The KV-derived files — each only when its data exists. <c>configs.app.ini</c>
    /// with an explicit DLC list is skipped entirely without appinfo, leaving Goldberg's own
    /// <c>unlock_all=1</c> default (report every DLC unlocked) rather than a wrong empty list.</summary>
    private static void WriteAppInfoFiles(string settingsDir, AppInfo info, Func<uint, string?>? dlcName, IFileSystem fs)
    {
        if (info.Languages.Count > 0)
            fs.WriteAllText(Path.Combine(settingsDir, "supported_languages.txt"),
                string.Join('\n', info.Languages));

        if (info.DepotIds.Count > 0)
            fs.WriteAllText(Path.Combine(settingsDir, "depots.txt"),
                string.Join('\n', info.DepotIds.Select(i => i.ToString(CultureInfo.InvariantCulture))));

        if (info.Branches.Count > 0)
            fs.WriteAllText(Path.Combine(settingsDir, "branches.json"),
                JsonSerializer.Serialize(info.Branches.Select(b => new
                {
                    name = b.Name,
                    description = b.Description,
                    @protected = b.IsProtected,
                    build_id = b.BuildId,
                    time_updated = b.TimeUpdated,
                })));

        if (info.DlcIds.Count == 0) return;
        var props = new List<(string Key, string Val)> { ("unlock_all", "0") };
        foreach (uint id in info.DlcIds)
        {
            string? resolved = dlcName?.Invoke(id);
            props.Add((id.ToString(CultureInfo.InvariantCulture),
                Sanitize(string.IsNullOrWhiteSpace(resolved) ? $"Unknown Steam app {id}" : resolved)));
        }
        WriteIni(fs, Path.Combine(settingsDir, "configs.app.ini"), ("app::dlcs", [.. props]));
    }

    /// <summary>INI is [section] + key=value lines — hand-rolled because the files Goldberg
    /// parses are trivial and pulling an Ini library for four files isn't worth it.</summary>
    private static void WriteIni(IFileSystem fs, string path, params (string Section, (string Key, string Val)[] Props)[] sections)
    {
        var sb = new StringBuilder();
        foreach (var (section, props) in sections)
        {
            sb.Append('[').Append(section).Append("]\n");
            foreach (var (key, val) in props)
                sb.Append(key).Append('=').Append(val).Append('\n');
            sb.Append('\n');
        }
        fs.WriteAllText(path, sb.ToString());
    }

    /// <summary>Goldberg language name for the current UI culture — shared with the schema
    /// providers so <c>l=</c> fetches and the per-language cache agree on the same token.</summary>
    internal static string LanguageName() => GoldbergLanguage.Name();

    // ── KV helpers ─────────────────────────────────────────────────

    private static KeyValue? FindChild(KeyValue? parent, string name) =>
        parent?.Children.FirstOrDefault(c =>
            string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));

    private static bool IsTruthy(string? v) =>
        v is "1" or "true" || string.Equals(v, "true", StringComparison.OrdinalIgnoreCase);

    private static uint ParseU32(string? v) =>
        uint.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out uint n) ? n : 0;

    /// <summary>INI values are single-line; names with '=' would corrupt the pair, so '=' is
    /// fine (everything after the first is the value) but newlines must go.</summary>
    private static string Sanitize(string s) =>
        s.Replace('\r', ' ').Replace('\n', ' ').Trim();
}
