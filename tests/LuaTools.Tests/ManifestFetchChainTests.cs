using LuaTools.Infrastructure.Downloads;
using LuaTools.Domain.Downloads;
using LuaTools.Infrastructure.Sources;
using LuaTools.Application.Abstractions;
using Xunit;

namespace LuaTools.Tests;

/// <summary>RES-001: ordering, fallthrough and provenance of the manifest-source chain.</summary>
public class ManifestFetchChainTests
{
    private sealed class FakeSource : IManifestSource
    {
        private readonly Func<ManifestFetchRequest, Task<ManifestSourceResult?>> _fetch;
        public int Calls;

        public FakeSource(string name, int priority, Func<ManifestFetchRequest, Task<ManifestSourceResult?>> fetch)
        {
            Name = name;
            Priority = priority;
            _fetch = fetch;
        }

        public string Name { get; }
        public int Priority { get; }
        public ManifestSourceCaps Capabilities => ManifestSourceCaps.None;
        public Task<ManifestSourceResult?> TryFetchAsync(ManifestFetchRequest request, CancellationToken ct)
        {
            Calls++;
            return _fetch(request);
        }
    }

    private static ManifestFetchRequest Req => new(DepotId: 1234, ManifestId: "5678");

    private static ManifestSourceResult? Null(ManifestFetchRequest r) => null;

    [Fact]
    public async Task Tries_Sources_In_Priority_Order()
    {
        var calls = new List<string>();
        var slow = new FakeSource("remote", 20, r =>
        {
            calls.Add("remote");
            return Task.FromResult<ManifestSourceResult?>(new("m", "remote"));
        });
        var fast = new FakeSource("local", 0, r =>
        {
            calls.Add("local");
            return Task.FromResult(Null(r));
        });
        var mid = new FakeSource("mid", 10, r =>
        {
            calls.Add("mid");
            return Task.FromResult(Null(r));
        });

        var result = await new ManifestFetchChain([slow, fast, mid]).FetchAsync(Req, CancellationToken.None);

        Assert.Equal(new[] { "local", "mid", "remote" }, calls);
    }

    [Fact]
    public async Task Registry_Classifies_429_As_RateLimited_And_403_As_Unauthorized()
    {
        var registry = new LuaTools.Infrastructure.Network.ProviderRegistry();
        var limited = new FakeSource("limited", 0, _ =>
            throw new LuaTools.Domain.ApiException("slow down", System.Net.HttpStatusCode.TooManyRequests));
        var forbidden = new FakeSource("forbidden", 10, _ =>
            throw new LuaTools.Domain.ApiException("no", System.Net.HttpStatusCode.Forbidden));
        var ok = new FakeSource("ok", 20, _ =>
            Task.FromResult<ManifestSourceResult?>(new("m", "remote")));

        var result = await new ManifestFetchChain([limited, forbidden, ok], registry: registry)
            .FetchAsync(Req, CancellationToken.None);

        Assert.Equal("remote", result.Provenance);
        Assert.Equal(LuaTools.Domain.ProviderState.RateLimited, registry.State("limited"));
        Assert.Equal(LuaTools.Domain.ProviderState.Unauthorized, registry.State("forbidden"));
        Assert.Equal(LuaTools.Domain.ProviderState.Healthy, registry.State("ok"));
        Assert.NotNull(registry.Health("ok").LastLatencyMs);
        Assert.Equal("remote", result.Provenance);
    }

    [Fact]
    public async Task First_Success_Stops_The_Chain()
    {
        var never = new FakeSource("never", 30, r => Task.FromResult(Null(r)));
        var hit = new FakeSource("hit", 5, r =>
            Task.FromResult<ManifestSourceResult?>(new("cached.manifest", "hit")));

        var result = await new ManifestFetchChain([never, hit]).FetchAsync(Req, CancellationToken.None);

        Assert.Equal("cached.manifest", result.ManifestPath);
        Assert.Equal(0, never.Calls);
    }

    [Fact]
    public async Task A_Null_From_One_Source_Does_Not_Block_The_Next()
    {
        var empty = new FakeSource("empty", 0, r => Task.FromResult(Null(r)));
        var full = new FakeSource("full", 1, r =>
            Task.FromResult<ManifestSourceResult?>(new("m", "full")));

        var result = await new ManifestFetchChain([empty, full]).FetchAsync(Req, CancellationToken.None);
        Assert.Equal("full", result.Provenance);
    }

    [Fact]
    public async Task User_Facing_Error_Is_Remembered_But_Later_Sources_Still_Get_A_Chance()
    {
        var broke = new FakeSource("broke", 0, _ =>
            Task.FromException<ManifestSourceResult?>(new DownloadAbortedException("broke")));
        var rescue = new FakeSource("rescue", 1, r =>
            Task.FromResult<ManifestSourceResult?>(new("m", "rescue")));

        var result = await new ManifestFetchChain([broke, rescue]).FetchAsync(Req, CancellationToken.None);
        Assert.Equal("rescue", result.Provenance);
    }

    [Fact]
    public async Task When_Everything_Fails_The_First_Real_Error_Surfaces()
    {
        var broke = new FakeSource("broke", 0, _ =>
            Task.FromException<ManifestSourceResult?>(new DownloadAbortedException("sign-in required")));
        var empty = new FakeSource("empty", 1, r => Task.FromResult(Null(r)));

        var ex = await Assert.ThrowsAsync<DownloadAbortedException>(() =>
            new ManifestFetchChain([broke, empty]).FetchAsync(Req, CancellationToken.None));
        Assert.Equal("sign-in required", ex.Message);
    }

    [Fact]
    public async Task All_Null_Gives_The_Generic_NoManifest_Error()
    {
        var empty = new FakeSource("empty", 0, r => Task.FromResult(Null(r)));

        var ex = await Assert.ThrowsAsync<DownloadAbortedException>(() =>
            new ManifestFetchChain([empty]).FetchAsync(Req, CancellationToken.None));
        Assert.NotEmpty(ex.Message);
    }

    [Fact]
    public async Task Cancellation_Propagates()
    {
        var never = new FakeSource("never", 0, r => Task.FromResult(Null(r)));
        var chain = new ManifestFetchChain([never]);
        var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => chain.FetchAsync(Req, cts.Token));
        Assert.Equal(0, never.Calls);
    }

    [Fact]
    public void Sources_Are_Exposed_In_Priority_Order()
    {
        var chain = new ManifestFetchChain(new IManifestSource[]
        {
            new FakeSource("z", 99, r => Task.FromResult(Null(r))),
            new FakeSource("a", 1, r => Task.FromResult(Null(r))),
        });
        Assert.Equal(new[] { "a", "z" }, chain.Sources.Select(s => s.Name));
    }
}
