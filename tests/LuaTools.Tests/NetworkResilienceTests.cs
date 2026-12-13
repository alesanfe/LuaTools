using System.Net;
using System.Net.Http;
using LuaTools.Domain;
using LuaTools.Infrastructure.Network;
using Xunit;

namespace LuaTools.Tests;

/// <summary>
/// TEST-005 coverage restoration: the layered restructure kept both classes but lost their tests,
/// so the ratchet floors (RetryPolicy 41% / SecureRedirectHandler 85%) measured 0-40%. These tests
/// pin the security invariants the floors exist for: permanent failures are never retried, and no
/// redirect chain may leave https.
/// </summary>
public class RetryPolicyTests
{
    [Theory]
    [InlineData(401, true)]
    [InlineData(403, true)]
    [InlineData(404, true)]
    [InlineData(410, true)]
    [InlineData(422, true)]
    [InlineData(429, false)]
    [InlineData(500, false)]
    [InlineData(503, false)]
    [InlineData(200, false)]
    public void IsPermanentStatus_ClassifiesPermanentAnswers(int status, bool expected)
        => Assert.Equal(expected, RetryPolicy.IsPermanentStatus(status));

    [Fact]
    public void IsTransient_AcceptsNetworkFailuresOnly()
    {
        Assert.True(RetryPolicy.IsTransient(new HttpRequestException("conn reset")));
        Assert.True(RetryPolicy.IsTransient(new TimeoutException()));
        Assert.False(RetryPolicy.IsTransient(new InvalidOperationException()));
        Assert.False(RetryPolicy.IsTransient(new TaskCanceledException())); // no inner = user cancel
    }

    [Fact]
    public void DelayFor_StaysWithinJitterBoundsAndClampsBeyondTable()
    {
        for (int i = 0; i < 50; i++)
        {
            TimeSpan first = RetryPolicy.DelayFor(0);
            Assert.InRange(first, TimeSpan.FromSeconds(2 * 0.79), TimeSpan.FromSeconds(2 * 1.21));
        }
        // beyond the table the last base delay is reused, never out-of-range
        TimeSpan clamped = RetryPolicy.DelayFor(99);
        Assert.InRange(clamped, TimeSpan.FromSeconds(15 * 0.79), TimeSpan.FromSeconds(15 * 1.21));
    }

    [Fact]
    public async Task RunAsync_SuccessOnFirstAttemptDoesNotRetry()
    {
        int calls = 0;
        var (value, failure) = await RetryPolicy.RunAsync<string>((attempt, _) =>
        {
            calls++;
            return Task.FromResult<(string?, AppFailure?, bool)>((attempt == 0 ? "ok" : "bad", null, false));
        });
        Assert.Equal("ok", value);
        Assert.Null(failure);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task RunAsync_PermanentFailureStopsImmediately()
    {
        int calls = 0;
        var permanent = AppFailure.FromHttpStatus(404, "test");
        var (value, failure) = await RetryPolicy.RunAsync<string>((_, _) =>
        {
            calls++;
            return Task.FromResult<(string?, AppFailure?, bool)>((null, permanent, true));
        });
        Assert.Null(value);
        Assert.Same(permanent, failure);
        Assert.Equal(1, calls); // transient shape but permanent failure -> no retry
    }

    [Fact]
    public async Task RunAsync_NonRetriableOutcomeStopsEvenWhenTransient()
    {
        int calls = 0;
        var transient = AppFailure.FromHttpStatus(429, "test");
        var (_, failure) = await RetryPolicy.RunAsync<string>((_, _) =>
        {
            calls++;
            // retriable: false — the caller itself forbids the retry (e.g. hash mismatch)
            return Task.FromResult<(string?, AppFailure?, bool)>((null, transient, false));
        });
        Assert.Same(transient, failure);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task RunAsync_RetriesTransientFailureThenSucceeds()
    {
        int calls = 0;
        int retryNotifications = 0;
        var transient = AppFailure.FromHttpStatus(429, "test");
        var (value, failure) = await RetryPolicy.RunAsync<string>(
            (attempt, _) =>
            {
                calls++;
                bool last = attempt >= 1;
                return Task.FromResult<(string?, AppFailure?, bool)>(
                    last ? ("recovered", null, false) : (null, transient, true));
            },
            onRetry: _ => { retryNotifications++; return Task.CompletedTask; });
        Assert.Equal("recovered", value);
        Assert.Null(failure);
        Assert.Equal(2, calls);
        Assert.Equal(1, retryNotifications);
    }
}

public class SecureRedirectHandlerTests
{
    /// <summary>Scriptable inner handler: each queued response is served in order; records requests.</summary>
    private sealed class StubHandler : HttpMessageHandler
    {
        public readonly Queue<Func<HttpRequestMessage, HttpResponseMessage>> Responses = new();
        public readonly List<HttpRequestMessage> Seen = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Seen.Add(request);
            return Task.FromResult(Responses.Dequeue()(request));
        }
    }

    private static HttpResponseMessage Respond(HttpStatusCode code, string? location = null)
    {
        var r = new HttpResponseMessage(code);
        if (location is not null) r.Headers.Location = new Uri(location, UriKind.RelativeOrAbsolute);
        return r;
    }

    private static HttpClient Client(StubHandler stub) =>
        new(new SecureRedirectHandler(stub));

    [Fact]
    public async Task NonRedirectResponsePassesThroughUnchanged()
    {
        var stub = new StubHandler();
        stub.Responses.Enqueue(_ => Respond(HttpStatusCode.OK));
        using var client = Client(stub);
        var resp = await client.GetAsync("https://example.com/data");
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Single(stub.Seen);
    }

    [Fact]
    public async Task HttpsRedirectChainIsFollowedToFinalResponse()
    {
        var stub = new StubHandler();
        stub.Responses.Enqueue(_ => Respond(HttpStatusCode.Moved, "https://cdn.example.com/final"));
        stub.Responses.Enqueue(_ => Respond(HttpStatusCode.OK));
        using var client = Client(stub);
        var resp = await client.GetAsync("https://example.com/start");
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Equal(2, stub.Seen.Count);
        Assert.Equal("https://cdn.example.com/final", stub.Seen[1].RequestUri!.ToString());
    }

    [Fact]
    public async Task RelativeRedirectResolvesAgainstTheCurrentUri()
    {
        var stub = new StubHandler();
        stub.Responses.Enqueue(_ => Respond(HttpStatusCode.Redirect, "./other/path"));
        stub.Responses.Enqueue(_ => Respond(HttpStatusCode.OK));
        using var client = Client(stub);
        var resp = await client.GetAsync("https://example.com/some/path");
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Equal("https://example.com/some/other/path", stub.Seen[1].RequestUri!.ToString());
    }

    [Fact]
    public async Task RedirectToHttpIsRefusedEvenFromHttps()
    {
        var stub = new StubHandler();
        stub.Responses.Enqueue(_ => Respond(HttpStatusCode.Redirect, "http://evil.example.com/x"));
        using var client = Client(stub);
        await Assert.ThrowsAsync<InsecureEndpointException>(
            () => client.GetAsync("https://example.com/start"));
        Assert.Single(stub.Seen); // never followed
    }

    [Fact]
    public async Task RedirectLoopBeyondLimitThrows()
    {
        var stub = new StubHandler();
        for (int i = 0; i < 12; i++)
            stub.Responses.Enqueue(_ => Respond(HttpStatusCode.Redirect, "https://example.com/loop"));
        using var client = Client(stub);
        await Assert.ThrowsAsync<InsecureEndpointException>(
            () => client.GetAsync("https://example.com/loop"));
    }

    [Fact]
    public async Task Redirect302DowngradesPostToGet()
    {
        var stub = new StubHandler();
        stub.Responses.Enqueue(_ => Respond(HttpStatusCode.Redirect, "https://example.com/next"));
        stub.Responses.Enqueue(_ => Respond(HttpStatusCode.OK));
        using var client = Client(stub);
        using var content = new StringContent("payload");
        var resp = await client.PostAsync("https://example.com/start", content);
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Equal(HttpMethod.Get, stub.Seen[1].Method); // body dropped on 302
    }

    [Fact]
    public async Task Redirect307KeepsMethodAndHeaders()
    {
        var stub = new StubHandler();
        stub.Responses.Enqueue(_ => Respond(HttpStatusCode.RedirectKeepVerb, "https://example.com/next"));
        stub.Responses.Enqueue(_ => Respond(HttpStatusCode.OK));
        using var client = Client(stub);
        using var req = new HttpRequestMessage(HttpMethod.Post, "https://example.com/start");
        req.Headers.TryAddWithoutValidation("X-Test", "kept");
        var resp = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Equal(HttpMethod.Post, stub.Seen[1].Method);
        Assert.True(stub.Seen[1].Headers.TryGetValues("X-Test", out var values));
        Assert.Contains("kept", values!);
    }
}
