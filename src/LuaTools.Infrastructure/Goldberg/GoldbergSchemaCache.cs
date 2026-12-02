using System.Globalization;
using System.Text.Json;
using LuaTools.Application.Abstractions;
using LuaTools.Infrastructure.FileSystem;
using LuaTools.Infrastructure.Time;

namespace LuaTools.Infrastructure.Goldberg;

/// <summary>
/// Last-good store for fetched Goldberg schemas: one envelope file per appId under
/// <c>{DataDir}\goldberg-schemas\</c>. Every successful remote fetch writes through here so a
/// later offline session still has data — and a stale copy is reported as
/// <see cref="Domain.GoldbergSchemaStatus.StaleSchema"/>, never silently as fresh.
/// </summary>
/// <remarks>
/// Envelope: <c>{"fetchedUtc":"…","schemaJson":"…"}</c> — the schema payload is stored as a
/// raw JSON string so the cached copy is byte-for-byte what the provider produced (same
/// convention as <c>DenuvoCatalogService</c>'s raw-JSON snapshots). Writes go through a
/// same-directory temp file + rename so a crash mid-write leaves the previous good copy, not
/// a torn one. Cache failures are swallowed — persistence is best-effort and must never fail
/// a fetch that already succeeded.
/// </remarks>
internal sealed class GoldbergSchemaCache
{
    /// <summary>Schemas change on a timescale of months; a month of freshness is generous.</summary>
    public static readonly TimeSpan DefaultTtl = TimeSpan.FromDays(30);

    private readonly string _dir;
    private readonly IFileSystem _fs;
    private readonly IClock _clock;
    private readonly TimeSpan _ttl;

    public GoldbergSchemaCache(string dir, IFileSystem? fs = null, IClock? clock = null, TimeSpan? ttl = null)
    {
        _dir = dir;
        _fs = fs ?? PhysicalFileSystem.Instance;
        _clock = clock ?? SystemClock.Instance;
        _ttl = ttl ?? DefaultTtl;
    }

    /// <summary><c>{DataDir}\goldberg-schemas</c> — shared root for cache and manual imports.</summary>
    public static string DefaultDir(IPlatformPaths paths) =>
        Path.Combine(paths.DataDir, "goldberg-schemas");

    /// <summary>Directory the user drops manual imports into: <c>{dir}\manual\{appid}.json</c>.</summary>
    public static string ManualDir(string schemaDir) => Path.Combine(schemaDir, "manual");

    /// <summary>One file per (appId, language): <c>{appId}.{lang}.schema.json</c>. The Web API
    /// schema is fetched with <c>l=</c>, so a cached copy only answers for the language it was
    /// fetched in — a UI-language switch is a cache miss, not stale names.</summary>
    private string PathFor(long appId, string language) =>
        Path.Combine(_dir, $"{appId}.{Sanitize(language)}.schema.json");

    /// <summary>Read a cached schema for <paramref name="language"/>. Corrupt envelopes and
    /// payloads that no longer pass structural validation read as a miss — the file self-heals
    /// on the next write.</summary>
    public bool TryRead(long appId, string language, out string? schemaJson, out DateTimeOffset fetchedUtc)
    {
        schemaJson = null;
        fetchedUtc = default;
        string path = PathFor(appId, language);
        if (!_fs.FileExists(path)) return false;
        try
        {
            using var doc = JsonDocument.Parse(_fs.ReadAllText(path));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("schemaJson", out var payload)
                || payload.ValueKind != JsonValueKind.String
                || !GoldbergSchemaValidator.IsCompleteSchema(payload.GetString()))
                return false;
            if (root.TryGetProperty("fetchedUtc", out var ts)
                && ts.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(ts.GetString(), CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind, out var parsed))
                fetchedUtc = parsed;
            else
                fetchedUtc = DateTimeOffset.MinValue; // unknown age → treated as stale
            schemaJson = payload.GetString();
            return true;
        }
        catch { return false; }
    }

    public void Write(long appId, string schemaJson, DateTimeOffset fetchedUtc, string language)
    {
        try
        {
            _fs.CreateDirectory(_dir);
            string path = PathFor(appId, language);
            string tmp = path + ".tmp";
            string envelope = JsonSerializer.Serialize(new
            {
                fetchedUtc = fetchedUtc.ToString("O"),
                schemaJson,
            });
            _fs.WriteAllText(tmp, envelope);
            _fs.MoveFile(tmp, path, overwrite: true);
        }
        catch { /* best-effort — a cache write must never fail the fetch that fed it */ }
    }

    public bool IsFresh(DateTimeOffset fetchedUtc) =>
        fetchedUtc != DateTimeOffset.MinValue && _clock.UtcNow - fetchedUtc < _ttl;

    /// <summary>Language tokens are our own lowercase vocabulary; keep only filename-safe chars
    /// so a future mapping can't smuggle a path separator into the cache name.</summary>
    private static string Sanitize(string language)
    {
        var chars = language.Where(char.IsLetterOrDigit).ToArray();
        return chars.Length == 0 ? "english" : new string(chars).ToLowerInvariant();
    }
}
