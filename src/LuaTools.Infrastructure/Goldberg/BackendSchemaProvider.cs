using System.Globalization;
using System.Net;
using System.Text.Json;
using LuaTools.Application.Abstractions;
using LuaTools.Domain;
using LuaTools.Infrastructure.Configuration;
using LuaTools.Infrastructure.Network;
using LuaTools.Infrastructure.Time;

namespace LuaTools.Infrastructure.Goldberg;

/// <summary>
/// Second link: the lua.tools backend <c>GET /api/schema?appid=</c> endpoint.
/// </summary>
/// <remarks>
/// <b>Honest external dependency:</b> this endpoint is a CONTRACT, not a guarantee — the
/// backend implementation lives in a separate repo and may not exist yet. The mapping is
/// deliberate: 404 → <see cref="GoldbergSchemaStatus.UnavailableBackendMissing"/> (the
/// endpoint literally isn't there), 401/403 → <see cref="GoldbergSchemaStatus.UnavailableAccessDenied"/>,
/// 5xx → <see cref="GoldbergSchemaStatus.UnavailableUpstreamError"/>, transport failure →
/// <see cref="GoldbergSchemaStatus.UnavailableNoCredentials"/> (the designated offline status).
/// A 200 whose body isn't a recognizable schema is <see cref="GoldbergSchemaStatus.InvalidSchema"/>,
/// never a partial fill.
///
/// Accepted 200 bodies: a bare schema JSON (validated by <see cref="GoldbergSchemaValidator"/>)
/// or an envelope <c>{"schema": {…}, "fetchedUtc": "…"}</c> — the provisional wire contract,
/// frozen in ADR-0016 until the backend ships its own schema.
/// </remarks>
public sealed class BackendSchemaProvider : IGoldbergSchemaProvider
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly HttpClient _http;
    private readonly GoldbergSchemaCache _cache;
    private readonly IClock _clock;

    public BackendSchemaProvider(IPlatformPaths paths, IFileSystem? fs = null, IClock? clock = null)
        : this(AppHttp.Create(Timeout, new Uri(AppConfig.ApiBaseUrl)),
              new GoldbergSchemaCache(GoldbergSchemaCache.DefaultDir(paths), fs, clock),
              clock)
    { }

    internal BackendSchemaProvider(HttpClient http, GoldbergSchemaCache cache, IClock? clock = null)
    {
        _http = http;
        _cache = cache;
        _clock = clock ?? SystemClock.Instance;
    }

    public string Source => "backend";
    public bool RequiresCredentials => false;

    public async Task<GoldbergSchemaResult> GetSchemaAsync(long appId, CancellationToken ct = default)
    {
        var lang = GoldbergLanguage.Name();
        string body;
        try
        {
            using var res = await _http
                .GetAsync($"/api/schema?appid={appId}&l={Uri.EscapeDataString(lang)}", ct)
                .ConfigureAwait(false);
            switch (res.StatusCode)
            {
                case HttpStatusCode.NotFound:
                    return Missing(GoldbergSchemaStatus.UnavailableBackendMissing);
                case HttpStatusCode.Unauthorized:
                case HttpStatusCode.Forbidden:
                    return Missing(GoldbergSchemaStatus.UnavailableAccessDenied);
            }
            if (!res.IsSuccessStatusCode)
                return Missing(GoldbergSchemaStatus.UnavailableUpstreamError);
            body = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch { return Missing(GoldbergSchemaStatus.UnavailableNoCredentials); } // offline/unreachable

        var (candidate, fetched) = Unwrap(body);
        if (!GoldbergSchemaValidator.IsCompleteSchema(candidate))
            return Missing(GoldbergSchemaStatus.InvalidSchema);

        var now = _clock.UtcNow;
        _cache.Write(appId, candidate!, now, lang);
        return GoldbergSchemaResult.Hit(GoldbergSchemaStatus.AvailableFromBackend,
            candidate!, Source, fetched ?? now);
    }

    /// <summary>Accept <c>{"schema":{…},"fetchedUtc":"…"}</c> or a bare schema document.</summary>
    private static (string? Schema, DateTimeOffset? Fetched) Unwrap(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("schema", out var inner) && inner.ValueKind == JsonValueKind.Object)
            {
                DateTimeOffset? fetched =
                    root.TryGetProperty("fetchedUtc", out var ts)
                    && ts.ValueKind == JsonValueKind.String
                    && DateTimeOffset.TryParse(ts.GetString(), CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind, out var parsed)
                        ? parsed : null;
                return (inner.GetRawText(), fetched);
            }
        }
        catch (JsonException) { /* not JSON at all → validator will reject the raw body */ }
        return (body, null);
    }

    private GoldbergSchemaResult Missing(GoldbergSchemaStatus status) =>
        GoldbergSchemaResult.Missing(status, Source);
}
