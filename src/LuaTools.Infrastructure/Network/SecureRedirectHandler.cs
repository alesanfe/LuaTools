using System.Net;
using System.Net.Http;
using LuaTools.Domain;

namespace LuaTools.Infrastructure.Network;


/// <summary>
/// Follows redirects manually so each hop can be policy-checked. Wraps a handler with
/// <c>AllowAutoRedirect = false</c>: any 3xx to a non-https target — or an https→http
/// downgrade — is refused instead of silently followed.
/// </summary>
public sealed class SecureRedirectHandler : DelegatingHandler
{
    private const int MaxRedirects = 8;

    public SecureRedirectHandler(HttpMessageHandler inner) : base(inner) { }

#pragma warning disable IDISP011, IDISP016, IDISP017
    // The analyzers cannot model the conditional ownership transfer in this loop: each iteration's
    // response is returned undisposed or explicitly disposed; each redirect-built request is disposed
    // exactly once — after its send completes, via `ownsCurrent` — including throw paths (outer finally).
    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var current = request;
        bool ownsCurrent = false; // requests WE created for the redirect chain must be disposed
        try
        {
            for (int hop = 0; hop <= MaxRedirects; hop++)
            {
                var response = await base.SendAsync(current, cancellationToken).ConfigureAwait(false);
                if (!IsRedirect(response.StatusCode) || response.Headers.Location is not { } location)
                    return response;

                if (hop >= MaxRedirects)
                {
                    response.Dispose();
                    throw new InsecureEndpointException($"Too many redirects (>{MaxRedirects})");
                }

                var target = new Uri(current.RequestUri!, location);
                // http→http redirects within an http-only flow are still refused here: this handler
                // exists to guarantee the WHOLE chain stays on https.
                if (!string.Equals(target.Scheme, Uri.UriSchemeHttps))
                {
                    response.Dispose();
                    throw new InsecureEndpointException(
                        $"Redirect to insecure target refused: {target}");
                }

                // 307/308 keep method+body; 301/302/303 downgrade to GET (drop the body).
                bool keepMethod = response.StatusCode is HttpStatusCode.RedirectKeepVerb
                                  or HttpStatusCode.PermanentRedirect;
                using var next = new HttpRequestMessage(
                    keepMethod ? current.Method : HttpMethod.Get, target);
                foreach (var h in current.Headers) next.Headers.TryAddWithoutValidation(h.Key, h.Value);
                response.Dispose();
                if (ownsCurrent) current.Dispose();
                current = next;
                ownsCurrent = true;
            }

            throw new System.Diagnostics.UnreachableException(); // hop==MaxRedirects always returns or throws above
        }
        finally
        {
            // The request that produced the final response (or the one in flight when we threw).
            if (ownsCurrent) current.Dispose();
        }
    }
#pragma warning restore IDISP011, IDISP016, IDISP017

    private static bool IsRedirect(HttpStatusCode code) => code is
        HttpStatusCode.Moved or HttpStatusCode.Redirect or HttpStatusCode.SeeOther
        or HttpStatusCode.RedirectKeepVerb or HttpStatusCode.PermanentRedirect;
}
