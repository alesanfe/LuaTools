using System.Net;
using System.Net.Http;
using LuaTools.Presentation.Services;
using LuaTools.Domain;
using LuaTools.Application.Abstractions;
using LuaTools.Domain.Downloads;
using Xunit;

namespace LuaTools.Tests;

// RES-002: ordered repo candidates — primary 404 → active fork answers; bounded, no infinite
// rotation; provenance (which repo answered) rides in the result.
public class GithubRepoFallbackTests
{
    private static HttpResponseMessage Json(string body)
        => new(HttpStatusCode.OK) { Content = new StringContent(body) };

    private static HttpResponseMessage Status(HttpStatusCode code)
        => new(code) { Content = new StringContent("") };

    private const string Release = """{"tag_name":"v2.6.9","assets":[]}""";

    [Fact]
    public async Task PrimaryAnswers_FirstCandidateWins()
    {
        var calls = new List<string>();
        var found = await GithubProxy.LatestReleaseAsync(
            ["a/one", "b/two"],
            (url, _) => { calls.Add(url); return Task.FromResult<HttpResponseMessage?>(Json(Release)); },
            CancellationToken.None);

        Assert.NotNull(found);
        Assert.Equal("a/one", found.Repo);
        Assert.Equal("v2.6.9", found.Release.TagName);
        Assert.Single(calls);                       // stops at first success — bounded
    }

    [Fact]
    public async Task Primary404_FallbackRepoAnswers()
    {
        var found = await GithubProxy.LatestReleaseAsync(
            ["dead/repo", "live/fork"],
            (url, _) => Task.FromResult<HttpResponseMessage?>(
                url.Contains("dead") ? Status(HttpStatusCode.NotFound) : Json(Release)),
            CancellationToken.None);

        Assert.Equal("live/fork", found?.Repo);
    }

    [Fact]
    public async Task AllFail_ReturnsNull_NotException()
    {
        var found = await GithubProxy.LatestReleaseAsync(
            ["x/one", "y/two"],
            (_, _) => Task.FromResult<HttpResponseMessage?>(Status(HttpStatusCode.NotFound)),
            CancellationToken.None);

        Assert.Null(found);
    }

    [Fact]
    public async Task ThrowsOnAllCandidates_ReturnsNull()
    {
        var found = await GithubProxy.LatestReleaseAsync(
            ["x/one", "y/two"],
            (_, _) => Task.FromResult<HttpResponseMessage?>(null),
            CancellationToken.None);

        Assert.Null(found);
    }

    [Fact]
    public async Task Cancellation_Propagates()
    {
        var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            GithubProxy.LatestReleaseAsync(
                ["x/one"],
                (_, ct) => { ct.ThrowIfCancellationRequested(); return Task.FromResult<HttpResponseMessage?>(null); },
                cts.Token));
    }
}
