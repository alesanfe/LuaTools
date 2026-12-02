using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using LuaTools.Domain;

namespace LuaTools.Infrastructure.Network;

/// <summary>
/// PCGamingWiki via the public MediaWiki API. Two verified-accessible calls:
/// <c>list=search</c> resolves a game name to its page title (the appid.php shortcut is behind
/// Cloudflare and cargoquery is permission-gated — neither is usable programmatically), and
/// <c>prop=revisions</c> returns raw wikitext, which this parses into a compat profile: engines,
/// save/config paths, controller/ultrawide/HDR/crossplay/local-play flags.
/// </summary>
/// <remarks>
/// Wikitext values are free-form — fields come back as raw strings and the UI renders them as
/// badges. Everything is quiet-null so a CF challenge or an API change degrades to "no profile",
/// never an error.
/// </remarks>
public sealed class PcGamingWikiService : IDisposable
{
    private const string Api = "https://www.pcgamingwiki.com/w/api.php";
    private readonly HttpClient _http = AppHttp.CreateSecure(TimeSpan.FromMinutes(2));
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    public void Dispose() => _http.Dispose();

    /// <summary>appid → page title via the wiki's own search (name + appid tokens). Null when the
    /// search can't pin it down.</summary>
    public async Task<string?> ResolvePageAsync(string gameName, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(gameName)) return null;
        var url = $"{Api}?action=query&list=search&srsearch={Uri.EscapeDataString(gameName)}&format=json&srlimit=3";
        var data = await GetAsync<SearchResponse>(url, ct).ConfigureAwait(false);
        return data?.Query?.Search is { Count: > 0 } s ? s[0].Title : null;
    }

    /// <summary>Fetch + parse a page's wikitext into a compat profile.</summary>
    public async Task<PcGwProfile?> GetProfileAsync(string pageTitle, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(pageTitle)) return null;
        var url = $"{Api}?action=query&prop=revisions&rvprop=content&rvslots=main&format=json&titles={Uri.EscapeDataString(pageTitle)}&redirects=1";
        var data = await GetAsync<PageResponse>(url, ct).ConfigureAwait(false);
        var wikitext = data?.Query?.Pages?.Values
            .Select(pg => pg.Revisions?.FirstOrDefault()?.Slots?.Main?.Content)
            .FirstOrDefault(c => c is not null);
        return wikitext is null ? null : ParseWikitext(pageTitle, wikitext);
    }

    /// <summary>Resolve + fetch in one call.</summary>
    public async Task<PcGwProfile?> GetProfileForGameAsync(string gameName, CancellationToken ct = default)
        => await ResolvePageAsync(gameName, ct).ConfigureAwait(false) is { } title
            ? await GetProfileAsync(title, ct).ConfigureAwait(false)
            : null;

    /// <summary>Wikitext → profile. Line-shape fields (<c>|key = value</c>), engine rows
    /// (<c>{{Infobox game/row/engine|Name}}</c>) and data templates
    /// (<c>{{Game data/saves|Windows|path}}</c>) are all tolerated in their common spellings.</summary>
    internal static PcGwProfile ParseWikitext(string pageTitle, string wikitext)
    {
        var p = new PcGwProfile { PageTitle = pageTitle };

        p.Engines.AddRange(EngineRow.Matches(wikitext)
            .Select(m => m.Groups["e"].Value.Trim())
            .Where(e => e.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase));

        foreach (var g in DataRow.Matches(wikitext).Select(m => m.Groups))
        {
            string path = CleanValue(g["path"].Value);
            if (path.Length == 0) continue;
            if (g["kind"].Value.Equals("saves", StringComparison.OrdinalIgnoreCase))
                p.SavePaths.Add(path);
            else
                p.ConfigPaths.Add(path);
        }

        p.SaveCloud = Field(wikitext, "save game cloud", "savegame cloud", "cloud", "save_cloud");
        p.Ultrawide = Field(wikitext, "ultrawide", "ultrawidescreen");
        p.Hdr = Field(wikitext, "hdr");
        p.Controller = Field(wikitext, "controller support", "controller");
        p.LocalPlay = Field(wikitext, "local play", "localplay", "local multiplayer");
        p.Crossplay = Field(wikitext, "crossplay", "cross-play", "cross platform");
        return p;
    }

    /// <summary>First <c>|key = value</c> row matching any spelling; cleaned to a bare value.</summary>
    private static string? Field(string text, params string[] keys)
    {
        foreach (var k in keys)
        {
            var m = Regex.Match(text,
                $"^\\s*\\|\\s*{Regex.Escape(k)}\\s*=\\s*(?<v>.+)$",
                RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.ExplicitCapture,
                ReTimeout);
            if (m.Success) return CleanValue(m.Groups["v"].Value);
        }
        return null;
    }

    private static string CleanValue(string raw)
    {
        string v = raw.Trim();
        // Strip wiki markup the value may carry: comments, refs, template braces, links.
        v = Regex.Replace(v, "<!--.*?-->", "", RegexOptions.Singleline, ReTimeout);
        v = Regex.Replace(v, "<ref.*?</ref>", "",
            RegexOptions.Singleline | RegexOptions.IgnoreCase, ReTimeout);
        v = v.Replace("{{", "").Replace("}}", "");
        v = Regex.Replace(v, "\\[\\[(?:[^\\]|]*\\|)?(?<t>[^\\]]+)\\]\\]", "${t}",
            RegexOptions.None, ReTimeout);
        return v.Trim();
    }

    private static readonly TimeSpan ReTimeout = TimeSpan.FromSeconds(2);
    private static readonly Regex EngineRow =
        new(@"\{\{\s*Infobox game/row/engine\s*\|\s*(?<e>[^|}]+)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled, ReTimeout);
    private static readonly Regex DataRow =
        new(@"\{\{\s*Game data/(?<kind>saves|config)\s*\|\s*[^|}]*\|\s*(?<path>[^}]+)\}\}",
            RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.ExplicitCapture, ReTimeout);

    private async Task<T?> GetAsync<T>(string url, CancellationToken ct) where T : class
    {
        try
        {
            using var res = await _http.GetAsync(url, ct).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode) return null;
            return JsonSerializer.Deserialize<T>(
                await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false), JsonOpts);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return null; }
    }

    // Typed DTOs — the `pages` object has dynamic pageid keys, so it deserializes into a
    // Dictionary rather than any JsonElement enumeration.
    private sealed class SearchResponse
    {
        [JsonPropertyName("query")] public SearchQuery? Query { get; set; }
    }
    private sealed class SearchQuery
    {
        [JsonPropertyName("search")] public List<SearchHit> Search { get; set; } = [];
    }
    private sealed class SearchHit
    {
        [JsonPropertyName("title")] public string? Title { get; set; }
    }
    private sealed class PageResponse
    {
        [JsonPropertyName("query")] public PageQuery? Query { get; set; }
    }
    private sealed class PageQuery
    {
        [JsonPropertyName("pages")] public Dictionary<string, Page> Pages { get; set; } = [];
    }
    private sealed class Page
    {
        [JsonPropertyName("revisions")] public List<Revision>? Revisions { get; set; }
    }
    private sealed class Revision
    {
        [JsonPropertyName("slots")] public Slots? Slots { get; set; }
    }
    private sealed class Slots
    {
        [JsonPropertyName("main")] public SlotContent? Main { get; set; }
    }
    private sealed class SlotContent
    {
        [JsonPropertyName("*")] public string? Content { get; set; }
    }
}
