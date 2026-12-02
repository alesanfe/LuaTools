using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Xml.Linq;
using LuaTools.Domain;

namespace LuaTools.Infrastructure.Network;

/// <summary>
/// Generic Atom/RSS reader with conditional-GET caching: an ETag/Last-Modified hit costs the
/// provider nothing on a 304, so feeds can be polled cheaply (releases, news, provider status).
/// Parse covers both wire shapes — Atom <c>&lt;feed&gt;&lt;entry&gt;</c> and RSS
/// <c>&lt;channel&gt;&lt;item&gt;</c> — into <see cref="FeedEntry"/>.
/// </summary>
public sealed class SyndicationFeedService : IDisposable
{
    private readonly HttpClient _http = AppHttp.CreateSecure(TimeSpan.FromMinutes(1));

    private sealed record CacheMeta(string? ETag, string? LastModified);
    private readonly ConcurrentDictionary<string, CacheMeta> _validators = new(StringComparer.Ordinal);

    public void Dispose() => _http.Dispose();

    /// <summary>Entries for a feed — newest first per the wire's own order. Null on failure;
    /// a 304 returns the same entries reparsed from the (cheap) cached body when provided via
    /// <paramref name="cachedBody"/>.</summary>
    public async Task<IReadOnlyList<FeedEntry>?> GetAsync(
        string url, string? cachedBody = null, CancellationToken ct = default)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            if (_validators.TryGetValue(url, out var meta))
            {
                if (meta.ETag is not null) req.Headers.TryAddWithoutValidation("If-None-Match", meta.ETag);
                if (meta.LastModified is not null)
                    req.Headers.TryAddWithoutValidation("If-Modified-Since", meta.LastModified);
            }

            using var res = await _http.SendAsync(req, ct).ConfigureAwait(false);
            if (res.StatusCode == HttpStatusCode.NotModified)
                return cachedBody is null ? null : Parse(cachedBody);
            if (!res.IsSuccessStatusCode) return null;

            var body = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            _validators[url] = new CacheMeta(
                res.Headers.ETag?.Tag,
                res.Content.Headers.LastModified?.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
            return Parse(body);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return null; }
    }

    /// <summary>Atom and RSS both → entries. Never throws; unparsable input yields null.</summary>
    public static IReadOnlyList<FeedEntry>? Parse(string body)
    {
        XDocument doc;
        try { doc = XDocument.Parse(body); }
        catch { return null; }

        var root = doc.Root;
        if (root is null) return null;

        // Atom: <feed xmlns="http://www.w3.org/2005/Atom"><entry>…
        XNamespace atom = "http://www.w3.org/2005/Atom";
        if (root.Name == atom + "feed")
        {
            return root.Elements(atom + "entry").Select(e => new FeedEntry(
                e.Element(atom + "id")?.Value ?? e.Element(atom + "link")?.Attribute("href")?.Value ?? "",
                e.Element(atom + "title")?.Value ?? "",
                e.Elements(atom + "link").Select(l => l.Attribute("href")?.Value)
                    .FirstOrDefault(h => h is not null),
                Date.Try(e.Element(atom + "updated")?.Value ?? e.Element(atom + "published")?.Value),
                e.Element(atom + "summary")?.Value ?? e.Element(atom + "content")?.Value))
                .ToList();
        }

        // RSS: <rss><channel><item>…
        var channel = root.Name == "rss" ? root.Element("channel") : root;
        if (channel?.Elements("item") is { } items)
        {
            var list = items.Select(i => new FeedEntry(
                i.Element("guid")?.Value ?? i.Element("link")?.Value ?? "",
                i.Element("title")?.Value ?? "",
                i.Element("link")?.Value,
                Date.Try(i.Element("pubDate")?.Value ?? i.Element("date")?.Value),
                i.Element("description")?.Value)).ToList();
            if (list.Count > 0) return list;
        }
        return null;
    }

    private static class Date
    {
        public static DateTimeOffset? Try(string? s) =>
            DateTimeOffset.TryParse(s, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var d) ? d : null;
    }
}
