using System.Net;
using System.Net.Http;
using LuaTools.Infrastructure.Network;
using Xunit;

namespace LuaTools.Tests;

/// <summary>Stale-if-unreachable fallback in <see cref="GithubProxy.SendAsync"/> — the pattern ported
/// from ZSteamTool's signature-table runtime: cached metadata beats no metadata when every mirror
/// fails at transport level, but a definitive HTTP answer (404) must never resurrect stale content.</summary>
public sealed class GithubStaleFallbackTests
{
    private const string ApiUrl = "https://api.github.com/repos/owner/name/releases/latest";
    private const string CachedBody = """{"tag_name":"v1.0.0-cached"}""";

    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage?> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var res = respond(request);
            if (res is null) throw new HttpRequestException("simulated transport failure");
            return Task.FromResult(res);
        }
    }

    private static GithubProxy ProxyWithCache(Func<HttpRequestMessage, HttpResponseMessage?> respond, bool seedCache = true)
    {
        var etags = new GithubEtagCache((string?)null);
        if (seedCache) etags.Put(ApiUrl, "\"etag1\"", CachedBody);
        return new GithubProxy(new NegativeCacheService(), etags, new FakeHandler(respond));
    }

    [Fact]
    public async Task Transport_Failure_Everywhere_Serves_The_Cached_Body_As_Stale()
    {
        var proxy = ProxyWithCache(_ => null); // every candidate throws

        using var res = await proxy.SendAsync(ApiUrl);

        Assert.NotNull(res);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.True(res.Headers.Contains("X-LuaTools-Stale"));
        Assert.Equal(CachedBody, await res.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Definitive_404_Never_Resurrects_Stale_Content()
    {
        // A real HTTP answer means the resource is gone — the publisher's intent wins over availability.
        var proxy = ProxyWithCache(_ => new HttpResponseMessage(HttpStatusCode.NotFound));

        // A definitive absence flows through the negative cache and yields null (pre-existing
        // contract) — the critical invariant is that the stale body is NOT resurrected.
        using var res = await proxy.SendAsync(ApiUrl);

        Assert.Null(res);
    }

    [Fact]
    public async Task Transport_Failure_Without_Cache_Returns_Null_As_Before()
    {
        var proxy = ProxyWithCache(_ => null, seedCache: false);

        using var res = await proxy.SendAsync(ApiUrl);

        Assert.Null(res);
    }

    [Fact]
    public async Task Fresh_200_Wins_Normally_And_Carries_No_Stale_Marker()
    {
        var proxy = ProxyWithCache(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"tag_name":"v2.0.0-fresh"}"""),
        });

        using var res = await proxy.SendAsync(ApiUrl);

        Assert.NotNull(res);
        Assert.False(res.Headers.Contains("X-LuaTools-Stale"));
        Assert.Contains("v2.0.0-fresh", await res.Content.ReadAsStringAsync());
    }
}
