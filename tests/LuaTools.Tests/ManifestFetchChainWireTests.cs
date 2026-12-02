using System.IO;
using System.Net;
using LuaTools.Infrastructure.Network;
using LuaTools.Infrastructure.Sources;
using WireMock.Server;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using Xunit;

namespace LuaTools.Tests;

/// <summary>
/// TEST-001: manifest-source failover over REAL HTTP — WireMock servers on real sockets
/// stand in for the primary API and its backup. Covers the gap the unit-level
/// <see cref="ManifestFetchChainTests"/> can't: connection-refused (server down) and 5xx
/// (server broken) both have to fall through to the backup, and the ProviderRegistry has
/// to see the real outcomes.
/// </summary>
public sealed class ManifestFetchChainWireTests : IDisposable
{
    private static readonly byte[] Payload = "manifest-bytes"u8.ToArray();

    private readonly WireMockServer _primary = WireMockServer.Start();
    private readonly WireMockServer _backup = WireMockServer.Start();
    private readonly string _tmpDir = Path.Combine(Path.GetTempPath(), "mfchain_" + Guid.NewGuid().ToString("N"));
    private readonly List<HttpManifestSource> _sources = [];

    public void Dispose()
    {
        foreach (var s in _sources) s.Dispose();
        _primary.Dispose();
        _backup.Dispose();
        try { if (Directory.Exists(_tmpDir)) Directory.Delete(_tmpDir, true); } catch { }
    }

    private HttpManifestSource Source(string name, int priority, WireMockServer server)
    {
        var s = new HttpManifestSource(name, priority, server.Url!, _tmpDir);
        _sources.Add(s);
        return s;
    }

    private static void ServeManifest(WireMockServer server)
    {
        server.Given(Request.Create().WithPath("/manifest/1234/5678").UsingGet())
            .RespondWith(Response.Create()
                .WithStatusCode((int)HttpStatusCode.OK)
                .WithBody(Payload));
    }

    private static ManifestFetchChain Chain(params IManifestSource[] sources) =>
        new(sources, registry: new ProviderRegistry());

    private static ManifestFetchRequest Req => new(DepotId: 1234, ManifestId: "5678");

    [Fact]
    public async Task Primary_Up_Serves_And_Backup_Is_Never_Called()
    {
        ServeManifest(_primary);
        ServeManifest(_backup);
        var primary = Source("primary", 0, _primary);
        var backup = Source("backup", 10, _backup);

        var result = await Chain(primary, backup).FetchAsync(Req, CancellationToken.None);

        Assert.Equal("primary", result.Provenance);
        Assert.Equal(1, primary.Calls);
        Assert.Equal(0, backup.Calls);
        Assert.True(File.Exists(result.ManifestPath));
    }

    [Fact]
    public async Task Primary_Server_Down_Backup_Serves_Over_Real_Socket()
    {
        ServeManifest(_backup);
        _primary.Stop(); // real connection-refused on the primary's port

        var primary = Source("primary", 0, _primary);
        var backup = Source("backup", 10, _backup);
        var registry = new ProviderRegistry();
        var chain = new ManifestFetchChain([primary, backup], registry: registry);

        var result = await chain.FetchAsync(Req, CancellationToken.None);

        Assert.Equal("backup", result.Provenance);
        Assert.Equal(1, primary.Calls);   // it really tried — and really failed
        Assert.Equal(1, backup.Calls);
        Assert.True(registry.Health("primary").ConsecutiveFailures >= 1);
        Assert.NotNull(registry.Health("primary").LastError);
        Assert.Equal(ProviderState.Healthy, registry.State("backup"));
        Assert.Equal(0, registry.Health("backup").ConsecutiveFailures);
        Assert.Equal(Payload, await File.ReadAllBytesAsync(result.ManifestPath));
    }

    [Fact]
    public async Task Primary_500_Backup_Serves()
    {
        _primary.Given(Request.Create().WithPath("/manifest/1234/5678").UsingGet())
            .RespondWith(Response.Create().WithStatusCode(500));
        ServeManifest(_backup);

        var primary = Source("primary", 0, _primary);
        var backup = Source("backup", 10, _backup);
        var registry = new ProviderRegistry();
        var chain = new ManifestFetchChain([primary, backup], registry: registry);

        var result = await chain.FetchAsync(Req, CancellationToken.None);

        Assert.Equal("backup", result.Provenance);
        Assert.Equal(1, backup.Calls);
        Assert.True(registry.Health("primary").ConsecutiveFailures >= 1); // 5xx → transient
    }

    [Fact]
    public async Task Both_Sources_Down_Surfaces_DownloadAborted()
    {
        _primary.Stop();
        _backup.Stop();

        var chain = Chain(Source("primary", 0, _primary), Source("backup", 10, _backup));

        var ex = await Assert.ThrowsAsync<DownloadAbortedException>(() =>
            chain.FetchAsync(Req, CancellationToken.None));
        Assert.False(string.IsNullOrWhiteSpace(ex.Message));
    }

    [Fact]
    public async Task Primary_404_Falls_Through_To_Backup_As_Null()
    {
        // 404 = "this source doesn't have it" — a null-equivalent, not a failure.
        _primary.Given(Request.Create().WithPath("/manifest/1234/5678").UsingGet())
            .RespondWith(Response.Create().WithStatusCode(404));
        ServeManifest(_backup);

        var primary = Source("primary", 0, _primary);
        var backup = Source("backup", 10, _backup);
        var registry = new ProviderRegistry();
        var chain = new ManifestFetchChain([primary, backup], registry: registry);

        var result = await chain.FetchAsync(Req, CancellationToken.None);

        Assert.Equal("backup", result.Provenance);
        Assert.True(registry.Health("primary").ConsecutiveFailures >= 1); // "no result"
    }
}
