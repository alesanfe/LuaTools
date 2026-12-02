using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using LuaTools.Application.Abstractions;

namespace LuaTools.Infrastructure.Caching;

/// <summary>
/// Local daily count of downloads that actually consume the lua.tools 25/day quota — manifest and
/// denuvo fetches that reached <see cref="Network.LuaToolsApiClient"/>. Replaces the Supabase
/// <c>user_downloads</c> read for guests and for sessions where that endpoint is unreachable:
/// the badge still shows "X/25", counted where the consumption really happens.
/// </summary>
/// <remarks>
/// Pack/ManiLuaHub/keyed-direct fetches deliberately never record — the whole point of those paths
/// is that they consume no lua.tools quota. The count is per local machine (the server's counter
/// spans devices), so it can read lower than the real quota use when the same account downloads
/// elsewhere; that's the honest answer a local file can give, and the server count still wins
/// when it's available.
/// </remarks>
public sealed class LocalUsageService
{
    private readonly string? _path;
    private readonly IFileSystem _fs;
    private readonly IClock _clock;
    private readonly object _gate = new();

    private string? _day; // "yyyy-MM-dd" UTC
    private int _count;

    public LocalUsageService(IPlatformPaths? paths = null, IFileSystem? fs = null, IClock? clock = null)
        : this(paths is null ? null : Path.Combine(paths.DataDir, "api-usage.json"), fs, clock) { }

    /// <summary>Test seam: persist to a caller-chosen file (null → memory only).</summary>
    internal LocalUsageService(string? path, IFileSystem? fs = null, IClock? clock = null)
    {
        _path = path;
        _fs = fs ?? FileSystem.PhysicalFileSystem.Instance;
        _clock = clock ?? SystemClock.Instance;
    }

    /// <summary>How many quota-consuming downloads were recorded today (UTC).</summary>
    public int TodayCount
    {
        get { lock (_gate) { EnsureLoaded(); RolloverIfNeeded(); return _count; } }
    }

    /// <summary>Record one real API download. Called right where the fetch happens so a cancelled
    /// or failed fetch never inflates the count — only a response the API actually served counts.</summary>
    public void RecordApiDownload()
    {
        lock (_gate)
        {
            EnsureLoaded();
            RolloverIfNeeded();
            _count++;
            Save();
        }
    }

    private void EnsureLoaded()
    {
        if (_day is not null || _path is null || !_fs.FileExists(_path)) { _day ??= Today(); return; }
        try
        {
            var stored = JsonSerializer.Deserialize<Stored>(_fs.ReadAllText(_path));
            _day = stored?.Day ?? Today();
            _count = stored?.Count ?? 0;
        }
        catch { _day = Today(); _count = 0; }
    }

    private void RolloverIfNeeded()
    {
        string today = Today();
        if (string.Equals(_day, today, StringComparison.Ordinal)) return;
        _day = today;
        _count = 0;
    }

    private string Today() => _clock.UtcNow.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    private void Save()
    {
        if (_path is null) return;
        try
        {
            _fs.WriteAllText(_path, JsonSerializer.Serialize(new Stored { Day = _day, Count = _count }));
        }
        catch { /* persistence is best-effort — the in-memory count still serves this session */ }
    }

    private sealed class Stored
    {
        [JsonPropertyName("d")] public string? Day { get; set; }
        [JsonPropertyName("n")] public int Count { get; set; }
    }
}
