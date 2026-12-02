using System.IO;
using System.Text.Json;
using LuaTools.Application.Abstractions;
using LuaTools.Domain;

namespace LuaTools.Infrastructure.Network;

/// <summary>
/// Anonymous Steam capability discovery: <c>GetSupportedAPIList</c> called without a key returns
/// exactly the interfaces/methods served with no credentials — so the app can learn which public
/// endpoints exist rather than hardcoding a list that drifts. Snapshot persisted to
/// <c>DataDir\steam-capabilities.json</c>, refreshed weekly.
/// </summary>
public sealed class SteamCapabilityService
{
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromDays(7);

    private readonly SteamPublicApi _api;
    private readonly IFileSystem _fs;
    private readonly string? _path;
    private readonly Func<DateTimeOffset> _now;

    private List<SteamApiInterfaceInfo>? _interfaces;

    public SteamCapabilityService(SteamPublicApi api, IPlatformPaths? paths = null, IFileSystem? fs = null,
        Func<DateTimeOffset>? now = null)
        : this(api, paths is null ? null : Path.Combine(paths.DataDir, "steam-capabilities.json"), fs, now) { }

    /// <summary>Test seam: caller-chosen file + clock.</summary>
    internal SteamCapabilityService(SteamPublicApi api, string? path, IFileSystem? fs = null,
        Func<DateTimeOffset>? now = null)
    {
        _api = api;
        _path = path;
        _fs = fs ?? FileSystem.PhysicalFileSystem.Instance;
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>The interface names Steam currently serves anonymously. Null when never fetched
    /// and nothing persisted.</summary>
    public IReadOnlyList<SteamApiInterfaceInfo>? Interfaces => _interfaces;

    /// <summary>Whether <paramref name="iface"/>/<paramref name="method"/> is anonymously callable
    /// right now — false until the first successful fetch.</summary>
    public bool Supports(string iface, string method) =>
        _interfaces?.Any(i => string.Equals(i.Name, iface, StringComparison.OrdinalIgnoreCase)
            && i.Methods.Any(m => string.Equals(m.Name, method, StringComparison.OrdinalIgnoreCase))) == true;

    /// <summary>Load the persisted snapshot if present, refresh when stale. Never throws — a dead
    /// network just means the last snapshot (or nothing) answers.</summary>
    public async Task EnsureFreshAsync(CancellationToken ct = default)
    {
        if (_interfaces is null) LoadSnapshot();
        if (FreshEnough()) return;

        var live = await _api.GetSupportedApiListAsync(ct).ConfigureAwait(false);
        if (live?.ApiList is null) return;
        _interfaces = live.ApiList.Interfaces;
        SaveSnapshot();
    }

    private bool FreshEnough()
    {
        if (_interfaces is null || _path is null || !_fs.FileExists(_path)) return _interfaces is not null;
        try { return _now() - new DateTimeOffset(_fs.GetLastWriteTimeUtc(_path), TimeSpan.Zero) < RefreshInterval; }
        catch { return true; }
    }

    private void LoadSnapshot()
    {
        if (_path is null || !_fs.FileExists(_path)) return;
        try
        {
            _interfaces = JsonSerializer.Deserialize<Stored>(_fs.ReadAllText(_path))?.Interfaces;
        }
        catch { /* corrupt file → stays empty; next refresh repopulates */ }
    }

    private void SaveSnapshot()
    {
        if (_path is null || _interfaces is null) return;
        try { _fs.WriteAllText(_path, JsonSerializer.Serialize(new Stored { Interfaces = _interfaces })); }
        catch { /* persistence is best-effort */ }
    }

    private sealed class Stored
    {
        public List<SteamApiInterfaceInfo> Interfaces { get; set; } = [];
    }
}
