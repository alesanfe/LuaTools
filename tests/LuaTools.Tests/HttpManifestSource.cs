using System.IO;
using System.Net;
using System.Net.Http;

namespace LuaTools.Tests;

/// <summary>
/// TEST-001: HTTP-backed <see cref="IManifestSource"/> for WireMock failover tests — real
/// HttpClient over real TCP, so connection-refused and 5xx surface through the same
/// exception paths a production source would hit.
/// </summary>
public sealed class HttpManifestSource : IManifestSource, IDisposable
{
    private readonly HttpClient _http;
    private readonly string _tmpDir;

    public HttpManifestSource(string name, int priority, string baseUrl, string tmpDir)
    {
        Name = name;
        Priority = priority;
        _tmpDir = tmpDir;
        Directory.CreateDirectory(tmpDir);
        _http = new HttpClient { BaseAddress = new Uri(baseUrl), Timeout = TimeSpan.FromSeconds(10) };
    }

    public string Name { get; }
    public int Priority { get; }
    public ManifestSourceCaps Capabilities => ManifestSourceCaps.Remote;
    public int Calls { get; private set; }

    public async Task<ManifestSourceResult?> TryFetchAsync(ManifestFetchRequest request, CancellationToken ct)
    {
        Calls++;
        using var res = await _http.GetAsync($"manifest/{request.DepotId}/{request.ManifestId}", ct)
            .ConfigureAwait(false);
        if (res.StatusCode == HttpStatusCode.NotFound) return null;
        res.EnsureSuccessStatusCode(); // 5xx → HttpRequestException → chain falls through

        var bytes = await res.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        var path = Path.Combine(_tmpDir, $"{Name}_{request.DepotId}_{request.ManifestId}.bin");
        await File.WriteAllBytesAsync(path, bytes, ct).ConfigureAwait(false);
        return new ManifestSourceResult(path, Name);
    }

    public void Dispose() => _http.Dispose();
}
