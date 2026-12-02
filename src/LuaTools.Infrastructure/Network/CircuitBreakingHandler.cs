using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;

namespace LuaTools.Infrastructure.Network;


/// <summary>
/// Delegating handler that applies <see cref="CircuitBreakerService"/> per request host:
/// refuses fast when open, then classifies the outcome as success (any HTTP response that
/// isn't a 5xx/408/429 — a 404 is a legitimate answer, not a service fault) or fault
/// (5xx/408/429, transport failure, timeout that isn't the caller's own cancellation).
/// </summary>
public sealed class CircuitBreakingHandler : DelegatingHandler
{
    public CircuitBreakingHandler(HttpMessageHandler inner) => InnerHandler = inner;

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var breaker = CircuitBreakers.Current;
        string host = request.RequestUri?.Host ?? "";
        if (breaker is null || host.Length == 0)
            return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);

        breaker.Acquire(host); // throws CircuitOpenException when short-circuited
        try
        {
            var res = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (IsServiceFault(res.StatusCode))
                breaker.ReportFault(host);
            else
                breaker.ReportSuccess(host); // includes 404 — a valid answer
            return res;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw; // the caller cancelled — not a host fault
        }
        catch (Exception)
        {
            breaker.ReportFault(host);
            throw;
        }
    }

    internal static bool IsServiceFault(HttpStatusCode code) =>
        (int)code >= 500 || code is HttpStatusCode.RequestTimeout
            or (HttpStatusCode)429; // TooManyRequests — host is shedding load
}
